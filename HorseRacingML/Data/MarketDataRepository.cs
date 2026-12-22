using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Persistence for live/historical exchange book snapshots, the
    /// multi-bookmaker odds panel, independent rating snapshots and tracking
    /// data exports. All writes are idempotent on content hashes so repeated
    /// captures preserve the change timeline without inserting duplicates.
    /// </summary>
    public sealed class MarketDataRepository
    {
        private readonly string _connectionString;

        public MarketDataRepository(string connectionString)
        {
            _connectionString = string.IsNullOrWhiteSpace(connectionString)
                ? throw new ArgumentException("A database connection string is required.", nameof(connectionString))
                : connectionString;
        }

        private SqlConnection OpenConnection()
        {
            var connection = new SqlConnection(_connectionString);
            connection.Open();
            return connection;
        }

        public static string ComputeHash(params object?[] parts)
        {
            var builder = new StringBuilder();
            foreach (var part in parts)
            {
                if (builder.Length > 0)
                {
                    builder.Append('|');
                }

                builder.Append(part switch
                {
                    null => string.Empty,
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => part.ToString() ?? string.Empty
                });
            }

            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        public int InsertMarketBookSnapshots(IEnumerable<MarketBookSnapshot> snapshots)
        {
            var list = (snapshots ?? Enumerable.Empty<MarketBookSnapshot>())
                .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.ContentHash))
                .ToList();
            if (list.Count == 0)
            {
                return 0;
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction();
            int inserted = 0;
            foreach (var snapshot in list)
            {
                bool exists = connection.ExecuteScalar<int>(
                    @"SELECT COUNT(*)
                      FROM dbo.MarketBookSnapshot
                      WHERE Source = @Source
                        AND ISNULL(MarketId, '') = ISNULL(@MarketId, '')
                        AND ISNULL(NormalizedHorseName, '') = ISNULL(@NormalizedHorseName, '')
                        AND CapturedUtc = @CapturedUtc
                        AND ContentHash = @ContentHash;",
                    new
                    {
                        snapshot.Source,
                        MarketId = Truncate(snapshot.MarketId, 64),
                        NormalizedHorseName = Truncate(snapshot.NormalizedHorseName, 256),
                        snapshot.CapturedUtc,
                        snapshot.ContentHash
                    },
                    transaction) > 0;
                if (exists)
                {
                    continue;
                }

                connection.Execute(
                    @"INSERT INTO dbo.MarketBookSnapshot
                        (Source, MarketId, RaceId, UpcomingRaceId, FixtureDate, CourseName,
                         ScheduledOff, RaceTitle, SelectionId, HorseName,
                         NormalizedHorseName, ClothNumber, CapturedUtc, ScheduledOffUtc,
                         MinutesToOff, SnapshotWindowMinutes,
                         BackPrice1, BackPrice2, BackPrice3, BackSize1, BackSize2, BackSize3,
                         LayPrice1, LayPrice2, LayPrice3, LaySize1, LaySize2, LaySize3,
                         LastTradedPrice, TradedVolume, MarketTotalMatched, ProjectedSP,
                         BackBookPercentage, LayBookPercentage, PriceLadderJson, ContentHash)
                      VALUES
                        (@Source, @MarketId, @RaceId, @UpcomingRaceId, @FixtureDate, @CourseName,
                         @ScheduledOff, @RaceTitle, @SelectionId, @HorseName,
                         @NormalizedHorseName, @ClothNumber, @CapturedUtc, @ScheduledOffUtc,
                         @MinutesToOff, @SnapshotWindowMinutes,
                         @BackPrice1, @BackPrice2, @BackPrice3, @BackSize1, @BackSize2, @BackSize3,
                         @LayPrice1, @LayPrice2, @LayPrice3, @LaySize1, @LaySize2, @LaySize3,
                         @LastTradedPrice, @TradedVolume, @MarketTotalMatched, @ProjectedSP,
                         @BackBookPercentage, @LayBookPercentage, @PriceLadderJson, @ContentHash);",
                    new
                    {
                        Source = Truncate(snapshot.Source, 32) ?? "BetfairLive",
                        MarketId = Truncate(snapshot.MarketId, 64),
                        snapshot.RaceId,
                        snapshot.UpcomingRaceId,
                        FixtureDate = snapshot.FixtureDate?.Date,
                        CourseName = Truncate(snapshot.CourseName, 256),
                        snapshot.ScheduledOff,
                        RaceTitle = Truncate(snapshot.RaceTitle, 512),
                        SelectionId = Truncate(snapshot.SelectionId, 64),
                        HorseName = Truncate(snapshot.HorseName, 256),
                        NormalizedHorseName = Truncate(snapshot.NormalizedHorseName, 256),
                        snapshot.ClothNumber,
                        snapshot.CapturedUtc,
                        snapshot.ScheduledOffUtc,
                        snapshot.MinutesToOff,
                        snapshot.SnapshotWindowMinutes,
                        snapshot.BackPrice1,
                        snapshot.BackPrice2,
                        snapshot.BackPrice3,
                        snapshot.BackSize1,
                        snapshot.BackSize2,
                        snapshot.BackSize3,
                        snapshot.LayPrice1,
                        snapshot.LayPrice2,
                        snapshot.LayPrice3,
                        snapshot.LaySize1,
                        snapshot.LaySize2,
                        snapshot.LaySize3,
                        snapshot.LastTradedPrice,
                        snapshot.TradedVolume,
                        snapshot.MarketTotalMatched,
                        snapshot.ProjectedSP,
                        snapshot.BackBookPercentage,
                        snapshot.LayBookPercentage,
                        snapshot.PriceLadderJson,
                        snapshot.ContentHash
                    },
                    transaction);
                inserted++;
            }

            transaction.Commit();
            return inserted;
        }

        public (int Inserted, int Touched) UpsertBookmakerOdds(IEnumerable<BookmakerOddsSnapshot> snapshots)
        {
            var list = (snapshots ?? Enumerable.Empty<BookmakerOddsSnapshot>())
                .Where(item => item is not null &&
                               !string.IsNullOrWhiteSpace(item.Bookmaker) &&
                               !string.IsNullOrWhiteSpace(item.NormalizedHorseName) &&
                               item.DecimalOdds > 1m)
                .ToList();
            if (list.Count == 0)
            {
                return (0, 0);
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            int inserted = 0;
            int touched = 0;
            foreach (var item in list)
            {
                item.ContentHash = string.IsNullOrWhiteSpace(item.ContentHash)
                    ? ComputeHash(
                        item.Source,
                        item.FixtureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        item.CourseName,
                        item.ScheduledOff,
                        item.RaceTitle,
                        item.NormalizedHorseName,
                        item.Bookmaker,
                        item.DecimalOdds)
                    : item.ContentHash;
                long? existing = connection.QueryFirstOrDefault<long?>(
                    @"SELECT BookmakerOddsSnapshotId
                      FROM dbo.BookmakerOddsSnapshot
                      WHERE Source = @Source
                        AND FixtureDate = @FixtureDate
                        AND ISNULL(RaceTitle, '') = ISNULL(@RaceTitle, '')
                        AND NormalizedHorseName = @NormalizedHorseName
                        AND Bookmaker = @Bookmaker
                        AND ContentHash = @ContentHash;",
                    new
                    {
                        Source = Truncate(item.Source, 32) ?? "SportingLife",
                        FixtureDate = item.FixtureDate.Date,
                        RaceTitle = Truncate(item.RaceTitle, 512),
                        NormalizedHorseName = Truncate(item.NormalizedHorseName, 256),
                        Bookmaker = Truncate(item.Bookmaker, 128),
                        item.ContentHash
                    },
                    transaction);

                if (existing.HasValue)
                {
                    connection.Execute(
                        @"UPDATE dbo.BookmakerOddsSnapshot
                          SET LastObservedUtc = @LastObservedUtc,
                              CapturedUtc = CASE WHEN CapturedUtc > @CapturedUtc THEN @CapturedUtc ELSE CapturedUtc END
                          WHERE BookmakerOddsSnapshotId = @Id;",
                        new { Id = existing.Value, item.LastObservedUtc, item.CapturedUtc },
                        transaction);
                    touched++;
                    continue;
                }

                connection.Execute(
                    @"INSERT INTO dbo.BookmakerOddsSnapshot
                        (Source, RaceId, UpcomingRaceId, MarketId, FixtureDate, CourseName,
                         ScheduledOff, RaceTitle, HorseName, NormalizedHorseName, ClothNumber,
                         Bookmaker, DecimalOdds, FractionalOdds, BestOdds, MarketName,
                         CapturedUtc, LastObservedUtc, ContentHash)
                      VALUES
                        (@Source, @RaceId, @UpcomingRaceId, @MarketId, @FixtureDate, @CourseName,
                         @ScheduledOff, @RaceTitle, @HorseName, @NormalizedHorseName, @ClothNumber,
                         @Bookmaker, @DecimalOdds, @FractionalOdds, @BestOdds, @MarketName,
                         @CapturedUtc, @LastObservedUtc, @ContentHash);",
                    new
                    {
                        Source = Truncate(item.Source, 32) ?? "SportingLife",
                        item.RaceId,
                        item.UpcomingRaceId,
                        MarketId = Truncate(item.MarketId, 64),
                        FixtureDate = item.FixtureDate.Date,
                        CourseName = Truncate(item.CourseName, 256),
                        item.ScheduledOff,
                        RaceTitle = Truncate(item.RaceTitle, 512),
                        HorseName = Truncate(item.HorseName, 256),
                        NormalizedHorseName = Truncate(item.NormalizedHorseName, 256),
                        item.ClothNumber,
                        Bookmaker = Truncate(item.Bookmaker, 128),
                        item.DecimalOdds,
                        FractionalOdds = Truncate(item.FractionalOdds, 32),
                        item.BestOdds,
                        MarketName = Truncate(item.MarketName, 128),
                        item.CapturedUtc,
                        item.LastObservedUtc,
                        item.ContentHash
                    },
                    transaction);
                inserted++;
                touched++;
            }

            transaction.Commit();
            return (inserted, touched);
        }

        public (int Inserted, int Touched) UpsertRunnerRatings(IEnumerable<RunnerRatingSnapshot> snapshots)
        {
            var list = (snapshots ?? Enumerable.Empty<RunnerRatingSnapshot>())
                .Where(item => item is not null &&
                               !string.IsNullOrWhiteSpace(item.Source) &&
                               !string.IsNullOrWhiteSpace(item.NormalizedHorseName))
                .ToList();
            if (list.Count == 0)
            {
                return (0, 0);
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            int inserted = 0;
            int touched = 0;
            foreach (var item in list)
            {
                item.ContentHash = string.IsNullOrWhiteSpace(item.ContentHash)
                    ? ComputeHash(
                        item.Source,
                        item.FixtureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        item.CourseName,
                        item.ScheduledOff,
                        item.RaceTitle,
                        item.NormalizedHorseName,
                        item.TimeformStars,
                        item.TimeformRating123,
                        item.OfficialRating,
                        item.PerformanceFigure,
                        item.RatingValue,
                        item.IsPreRace)
                    : item.ContentHash;
                long? existing = connection.QueryFirstOrDefault<long?>(
                    @"SELECT RunnerRatingSnapshotId
                      FROM dbo.RunnerRatingSnapshot
                      WHERE Source = @Source
                        AND FixtureDate = @FixtureDate
                        AND ISNULL(RaceTitle, '') = ISNULL(@RaceTitle, '')
                        AND NormalizedHorseName = @NormalizedHorseName
                        AND IsPreRace = @IsPreRace
                        AND ContentHash = @ContentHash;",
                    new
                    {
                        Source = Truncate(item.Source, 32),
                        FixtureDate = item.FixtureDate.Date,
                        RaceTitle = Truncate(item.RaceTitle, 512),
                        NormalizedHorseName = Truncate(item.NormalizedHorseName, 256),
                        item.IsPreRace,
                        item.ContentHash
                    },
                    transaction);

                if (existing.HasValue)
                {
                    connection.Execute(
                        @"UPDATE dbo.RunnerRatingSnapshot
                          SET LastObservedUtc = @LastObservedUtc
                          WHERE RunnerRatingSnapshotId = @Id;",
                        new { Id = existing.Value, item.LastObservedUtc },
                        transaction);
                    touched++;
                    continue;
                }

                connection.Execute(
                    @"INSERT INTO dbo.RunnerRatingSnapshot
                        (Source, RaceId, UpcomingRaceId, FixtureDate, CourseName, ScheduledOff,
                         RaceTitle, HorseName, NormalizedHorseName, ClothNumber, CapturedUtc,
                         LastObservedUtc, TimeformStars, TimeformRating123, OfficialRating,
                         PerformanceFigure, RatingValue, RatingType, IsPreRace, ContentHash)
                      VALUES
                        (@Source, @RaceId, @UpcomingRaceId, @FixtureDate, @CourseName, @ScheduledOff,
                         @RaceTitle, @HorseName, @NormalizedHorseName, @ClothNumber, @CapturedUtc,
                         @LastObservedUtc, @TimeformStars, @TimeformRating123, @OfficialRating,
                         @PerformanceFigure, @RatingValue, @RatingType, @IsPreRace, @ContentHash);",
                    new
                    {
                        Source = Truncate(item.Source, 32),
                        item.RaceId,
                        item.UpcomingRaceId,
                        FixtureDate = item.FixtureDate.Date,
                        CourseName = Truncate(item.CourseName, 256),
                        item.ScheduledOff,
                        RaceTitle = Truncate(item.RaceTitle, 512),
                        HorseName = Truncate(item.HorseName, 256),
                        NormalizedHorseName = Truncate(item.NormalizedHorseName, 256),
                        item.ClothNumber,
                        item.CapturedUtc,
                        item.LastObservedUtc,
                        item.TimeformStars,
                        item.TimeformRating123,
                        item.OfficialRating,
                        item.PerformanceFigure,
                        item.RatingValue,
                        RatingType = Truncate(item.RatingType, 32),
                        item.IsPreRace,
                        item.ContentHash
                    },
                    transaction);
                inserted++;
                touched++;
            }

            transaction.Commit();
            return (inserted, touched);
        }

        public (int Inserted, int Touched) UpsertTrackingData(IEnumerable<RunnerTrackingData> rows)
        {
            var list = (rows ?? Enumerable.Empty<RunnerTrackingData>())
                .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Source))
                .ToList();
            if (list.Count == 0)
            {
                return (0, 0);
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            int inserted = 0;
            int touched = 0;
            foreach (var item in list)
            {
                item.ContentHash = string.IsNullOrWhiteSpace(item.ContentHash)
                    ? ComputeHash(
                        item.Source,
                        item.FixtureDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        item.CourseName,
                        item.NormalizedHorseName,
                        item.GroundLossLengths,
                        item.GroundLossYards,
                        item.WideTripFlag,
                        item.WideTripYards,
                        item.StrideLengthM,
                        item.StrideFrequencyHz,
                        item.MaxSpeedMps,
                        item.AverageSpeedMps,
                        item.SourceKey)
                    : item.ContentHash;
                long? existing = connection.QueryFirstOrDefault<long?>(
                    @"SELECT RunnerTrackingDataId
                      FROM dbo.RunnerTrackingData
                      WHERE Source = @Source
                        AND ISNULL(FixtureDate, '1900-01-01') = ISNULL(@FixtureDate, '1900-01-01')
                        AND ISNULL(CourseName, '') = ISNULL(@CourseName, '')
                        AND NormalizedHorseName = @NormalizedHorseName
                        AND ContentHash = @ContentHash;",
                    new
                    {
                        Source = Truncate(item.Source, 32),
                        FixtureDate = item.FixtureDate?.Date,
                        CourseName = Truncate(item.CourseName, 256),
                        NormalizedHorseName = Truncate(item.NormalizedHorseName, 256),
                        item.ContentHash
                    },
                    transaction);

                if (existing.HasValue)
                {
                    touched++;
                    continue;
                }

                connection.Execute(
                    @"INSERT INTO dbo.RunnerTrackingData
                        (Source, RaceId, FixtureDate, CourseName, HorseName, NormalizedHorseName,
                         GroundLossLengths, GroundLossYards, WideTripFlag, WideTripYards,
                         StrideLengthM, StrideFrequencyHz, EarlyPositionNorm, ClosingPositionNorm,
                         MaxSpeedMps, AverageSpeedMps, PositionDataJson, CapturedUtc, SourceKey, ContentHash)
                      VALUES
                        (@Source, @RaceId, @FixtureDate, @CourseName, @HorseName, @NormalizedHorseName,
                         @GroundLossLengths, @GroundLossYards, @WideTripFlag, @WideTripYards,
                         @StrideLengthM, @StrideFrequencyHz, @EarlyPositionNorm, @ClosingPositionNorm,
                         @MaxSpeedMps, @AverageSpeedMps, @PositionDataJson, @CapturedUtc, @SourceKey, @ContentHash);",
                    new
                    {
                        Source = Truncate(item.Source, 32),
                        item.RaceId,
                        FixtureDate = item.FixtureDate?.Date,
                        CourseName = Truncate(item.CourseName, 256),
                        HorseName = Truncate(item.HorseName, 256),
                        NormalizedHorseName = Truncate(item.NormalizedHorseName, 256),
                        item.GroundLossLengths,
                        item.GroundLossYards,
                        item.WideTripFlag,
                        item.WideTripYards,
                        item.StrideLengthM,
                        item.StrideFrequencyHz,
                        item.EarlyPositionNorm,
                        item.ClosingPositionNorm,
                        item.MaxSpeedMps,
                        item.AverageSpeedMps,
                        item.PositionDataJson,
                        item.CapturedUtc,
                        SourceKey = Truncate(item.SourceKey, 256),
                        item.ContentHash
                    },
                    transaction);
                inserted++;
                touched++;
            }

            transaction.Commit();
            return (inserted, touched);
        }

        public int? TryFindUpcomingRaceId(DateTime raceDate, string? raceTitle, string? venueName)
        {
            try
            {
                using var connection = OpenConnection();
                return connection.QueryFirstOrDefault<int?>(
                    @"SELECT TOP (1) UpcomingRaceId
                      FROM dbo.UpcomingRaces
                      WHERE RaceDate = @RaceDate
                        AND (@VenueName IS NULL OR VenueName = @VenueName)
                        AND (@RaceTitle IS NULL OR Title = @RaceTitle)
                      ORDER BY LastUpdatedUtc DESC, UpcomingRaceId DESC;",
                    new
                    {
                        RaceDate = raceDate.Date,
                        VenueName = Truncate(venueName, 256),
                        RaceTitle = Truncate(raceTitle, 512)
                    });
            }
            catch
            {
                return null;
            }
        }

        public string? TryFindUpcomingMarketId(int upcomingRaceId)
        {
            try
            {
                using var connection = OpenConnection();
                return connection.QueryFirstOrDefault<string?>(
                    "SELECT MarketId FROM dbo.UpcomingRaces WHERE UpcomingRaceId = @UpcomingRaceId;",
                    new { UpcomingRaceId = upcomingRaceId });
            }
            catch
            {
                return null;
            }
        }

        public bool HasMarketBookSnapshotNear(
            string? marketId,
            DateTime fixtureDate,
            TimeSpan? scheduledOff,
            string? raceTitle,
            DateTime targetUtc,
            int toleranceMinutes)
        {
            if (string.IsNullOrWhiteSpace(marketId))
            {
                return false;
            }
            using var connection = OpenConnection();
            return connection.ExecuteScalar<int>(
                @"SELECT COUNT(*)
                  FROM dbo.MarketBookSnapshot
                  WHERE Source = N'BetfairLive'
                    AND MarketId = @MarketId
                    AND CapturedUtc >= @FromUtc
                    AND CapturedUtc <= @ToUtc;",
                new
                {
                    MarketId = Truncate(marketId, 64),
                    FromUtc = targetUtc.AddMinutes(-Math.Max(1, toleranceMinutes)),
                    ToUtc = targetUtc.AddMinutes(Math.Max(1, toleranceMinutes))
                }) > 0;
        }

        public bool HasBookmakerOddsNear(
            DateTime fixtureDate,
            string? courseName,
            TimeSpan? scheduledOff,
            string? raceTitle,
            DateTime targetUtc,
            int toleranceMinutes)
        {
            using var connection = OpenConnection();
            return connection.ExecuteScalar<int>(
                @"SELECT COUNT(*)
                  FROM dbo.BookmakerOddsSnapshot
                  WHERE Source = N'SportingLife'
                    AND FixtureDate = @FixtureDate
                    AND ISNULL(CourseName, '') = ISNULL(@CourseName, '')
                    AND ISNULL(ScheduledOff, '00:00:00') = ISNULL(@ScheduledOff, '00:00:00')
                    AND ISNULL(RaceTitle, '') = ISNULL(@RaceTitle, '')
                    AND CapturedUtc >= @FromUtc
                    AND CapturedUtc <= @ToUtc;",
                new
                {
                    FixtureDate = fixtureDate.Date,
                    CourseName = Truncate(courseName, 256) ?? string.Empty,
                    ScheduledOff = scheduledOff,
                    RaceTitle = Truncate(raceTitle, 512) ?? string.Empty,
                    FromUtc = targetUtc.AddMinutes(-Math.Max(1, toleranceMinutes)),
                    ToUtc = targetUtc.AddMinutes(Math.Max(1, toleranceMinutes))
                }) > 0;
        }

        /// <summary>
        /// Resolves the internal RaceId for an upcoming/historical fixture when
        /// a matching Race row already exists. Returns null before results are
        /// imported; callers still keep the fixture date/course/off keys.
        /// </summary>
        public int? TryResolveRaceId(
            DateTime fixtureDate,
            string? courseName,
            TimeSpan? scheduledOff,
            string? raceTitle)
        {
            if (string.IsNullOrWhiteSpace(courseName))
            {
                return null;
            }

            using var connection = OpenConnection();
            var rows = connection.Query<RaceCandidateRow>(
                @"SELECT r.RaceId, r.CourseId, c.Name AS CourseName, r.ScheduledOff, r.Title
                  FROM dbo.Race r
                  JOIN dbo.Course c ON c.CourseId = r.CourseId
                  WHERE r.RaceDate = @RaceDate;",
                new { RaceDate = fixtureDate.Date }).ToList();
            if (rows.Count == 0)
            {
                return null;
            }

            var candidates = rows.Select(row => new RaceBackfillCandidate
            {
                RaceId = row.RaceId,
                CourseId = row.CourseId,
                CourseName = row.CourseName ?? string.Empty,
                ScheduledOff = row.ScheduledOff,
                Title = row.Title
            }).ToList();

            DateTime local = scheduledOff.HasValue
                ? fixtureDate.Date + scheduledOff.Value
                : fixtureDate.Date.AddHours(12);
            DateTimeOffset scheduled = BhaRacecardParser.ToUkOffset(local);
            return RacingTvDataParser.MatchRace(candidates, courseName, scheduled, raceTitle)?.RaceId;
        }

        private static string? Truncate(string? value, int maxLength)
            => string.IsNullOrEmpty(value) || value.Length <= maxLength
                ? value
                : value.Substring(0, maxLength);

        private sealed class RaceCandidateRow
        {
            public int RaceId { get; set; }
            public short CourseId { get; set; }
            public string? CourseName { get; set; }
            public TimeSpan? ScheduledOff { get; set; }
            public string? Title { get; set; }
        }
    }
}
