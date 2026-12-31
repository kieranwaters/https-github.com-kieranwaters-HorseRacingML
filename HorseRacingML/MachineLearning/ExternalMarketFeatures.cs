using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dapper;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Preloads prospective capture tables (exchange order-book snapshots,
    /// multi-bookmaker odds panel and independent rating snapshots) once per
    /// feature-engineering pass and indexes them by race, market and the
    /// date/course/off fixture key so historical and live rows resolve the same
    /// pre-off observations.
    /// </summary>
    internal sealed class ExternalMarketFeatureLookup
    {
        private readonly Dictionary<string, List<MarketBookSnapshot>> _marketBookByMarketHorse = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<MarketBookSnapshot>> _marketBookByRaceHorse = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<MarketBookSnapshot>> _marketBookByFixtureHorse = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<BookmakerOddsSnapshot>> _oddsByRaceHorse = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<BookmakerOddsSnapshot>> _oddsByFixtureHorse = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<RunnerRatingSnapshot>> _ratingByRaceHorse = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<RunnerRatingSnapshot>> _ratingByFixtureHorse = new(StringComparer.OrdinalIgnoreCase);

        public static ExternalMarketFeatureLookup Empty { get; } = new();

        internal static bool RequiresMarketBookSnapshots(FeatureBlocks enabledBlocks)
            => enabledBlocks.HasFlag(FeatureBlocks.MarketBook) ||
               enabledBlocks.HasFlag(FeatureBlocks.MarketLiquidity);

        internal static bool RequiresBookmakerOddsSnapshots(FeatureBlocks enabledBlocks)
            => enabledBlocks.HasFlag(FeatureBlocks.BookmakerOddsPanel);

        internal static bool RequiresRunnerRatingSnapshots(FeatureBlocks enabledBlocks)
            => enabledBlocks.HasFlag(FeatureBlocks.IndependentRatings);

        public static ExternalMarketFeatureLookup Load(SqlConnection connection)
            => Load(connection, FeatureBlockNames.All);

        public static ExternalMarketFeatureLookup Load(
            SqlConnection connection,
            FeatureBlocks enabledBlocks,
            DateTime? minimumFixtureDate = null,
            DateTime? maximumFixtureDate = null)
        {
            var lookup = new ExternalMarketFeatureLookup();
            bool loadMarketBook = RequiresMarketBookSnapshots(enabledBlocks);
            bool loadBookmakerOdds = RequiresBookmakerOddsSnapshots(enabledBlocks);
            bool loadRatings = RequiresRunnerRatingSnapshots(enabledBlocks);
            if (connection is null || (!loadMarketBook && !loadBookmakerOdds && !loadRatings))
            {
                return lookup;
            }

            var parameters = new
            {
                MinFixtureDate = minimumFixtureDate?.Date,
                MaxFixtureDate = maximumFixtureDate?.Date
            };
            const string dateFilter = @"
                          WHERE (@MinFixtureDate IS NULL OR FixtureDate IS NULL OR FixtureDate >= @MinFixtureDate)
                            AND (@MaxFixtureDate IS NULL OR FixtureDate IS NULL OR FixtureDate <= @MaxFixtureDate)";

            try
            {
                if (loadMarketBook && TableExists(connection, "dbo.MarketBookSnapshot"))
                {
                    foreach (var row in connection.Query<MarketBookSnapshot>(
                        @"SELECT MarketId, RaceId, FixtureDate, CourseName, ScheduledOff,
                                 HorseName, NormalizedHorseName, CapturedUtc,
                                 BackPrice1, BackPrice2, BackPrice3, BackSize1, BackSize2, BackSize3,
                                 LayPrice1, LayPrice2, LayPrice3, LaySize1, LaySize2, LaySize3,
                                 MarketTotalMatched, ProjectedSP, BackBookPercentage, LayBookPercentage
                          FROM dbo.MarketBookSnapshot" + dateFilter + @"
                          ORDER BY CapturedUtc, MarketBookSnapshotId",
                        parameters,
                        commandTimeout: 6000,
                        buffered: false))
                    {
                        string horse = NormalizeHorse(row.NormalizedHorseName ?? row.HorseName);
                        if (string.IsNullOrEmpty(horse))
                        {
                            continue;
                        }
                        if (!string.IsNullOrWhiteSpace(row.MarketId))
                        {
                            Add(lookup._marketBookByMarketHorse, $"{row.MarketId}|{horse}", row);
                        }
                        if (row.RaceId.HasValue)
                        {
                            Add(lookup._marketBookByRaceHorse, $"{row.RaceId.Value}|{horse}", row);
                        }
                        string? fixtureKey = BuildFixtureKey(
                            row.FixtureDate,
                            row.CourseName,
                            row.ScheduledOff,
                            horse);
                        if (!string.IsNullOrEmpty(fixtureKey))
                        {
                            Add(lookup._marketBookByFixtureHorse, fixtureKey!, row);
                        }
                    }
                }

                if (loadBookmakerOdds && TableExists(connection, "dbo.BookmakerOddsSnapshot"))
                {
                    foreach (var row in connection.Query<BookmakerOddsSnapshot>(
                        @"SELECT RaceId, FixtureDate, CourseName, ScheduledOff,
                                 HorseName, NormalizedHorseName, Bookmaker, DecimalOdds, CapturedUtc
                          FROM dbo.BookmakerOddsSnapshot" + dateFilter + @"
                          ORDER BY CapturedUtc, BookmakerOddsSnapshotId",
                        parameters,
                        commandTimeout: 6000,
                        buffered: false))
                    {
                        string horse = NormalizeHorse(row.NormalizedHorseName ?? row.HorseName);
                        if (string.IsNullOrEmpty(horse))
                        {
                            continue;
                        }
                        if (row.RaceId.HasValue)
                        {
                            Add(lookup._oddsByRaceHorse, $"{row.RaceId.Value}|{horse}", row);
                        }
                        string fixtureKey = BuildFixtureKey(row.FixtureDate, row.CourseName, row.ScheduledOff, horse);
                        if (!string.IsNullOrEmpty(fixtureKey))
                        {
                            Add(lookup._oddsByFixtureHorse, fixtureKey, row);
                        }
                    }
                }

                if (loadRatings && TableExists(connection, "dbo.RunnerRatingSnapshot"))
                {
                    foreach (var row in connection.Query<RunnerRatingSnapshot>(
                        @"SELECT RaceId, FixtureDate, CourseName, ScheduledOff,
                                 HorseName, NormalizedHorseName, CapturedUtc,
                                 TimeformStars, TimeformRating123, RatingValue
                          FROM dbo.RunnerRatingSnapshot
                          WHERE IsPreRace = 1" + dateFilter.Replace("WHERE", "AND", StringComparison.Ordinal) + @"
                          ORDER BY CapturedUtc, RunnerRatingSnapshotId",
                        parameters,
                        commandTimeout: 6000,
                        buffered: false))
                    {
                        string horse = NormalizeHorse(row.NormalizedHorseName ?? row.HorseName);
                        if (string.IsNullOrEmpty(horse))
                        {
                            continue;
                        }
                        if (row.RaceId.HasValue)
                        {
                            Add(lookup._ratingByRaceHorse, $"{row.RaceId.Value}|{horse}", row);
                        }
                        string fixtureKey = BuildFixtureKey(row.FixtureDate, row.CourseName, row.ScheduledOff, horse);
                        if (!string.IsNullOrEmpty(fixtureKey))
                        {
                            Add(lookup._ratingByFixtureHorse, fixtureKey, row);
                        }
                    }
                }
            }
            catch
            {
                // Missing tables or a pre-migration database simply yield an
                // empty lookup; the blocks remain neutral with missing flags.
            }

            return lookup;
        }

        private static bool TableExists(SqlConnection connection, string tableName)
        {
            try
            {
                return connection.ExecuteScalar<int>(
                    "SELECT CASE WHEN OBJECT_ID(@Name, N'U') IS NULL THEN 0 ELSE 1 END;",
                    new { Name = tableName }) == 1;
            }
            catch
            {
                return false;
            }
        }

        private static void Add<T>(Dictionary<string, List<T>> map, string key, T value)
        {
            if (!map.TryGetValue(key, out var list))
            {
                list = new List<T>();
                map[key] = list;
            }
            list.Add(value);
        }

        internal static string NormalizeHorse(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }
            string normalized = RunnerMatcher.NormalizeHorseName(name);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }
            return name.Trim().ToLowerInvariant();
        }

        internal static string NormalizeCourse(string? course)
        {
            if (string.IsNullOrWhiteSpace(course))
            {
                return string.Empty;
            }
            return new string(course.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        }

        internal static string BuildFixtureKey(DateTime? date, string? courseName, TimeSpan? scheduledOff, string horse)
        {
            if (!date.HasValue || string.IsNullOrEmpty(horse))
            {
                return string.Empty;
            }
            string course = NormalizeCourse(courseName);
            string off = scheduledOff.HasValue
                ? scheduledOff.Value.ToString(@"hh\:mm", CultureInfo.InvariantCulture)
                : string.Empty;
            return $"{date.Value:yyyy-MM-dd}|{course}|{off}|{horse}";
        }

        internal IReadOnlyList<MarketBookSnapshot> GetMarketBook(Dictionary<string, object?> row)
        {
            string horse = NormalizeHorse(RowString(row, "HorseName"));
            if (string.IsNullOrEmpty(horse))
            {
                return Array.Empty<MarketBookSnapshot>();
            }

            string? marketId = RowString(row, "BetfairMarketId") ?? RowString(row, "MarketId");
            if (!string.IsNullOrWhiteSpace(marketId) &&
                _marketBookByMarketHorse.TryGetValue($"{marketId}|{horse}", out var byMarket))
            {
                return byMarket;
            }

            if (TryRowInt(row, "RaceId", out int raceId) &&
                raceId > 0 &&
                _marketBookByRaceHorse.TryGetValue($"{raceId}|{horse}", out var byRace))
            {
                return byRace;
            }

            if (TryRowDate(row, "RaceDate", out var raceDate) &&
                TryRowTime(row, "ScheduledOff", out var scheduledOff))
            {
                string? courseName = RowString(row, "CourseName");
                string key = BuildFixtureKey(raceDate, courseName, scheduledOff, horse);
                if (_marketBookByFixtureHorse.TryGetValue(key, out var byFixture))
                {
                    return byFixture;
                }
                // Course aliases (e.g. "Kempton Park" vs "Kempton") can differ
                // between feeds; fall back to a scan over the (small) fixture
                // map when an exact key misses.
                if (!string.IsNullOrEmpty(courseName))
                {
                    return _marketBookByFixtureHorse
                        .Where(pair => pair.Key.StartsWith($"{raceDate:yyyy-MM-dd}|", StringComparison.OrdinalIgnoreCase) &&
                                       pair.Key.Contains("|" + horse, StringComparison.OrdinalIgnoreCase) &&
                                       RacingTvDataParser.CourseNamesMatch(
                                           pair.Key.Split('|')[1],
                                           courseName))
                        .SelectMany(pair => pair.Value)
                        .OrderBy(snapshot => snapshot.CapturedUtc)
                        .ToList();
                }
            }

            return Array.Empty<MarketBookSnapshot>();
        }

        internal IReadOnlyList<BookmakerOddsSnapshot> GetOdds(Dictionary<string, object?> row)
        {
            string horse = NormalizeHorse(RowString(row, "HorseName"));
            if (string.IsNullOrEmpty(horse))
            {
                return Array.Empty<BookmakerOddsSnapshot>();
            }

            if (TryRowInt(row, "RaceId", out int raceId) &&
                raceId > 0 &&
                _oddsByRaceHorse.TryGetValue($"{raceId}|{horse}", out var byRace))
            {
                return byRace;
            }

            if (TryRowDate(row, "RaceDate", out var raceDate) &&
                TryRowTime(row, "ScheduledOff", out var scheduledOff))
            {
                string key = BuildFixtureKey(raceDate, RowString(row, "CourseName"), scheduledOff, horse);
                if (_oddsByFixtureHorse.TryGetValue(key, out var byFixture))
                {
                    return byFixture;
                }
            }
            return Array.Empty<BookmakerOddsSnapshot>();
        }

        internal RunnerRatingSnapshot? GetRating(
            Dictionary<string, object?> row,
            DateTime? cutoffUtc = null)
        {
            string horse = NormalizeHorse(RowString(row, "HorseName"));
            if (string.IsNullOrEmpty(horse))
            {
                return null;
            }
            if (TryRowInt(row, "RaceId", out int raceId) &&
                raceId > 0 &&
                _ratingByRaceHorse.TryGetValue($"{raceId}|{horse}", out var byRace))
            {
                return SelectLatestRating(byRace, cutoffUtc);
            }
            if (TryRowDate(row, "RaceDate", out var raceDate) &&
                TryRowTime(row, "ScheduledOff", out var scheduledOff))
            {
                string key = BuildFixtureKey(raceDate, RowString(row, "CourseName"), scheduledOff, horse);
                if (_ratingByFixtureHorse.TryGetValue(key, out var byFixture))
                {
                    return SelectLatestRating(byFixture, cutoffUtc);
                }
            }
            return null;
        }

        private static RunnerRatingSnapshot? SelectLatestRating(
            IReadOnlyList<RunnerRatingSnapshot> snapshots,
            DateTime? cutoffUtc)
        {
            RunnerRatingSnapshot? best = null;
            foreach (var snapshot in snapshots)
            {
                if (snapshot is null)
                {
                    continue;
                }
                if (cutoffUtc.HasValue && snapshot.CapturedUtc > cutoffUtc.Value)
                {
                    continue;
                }
                if (best is null ||
                    snapshot.CapturedUtc > best.CapturedUtc ||
                    (snapshot.CapturedUtc == best.CapturedUtc &&
                     snapshot.RunnerRatingSnapshotId > best.RunnerRatingSnapshotId))
                {
                    best = snapshot;
                }
            }
            return best;
        }

        internal static string RowString(Dictionary<string, object?> row, string key)
            => row.TryGetValue(key, out var value) ? value as string ?? string.Empty : string.Empty;

        internal static bool TryRowInt(Dictionary<string, object?> row, string key, out int value)
        {
            value = 0;
            if (!row.TryGetValue(key, out var raw) || raw is null)
            {
                return false;
            }
            if (raw is int i) { value = i; return true; }
            return int.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), out value);
        }

        internal static bool TryRowDate(Dictionary<string, object?> row, string key, out DateTime value)
        {
            value = default;
            if (!row.TryGetValue(key, out var raw) || raw is null)
            {
                return false;
            }
            if (raw is DateTime dt) { value = dt.Date; return true; }
            return DateTime.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), out value);
        }

        internal static bool TryRowTime(Dictionary<string, object?> row, string key, out TimeSpan value)
        {
            value = default;
            if (!row.TryGetValue(key, out var raw) || raw is null)
            {
                return false;
            }
            if (raw is TimeSpan ts) { value = ts; return true; }
            return TimeSpan.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), out value);
        }
    }

    /// <summary>
    /// Computes pre-off order-book, multi-bookmaker odds-panel and independent
    /// rating features from the lookup snapshot data. All features are
    /// neutral-zero with explicit missing flags when data is unavailable.
    /// </summary>
    internal static class ExternalMarketFeatureCalculator
    {
        private static readonly Lazy<TimeZoneInfo> UkZone = new(() =>
        {
            foreach (string id in new[] { "GMT Standard Time", "Europe/London" })
            {
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch { }
            }
            return TimeZoneInfo.Local;
        });

        private static readonly Dictionary<string, string> TimeZoneAliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Europe/London"] = "GMT Standard Time",
            ["Europe/Dublin"] = "GMT Standard Time",
            ["Europe/Paris"] = "Romance Standard Time",
            ["America/New_York"] = "Eastern Standard Time",
            ["America/Chicago"] = "Central Standard Time",
            ["America/Denver"] = "Mountain Standard Time",
            ["America/Los_Angeles"] = "Pacific Standard Time",
            ["Australia/Sydney"] = "AUS Eastern Standard Time",
            ["Australia/Melbourne"] = "AUS Eastern Standard Time",
            ["Asia/Tokyo"] = "Tokyo Standard Time"
        };

        private static TimeZoneInfo ResolveCourseTimeZone(string? timeZoneId)
        {
            if (!string.IsNullOrWhiteSpace(timeZoneId))
            {
                string trimmed = timeZoneId.Trim();
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(trimmed);
                }
                catch (TimeZoneNotFoundException)
                {
                }
                catch (InvalidTimeZoneException)
                {
                }

                if (TimeZoneAliases.TryGetValue(trimmed, out string? windowsId))
                {
                    try
                    {
                        return TimeZoneInfo.FindSystemTimeZoneById(windowsId);
                    }
                    catch (TimeZoneNotFoundException)
                    {
                    }
                    catch (InvalidTimeZoneException)
                    {
                    }
                }
            }

            return UkZone.Value;
        }

        public static DateTime? ResolveCutoffUtc(Dictionary<string, object?> row, int anchorMinutes)
        {
            if (!ExternalMarketFeatureLookup.TryRowDate(row, "RaceDate", out var date) ||
                !ExternalMarketFeatureLookup.TryRowTime(row, "ScheduledOff", out var off))
            {
                return null;
            }
            DateTime local = DateTime.SpecifyKind(date.Date + off, DateTimeKind.Unspecified);
            try
            {
                var zone = ResolveCourseTimeZone(ExternalMarketFeatureLookup.RowString(row, "CourseTimeZoneId"));
                DateTime offUtc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
                return offUtc.AddMinutes(-Math.Max(0, anchorMinutes));
            }
            catch
            {
                return null;
            }
        }

        public static void ApplyMarketBookAndLiquidity(
            Dictionary<string, object?> row,
            ExternalMarketFeatureLookup lookup,
            DateTime cutoffUtc)
        {
            var snapshots = lookup.GetMarketBook(row)
                .Where(snapshot => snapshot.CapturedUtc <= cutoffUtc)
                .OrderBy(snapshot => snapshot.CapturedUtc)
                .ToList();

            if (snapshots.Count == 0)
            {
                SetNeutralMarketBook(row);
                return;
            }

            var latest = snapshots[^1];
            var first = snapshots[0];
            decimal backDepth = SumDepth(latest.BackSize1, latest.BackSize2, latest.BackSize3);
            decimal layDepth = SumDepth(latest.LaySize1, latest.LaySize2, latest.LaySize3);
            bool hasDepth = backDepth > 0m || layDepth > 0m;
            decimal firstBackDepth = SumDepth(first.BackSize1, first.BackSize2, first.BackSize3);
            decimal firstLayDepth = SumDepth(first.LaySize1, first.LaySize2, first.LaySize3);
            bool firstHasDepth = firstBackDepth > 0m || firstLayDepth > 0m;

            row["MarketBookHasSnapshot"] = 1f;
            row["MarketBookHasDepth"] = hasDepth ? 1f : 0f;
            float latestSpread = Spread(latest.LayPrice1, latest.BackPrice1);
            row["MarketBookSpread"] = latestSpread;
            row["MarketBookSpreadLog"] = SpreadLog(latest.LayPrice1, latest.BackPrice1);
            row["MarketBookSpreadChange"] =
                latestSpread - Spread(first.LayPrice1, first.BackPrice1);
            float latestImbalance = hasDepth
                ? (float)((backDepth - layDepth) / (backDepth + layDepth))
                : 0f;
            float firstImbalance = firstHasDepth
                ? (float)((firstBackDepth - firstLayDepth) / (firstBackDepth + firstLayDepth))
                : 0f;
            row["MarketBookImbalance"] = latestImbalance;
            row["MarketBookImbalanceChange"] = latestImbalance - firstImbalance;
            row["MarketBookDepthBackLog"] = (float)Math.Log(1.0 + (double)backDepth);
            row["MarketBookDepthLayLog"] = (float)Math.Log(1.0 + (double)layDepth);
            row["MarketBookVolumeWeightedBackLog"] = VolumeWeightedLogPrice(
                (latest.BackPrice1, latest.BackSize1),
                (latest.BackPrice2, latest.BackSize2),
                (latest.BackPrice3, latest.BackSize3));
            row["MarketBookVolumeWeightedLayLog"] = VolumeWeightedLogPrice(
                (latest.LayPrice1, latest.LaySize1),
                (latest.LayPrice2, latest.LaySize2),
                (latest.LayPrice3, latest.LaySize3));

            decimal? matched = snapshots
                .Select(snapshot => snapshot.MarketTotalMatched)
                .Where(value => value.HasValue && value.Value > 0m)
                .Select(value => value!.Value)
                .DefaultIfEmpty()
                .Max();
            bool hasMatched = matched > 0m;
            row["MarketBookMatchedLog"] = hasMatched ? (float)Math.Log(1.0 + (double)matched) : 0f;

            double minutes = Math.Max(1.0, (latest.CapturedUtc - first.CapturedUtc).TotalMinutes);
            decimal firstMatched = snapshots.FirstOrDefault(s => s.MarketTotalMatched > 0m)?.MarketTotalMatched ?? 0m;
            row["MarketBookMatchedAccel"] = hasMatched && firstMatched > 0m
                ? (float)((Math.Log(1.0 + (double)matched) - Math.Log(1.0 + (double)firstMatched)) / minutes * 60.0)
                : 0f;

            decimal firstBack = snapshots.Select(s => s.BackPrice1).Where(v => v > 1m).Select(v => v!.Value).DefaultIfEmpty(0m).First();
            decimal latestBack = latest.BackPrice1 ?? snapshots.Select(s => s.BackPrice1).Where(v => v > 1m).Select(v => v!.Value).DefaultIfEmpty(0m).Last();
            float steam = firstBack > 1m && latestBack > 1m
                ? (float)Math.Log((double)(firstBack / latestBack))
                : 0f;
            row["MarketBookSteam"] = steam;
            float durationHours = Math.Max(0.25f, (float)(latest.CapturedUtc - first.CapturedUtc).TotalHours);
            row["MarketBookSteamPerHour"] = steam / durationHours;
            row["MarketBookLiquidityAdjustedSteam"] = hasMatched
                ? steam / (1f + (float)Math.Log(1.0 + (double)matched))
                : 0f;

            var backPrices = snapshots
                .Select(s => s.BackPrice1)
                .Where(v => v.HasValue && v.Value > 1m)
                .Select(v => v!.Value)
                .ToList();
            bool hasRange = backPrices.Count >= 2 && backPrices.Max() > backPrices.Min();
            row["MarketBookExchangeRangeLog"] = hasRange
                ? (float)Math.Log((double)(backPrices.Max() / backPrices.Min()))
                : 0f;

            bool hasProjectedSp = latest.ProjectedSP is > 1m ||
                                  snapshots.Any(s => s.ProjectedSP is > 1m);
            decimal projectedSp = latest.ProjectedSP is > 1m
                ? latest.ProjectedSP!.Value
                : snapshots.Where(s => s.ProjectedSP is > 1m).Select(s => s.ProjectedSP!.Value).LastOrDefault();
            row["MarketBookProjectedSPLog"] = hasProjectedSp ? (float)Math.Log((double)projectedSp) : 0f;
            row["MarketBookProjectedSPMissing"] = hasProjectedSp ? 0f : 1f;

            var projectedSpSnapshots = snapshots
                .Where(snapshot => snapshot.ProjectedSP is > 1m)
                .OrderBy(snapshot => snapshot.CapturedUtc)
                .ToList();
            bool hasProjectedSpMove = projectedSpSnapshots.Count >= 2 &&
                projectedSpSnapshots[0].CapturedUtc < projectedSpSnapshots[^1].CapturedUtc;
            float projectedSpMove = hasProjectedSpMove
                ? (float)Math.Log((double)(projectedSpSnapshots[0].ProjectedSP!.Value /
                                            projectedSpSnapshots[^1].ProjectedSP!.Value))
                : 0f;
            row["MarketBookProjectedSPMoveLog"] = projectedSpMove;
            row["MarketBookProjectedSPMoveMissing"] = hasProjectedSpMove ? 0f : 1f;

            decimal? backBook = latest.BackBookPercentage ?? snapshots.Select(s => s.BackBookPercentage).Where(v => v.HasValue).Select(v => v!.Value).LastOrDefault();
            decimal? layBook = latest.LayBookPercentage ?? snapshots.Select(s => s.LayBookPercentage).Where(v => v.HasValue).Select(v => v!.Value).LastOrDefault();
            row["MarketBookBookPercentageGap"] = backBook.HasValue && layBook.HasValue
                ? (float)((backBook.Value - layBook.Value) / 100m)
                : 0f;

            // Populate fixed T-window last-traded price columns for live rows
            // when the live capture persisted window snapshots (T-60/30/15/5)
            // and the RunnerFlow path did not provide them.
            foreach (var (window, key) in new[]
            {
                (60, "BetfairLastTradedT60"),
                (30, "BetfairLastTradedT30"),
                (15, "BetfairLastTradedT15"),
                (5, "BetfairLastTradedT5")
            })
            {
                if (TryReadDecimal(row, key) > 1m)
                {
                    continue;
                }

                decimal windowPrice = snapshots
                    .Where(snapshot => snapshot.SnapshotWindowMinutes == window)
                    .OrderByDescending(snapshot => snapshot.CapturedUtc)
                    .Select(snapshot => snapshot.BackPrice1 is > 1m
                        ? snapshot.BackPrice1
                        : snapshot.LastTradedPrice)
                    .FirstOrDefault(price => price is > 1m) ?? 0m;
                if (windowPrice > 1m)
                {
                    row[key] = windowPrice;
                }
            }

            // Populate the existing MarketLiquidity raw columns for live rows
            // that were built without Historical Data imports.
            decimal existingTotal = TryReadDecimal(row, "BetfairTotalMatched");
            if (existingTotal <= 0m && hasMatched)
            {
                row["BetfairTotalMatched"] = matched;
            }
            decimal existingHigh = TryReadDecimal(row, "BetfairPreOffHigh");
            if (existingHigh <= 1m && backPrices.Count > 0)
            {
                row["BetfairPreOffHigh"] = backPrices.Max();
                row["BetfairPreOffLow"] = backPrices.Min();
            }
            decimal existingSp = TryReadDecimal(row, "BetfairProjectedSP");
            if (existingSp <= 1m && hasProjectedSp)
            {
                row["BetfairProjectedSP"] = projectedSp;
            }
        }

        private static decimal TryReadDecimal(Dictionary<string, object?> row, string key)
        {
            if (!row.TryGetValue(key, out var raw) || raw is null)
            {
                return 0m;
            }
            try
            {
                return Convert.ToDecimal(raw, CultureInfo.InvariantCulture);
            }
            catch
            {
                return 0m;
            }
        }

        public static void SetNeutralMarketBook(Dictionary<string, object?> row)
        {
            row["MarketBookHasSnapshot"] = 0f;
            row["MarketBookHasDepth"] = 0f;
            row["MarketBookSpread"] = 0f;
            row["MarketBookSpreadLog"] = 0f;
            row["MarketBookSpreadChange"] = 0f;
            row["MarketBookImbalance"] = 0f;
            row["MarketBookImbalanceChange"] = 0f;
            row["MarketBookDepthBackLog"] = 0f;
            row["MarketBookDepthLayLog"] = 0f;
            row["MarketBookVolumeWeightedBackLog"] = 0f;
            row["MarketBookVolumeWeightedLayLog"] = 0f;
            row["MarketBookMatchedLog"] = 0f;
            row["MarketBookMatchedAccel"] = 0f;
            row["MarketBookSteam"] = 0f;
            row["MarketBookSteamPerHour"] = 0f;
            row["MarketBookLiquidityAdjustedSteam"] = 0f;
            row["MarketBookExchangeRangeLog"] = 0f;
            row["MarketBookProjectedSPLog"] = 0f;
            row["MarketBookProjectedSPMissing"] = 1f;
            row["MarketBookProjectedSPMoveLog"] = 0f;
            row["MarketBookProjectedSPMoveMissing"] = 1f;
            row["MarketBookBookPercentageGap"] = 0f;
        }

        public static void ApplyBookmakerOddsFeatures(
            List<Dictionary<string, object?>> rows,
            ExternalMarketFeatureLookup lookup,
            DateTime cutoffUtc)
        {
            if (rows.Count == 0)
            {
                return;
            }

            var perRowQuotes = new Dictionary<int, Dictionary<string, decimal>>();
            var perRowFirstAverage = new Dictionary<int, (decimal Average, DateTime Captured)>();
            var perRowLastAverage = new Dictionary<int, (decimal Average, DateTime Captured)>();
            var perRowBookmakerCounts = new Dictionary<int, int>();

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var quotes = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                var history = new List<(string Bookmaker, decimal Odds, DateTime Captured)>();
                foreach (var snapshot in lookup.GetOdds(row))
                {
                    if (snapshot.CapturedUtc > cutoffUtc || snapshot.DecimalOdds <= 1m)
                    {
                        continue;
                    }
                    history.Add((snapshot.Bookmaker, snapshot.DecimalOdds, snapshot.CapturedUtc));
                    if (!quotes.TryGetValue(snapshot.Bookmaker, out var existing) ||
                        snapshot.CapturedUtc >= cutoffUtc)
                    {
                        // Rows are ordered by CapturedUtc in the lookup loader;
                        // the last observation per bookmaker is the current one.
                        quotes[snapshot.Bookmaker] = snapshot.DecimalOdds;
                    }
                }
                if (quotes.Count == 0)
                {
                    continue;
                }
                perRowQuotes[i] = quotes;
                perRowBookmakerCounts[i] = quotes.Count;
                var firstGroup = history
                    .GroupBy(item => item.Captured)
                    .OrderBy(group => group.Key)
                    .First();
                perRowFirstAverage[i] = (firstGroup.Average(item => item.Odds), firstGroup.Key);
                var lastGroup = history
                    .GroupBy(item => item.Captured)
                    .OrderBy(group => group.Key)
                    .Last();
                perRowLastAverage[i] = (lastGroup.Average(item => item.Odds), lastGroup.Key);
            }

            // No-vig consensus per bookmaker across the quoted field. If a
            // bookmaker quotes only some runners, normalise over its quoted
            // subset; a single-runner subset is neutral and ignored.
            var consensusProbability = new float[rows.Count];
            var consensusCount = new int[rows.Count];
            var allBookmakers = perRowQuotes.Values
                .SelectMany(map => map.Keys)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (string bookmaker in allBookmakers)
            {
                var quoted = new List<(int Index, decimal Odds)>();
                foreach (var pair in perRowQuotes)
                {
                    if (pair.Value.TryGetValue(bookmaker, out var odds) && odds > 1m)
                    {
                        quoted.Add((pair.Key, odds));
                    }
                }
                if (quoted.Count < 2)
                {
                    continue;
                }
                decimal sum = quoted.Sum(item => 1m / item.Odds);
                if (sum <= 0m)
                {
                    continue;
                }
                foreach (var (index, odds) in quoted)
                {
                    consensusProbability[index] += (float)((1m / odds) / sum);
                    consensusCount[index]++;
                }
            }

            var consensusByIndex = new Dictionary<int, float>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (consensusCount[i] > 0)
                {
                    consensusByIndex[i] = consensusProbability[i] / consensusCount[i];
                }
            }
            float fieldMeanConsensus = consensusByIndex.Count > 0
                ? consensusByIndex.Values.Average()
                : 0f;
            var rankedIndices = consensusByIndex
                .OrderByDescending(pair => pair.Value)
                .Select(pair => pair.Key)
                .ToList();
            var consensusRankRelative = new float[rows.Count];
            if (rankedIndices.Count > 0)
            {
                for (int rank = 0; rank < rankedIndices.Count; rank++)
                {
                    consensusRankRelative[rankedIndices[rank]] = (rank + 1f) / rankedIndices.Count;
                }
            }

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                bool hasPanel = perRowQuotes.TryGetValue(i, out var quotes) && quotes.Count > 0;
                float consensus = consensusByIndex.TryGetValue(i, out var prob) ? prob : 0f;
                float bestOdds = hasPanel ? (float)quotes!.Values.Max() : 0f;
                float minOdds = hasPanel ? (float)quotes!.Values.Min() : 0f;
                int bookmakerCount = hasPanel ? quotes!.Count : 0;
                var inverseProbs = hasPanel
                    ? quotes!.Values.Select(odds => (double)(1m / odds)).ToList()
                    : new List<double>();
                double meanInv = inverseProbs.Count > 0 ? inverseProbs.Average() : 0d;
                double variance = inverseProbs.Count > 0
                    ? inverseProbs.Sum(value => (value - meanInv) * (value - meanInv)) / inverseProbs.Count
                    : 0d;
                float dispersion = (float)Math.Sqrt(variance);

                float moveLog = 0f;
                float moveHours = 0f;
                float moveVelocity = 0f;
                bool hasMove = false;
                if (hasPanel &&
                    perRowFirstAverage.TryGetValue(i, out var first) &&
                    perRowLastAverage.TryGetValue(i, out var last) &&
                    first.Captured < last.Captured &&
                    first.Average > 0m && last.Average > 0m)
                {
                    hasMove = true;
                    moveLog = (float)Math.Log((double)(first.Average / last.Average));
                    moveHours = (float)Math.Max(0.0, (last.Captured - first.Captured).TotalHours);
                    moveVelocity = moveLog / Math.Max(0.25f, moveHours);
                }

                row["BookmakerOddsHasPanel"] = hasPanel ? 1f : 0f;
                row["BookmakerOddsBookmakerCount"] = bookmakerCount;
                row["BookmakerOddsConsensusProb"] = consensus;
                row["BookmakerOddsConsensusLogit"] = consensus > 0f && consensus < 1f
                    ? MathF.Log(consensus / (1f - consensus))
                    : 0f;
                row["BookmakerOddsConsensusProbRankRelative"] = consensus > 0f
                    ? consensusRankRelative[i]
                    : 0f;
                row["BookmakerOddsConsensusProbMinusFieldMean"] = consensus > 0f
                    ? consensus - fieldMeanConsensus
                    : 0f;
                row["BookmakerOddsBestPriceLog"] = bestOdds > 1f ? MathF.Log(bestOdds) : 0f;
                row["BookmakerOddsBestPriceEdge"] = consensus > 0f && bestOdds > 1f
                    ? MathF.Log(bestOdds * consensus)
                    : 0f;
                row["BookmakerOddsDispersion"] = dispersion;
                row["BookmakerOddsDispersionLog"] = minOdds > 1f && bestOdds > 1f
                    ? MathF.Log(bestOdds / minOdds)
                    : 0f;
                row["BookmakerOddsMoveLog"] = moveLog;
                row["BookmakerOddsMoveHours"] = moveHours;
                row["BookmakerOddsMoveVelocity"] = moveVelocity;
                row["BookmakerOddsMissing"] = hasPanel ? 0f : 1f;
                row["BookmakerOddsMoveMissing"] = hasMove ? 0f : 1f;
            }
        }

        public static void ApplyIndependentRatingFeatures(
            List<Dictionary<string, object?>> rows,
            ExternalMarketFeatureLookup lookup,
            DateTime? cutoffUtc = null)
        {
            if (rows.Count == 0)
            {
                return;
            }

            var stars = new float?[rows.Count];
            var ratingValues = new float?[rows.Count];
            var rating123 = new int?[rows.Count];
            for (int i = 0; i < rows.Count; i++)
            {
                var rating = lookup.GetRating(rows[i], cutoffUtc);
                if (rating is null)
                {
                    continue;
                }
                if (rating.TimeformStars.HasValue)
                {
                    stars[i] = rating.TimeformStars.Value;
                }
                if (rating.TimeformRating123.HasValue)
                {
                    rating123[i] = rating.TimeformRating123.Value;
                }
                if (rating.RatingValue.HasValue)
                {
                    ratingValues[i] = rating.RatingValue.Value;
                }
                else if (rating.TimeformStars.HasValue)
                {
                    ratingValues[i] = rating.TimeformStars.Value;
                }
            }

            var starValues = stars.Where(value => value.HasValue).Select(value => value!.Value).ToList();
            float starFieldMean = starValues.Count > 0 ? starValues.Average() : 0f;
            var ratingList = ratingValues.Where(value => value.HasValue).Select(value => value!.Value).ToList();
            float ratingFieldMean = ratingList.Count > 0 ? ratingList.Average() : 0f;
            var starRanks = ComputeRankRelative(stars);
            var ratingRanks = ComputeRankRelative(ratingValues);

            for (int i = 0; i < rows.Count; i++)
            {
                bool has = stars[i].HasValue || ratingValues[i].HasValue || rating123[i].HasValue;
                var row = rows[i];
                row["IndependentRatingHasSnapshot"] = has ? 1f : 0f;
                row["IndependentRatingTimeformStars"] = stars[i] ?? 0f;
                row["IndependentRatingTimeformStarsFieldMean"] = starFieldMean;
                row["IndependentRatingTimeformStarsMinusFieldMean"] = stars[i].HasValue
                    ? stars[i]!.Value - starFieldMean
                    : 0f;
                row["IndependentRatingTimeformStarsRankRelative"] = starRanks[i];
                row["IndependentRatingTimeform123"] = rating123[i] ?? 0;
                row["IndependentRatingTop3Flag"] = rating123[i] is >= 1 and <= 3 ? 1f : 0f;
                row["IndependentRatingValue"] = ratingValues[i] ?? 0f;
                row["IndependentRatingValueFieldMean"] = ratingFieldMean;
                row["IndependentRatingValueMinusFieldMean"] = ratingValues[i].HasValue
                    ? ratingValues[i]!.Value - ratingFieldMean
                    : 0f;
                row["IndependentRatingValueRankRelative"] = ratingRanks[i];
            }
        }

        private static float[] ComputeRankRelative(float?[] values)
        {
            var result = new float[values.Length];
            var ordered = values
                .Select((value, index) => (value, index))
                .Where(item => item.value.HasValue)
                .OrderByDescending(item => item.value)
                .ToList();
            for (int rank = 0; rank < ordered.Count; rank++)
            {
                result[ordered[rank].index] = (rank + 1f) / ordered.Count;
            }
            return result;
        }

        private static decimal SumDepth(params decimal?[] sizes)
            => sizes.Where(value => value.HasValue && value.Value > 0m).Sum(value => value!.Value);

        private static float Spread(decimal? lay, decimal? back)
            => lay.HasValue && back.HasValue && lay.Value > back.Value && back.Value > 0m
                ? (float)(lay.Value / back.Value - 1m)
                : 0f;

        private static float SpreadLog(decimal? lay, decimal? back)
            => lay.HasValue && back.HasValue && lay.Value > back.Value && back.Value > 0m
                ? (float)Math.Log((double)(lay.Value / back.Value))
                : 0f;

        private static float VolumeWeightedLogPrice(
            (decimal? Price, decimal? Size) level1,
            (decimal? Price, decimal? Size) level2,
            (decimal? Price, decimal? Size) level3)
        {
            decimal weightSum = 0m;
            double weightedLog = 0d;
            foreach (var (price, size) in new[] { level1, level2, level3 })
            {
                if (price is > 1m && size is > 0m)
                {
                    weightSum += size!.Value;
                    weightedLog += (double)size.Value * Math.Log((double)price!.Value);
                }
            }
            return weightSum > 0m
                ? (float)(weightedLog / (double)weightSum)
                : 0f;
        }
    }
}
