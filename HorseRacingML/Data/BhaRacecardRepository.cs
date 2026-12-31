using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using Dapper;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    /// <summary>
    /// SQL persistence for BHA racecard snapshots, course-condition snapshots,
    /// non-runner events and the canonical horse source-identity map.
    /// </summary>
    public sealed class BhaRacecardRepository
    {
        private static readonly TimeSpan PersonCacheDuration = TimeSpan.FromMinutes(15);
        private const int PersonActivityLookbackDays = 1095;

        private readonly string _connectionString;
        private readonly object _personCacheLock = new();
        private bool _personCacheLoaded;
        private DateTime _personCacheUtc = DateTime.MinValue;
        private List<PersonCandidate> _trainerCandidates = new();
        private List<PersonCandidate> _jockeyCandidates = new();
        private HashSet<short> _activeTrainerIds = new();
        private HashSet<short> _activeJockeyIds = new();

        public BhaRacecardRepository(string connectionString)
        {
            _connectionString = connectionString
                ?? throw new ArgumentNullException(nameof(connectionString));
        }

        public (long ConditionSnapshotId, bool Inserted, int HistoryInserted) SaveConditionSnapshot(
            CourseConditionSnapshot snapshot)
        {
            if (snapshot is null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            if (snapshot.FixtureYear <= 0 || snapshot.FixtureId <= 0 ||
                string.IsNullOrWhiteSpace(snapshot.ContentHash))
            {
                throw new ArgumentException("Condition snapshot is missing fixture keys or content hash.", nameof(snapshot));
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            try
            {
                if (!snapshot.CourseId.HasValue)
                {
                    snapshot.CourseId = ResolveCourseId(connection, transaction, snapshot.CourseName);
                }

                long? existingId = connection.QueryFirstOrDefault<long?>(
                    @"SELECT ConditionSnapshotId
                      FROM dbo.CourseConditionSnapshot
                      WHERE FixtureYear = @FixtureYear
                        AND FixtureId = @FixtureId
                        AND ContentHash = @ContentHash;",
                    new
                    {
                        snapshot.FixtureYear,
                        snapshot.FixtureId,
                        snapshot.ContentHash
                    },
                    transaction);

                if (existingId.HasValue)
                {
                    connection.Execute(
                        @"UPDATE dbo.CourseConditionSnapshot
                          SET LastObservedUtc = SYSUTCDATETIME()
                          WHERE ConditionSnapshotId = @ConditionSnapshotId;",
                        new { ConditionSnapshotId = existingId.Value },
                        transaction);
                    transaction.Commit();
                    return (existingId.Value, false, 0);
                }

                long conditionSnapshotId = connection.QuerySingle<long>(
                    @"INSERT INTO dbo.CourseConditionSnapshot
                        (FixtureYear, FixtureId, CourseId, CourseName, FixtureDate, FixtureType,
                         CapturedUtc, LastObservedUtc, OfficialGoing, GroundText, GoingStick,
                         GoingStickUpdatedAt, GoingStickComment, Rails, Stalls, WateringStatus,
                         Watering, Weather, InspectionStatus, InspectionText, OtherText,
                         Abandoned, AbandonmentText, LowSunProvision, SourceUpdatedAt, Source, ContentHash)
                      OUTPUT INSERTED.ConditionSnapshotId
                      VALUES
                        (@FixtureYear, @FixtureId, @CourseId, @CourseName, @FixtureDate, @FixtureType,
                         @CapturedUtc, @LastObservedUtc, @OfficialGoing, @GroundText, @GoingStick,
                         @GoingStickUpdatedAt, @GoingStickComment, @Rails, @Stalls, @WateringStatus,
                         @Watering, @Weather, @InspectionStatus, @InspectionText, @OtherText,
                         @Abandoned, @AbandonmentText, @LowSunProvision, @SourceUpdatedAt, @Source, @ContentHash);",
                    new
                    {
                        snapshot.FixtureYear,
                        snapshot.FixtureId,
                        snapshot.CourseId,
                        snapshot.CourseName,
                        snapshot.FixtureDate,
                        snapshot.FixtureType,
                        snapshot.CapturedUtc,
                        snapshot.LastObservedUtc,
                        snapshot.OfficialGoing,
                        snapshot.GroundText,
                        snapshot.GoingStick,
                        snapshot.GoingStickUpdatedAt,
                        snapshot.GoingStickComment,
                        snapshot.Rails,
                        snapshot.Stalls,
                        snapshot.WateringStatus,
                        snapshot.Watering,
                        snapshot.Weather,
                        snapshot.InspectionStatus,
                        snapshot.InspectionText,
                        snapshot.OtherText,
                        snapshot.Abandoned,
                        snapshot.AbandonmentText,
                        snapshot.LowSunProvision,
                        snapshot.SourceUpdatedAt,
                        snapshot.Source,
                        snapshot.ContentHash
                    },
                    transaction);

                foreach (var track in snapshot.Tracks)
                {
                    track.ConditionSnapshotId = conditionSnapshotId;
                    connection.Execute(
                        @"INSERT INTO dbo.CourseConditionTrackSnapshot
                            (ConditionSnapshotId, SourceTrackId, RaceType, SubTrack, SubCourse,
                             GroundText, ConditionInPlacesText, GoingStick, GoingStickUpdatedAt,
                             GoingStickComment, GroundComment, SourceUpdatedAt)
                          VALUES
                            (@ConditionSnapshotId, @SourceTrackId, @RaceType, @SubTrack, @SubCourse,
                             @GroundText, @ConditionInPlacesText, @GoingStick, @GoingStickUpdatedAt,
                             @GoingStickComment, @GroundComment, @SourceUpdatedAt);",
                        track,
                        transaction);
                }

                int historyInserted = 0;
                foreach (var history in snapshot.History)
                {
                    history.CourseId = snapshot.CourseId;
                    history.CourseName ??= snapshot.CourseName;
                    history.FixtureDate ??= snapshot.FixtureDate;
                    historyInserted += connection.Execute(
                        @"IF NOT EXISTS
                          (
                              SELECT 1 FROM dbo.CourseConditionHistory
                              WHERE FixtureYear = @FixtureYear
                                AND FixtureId = @FixtureId
                                AND ContentHash = @ContentHash
                          )
                          INSERT INTO dbo.CourseConditionHistory
                            (FixtureYear, FixtureId, CourseId, CourseName, FixtureDate,
                             SourceTimestamp, TrackType, GroundText, ConditionInPlacesText,
                             GoingStick, GoingStickUpdatedAt, GoingStickComment, GroundComment,
                             Rails, Stalls, WateringStatus, Watering, Weather, Abandoned,
                             AbandonmentText, TracksJson, ContentHash, FetchedUtc)
                          VALUES
                            (@FixtureYear, @FixtureId, @CourseId, @CourseName, @FixtureDate,
                             @SourceTimestamp, @TrackType, @GroundText, @ConditionInPlacesText,
                             @GoingStick, @GoingStickUpdatedAt, @GoingStickComment, @GroundComment,
                             @Rails, @Stalls, @WateringStatus, @Watering, @Weather, @Abandoned,
                             @AbandonmentText, @TracksJson, @ContentHash, @FetchedUtc);",
                        history,
                        transaction);
                }

                transaction.Commit();
                return (conditionSnapshotId, true, historyInserted);
            }
            catch
            {
                try { transaction.Rollback(); } catch { /* preserve original exception */ }
                throw;
            }
        }

        public (long RacecardSnapshotId, bool Inserted, int RunnersInserted, int NonRunnerEventsTouched) SaveRacecardSnapshot(
            RacecardSnapshot snapshot)
        {
            if (snapshot is null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            if (snapshot.FixtureYear <= 0 || snapshot.FixtureId <= 0 ||
                snapshot.SourceRaceId <= 0 || string.IsNullOrWhiteSpace(snapshot.ContentHash))
            {
                throw new ArgumentException("Racecard snapshot is missing source keys or content hash.", nameof(snapshot));
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            try
            {
                if (!snapshot.CourseId.HasValue)
                {
                    snapshot.CourseId = ResolveCourseId(connection, transaction, snapshot.CourseName);
                }

                if (!snapshot.RaceId.HasValue)
                {
                    snapshot.RaceId = TryResolveRaceId(connection, transaction, snapshot);
                }

                long? existingId = connection.QueryFirstOrDefault<long?>(
                    @"SELECT RacecardSnapshotId
                      FROM dbo.RacecardSnapshot
                      WHERE FixtureYear = @FixtureYear
                        AND FixtureId = @FixtureId
                        AND SourceRaceId = @SourceRaceId
                        AND DivisionSequence = @DivisionSequence
                        AND ContentHash = @ContentHash;",
                    new
                    {
                        snapshot.FixtureYear,
                        snapshot.FixtureId,
                        snapshot.SourceRaceId,
                        snapshot.DivisionSequence,
                        snapshot.ContentHash
                    },
                    transaction);

                if (existingId.HasValue)
                {
                    connection.Execute(
                        @"UPDATE dbo.RacecardSnapshot
                          SET LastObservedUtc = SYSUTCDATETIME()
                          WHERE RacecardSnapshotId = @RacecardSnapshotId;",
                        new { RacecardSnapshotId = existingId.Value },
                        transaction);
                    int touched = SaveNonRunnerEventsInternal(
                        connection,
                        transaction,
                        snapshot.NonRunnerEvents);
                    transaction.Commit();
                    return (existingId.Value, false, 0, touched);
                }

                long racecardSnapshotId = connection.QuerySingle<long>(
                    @"INSERT INTO dbo.RacecardSnapshot
                        (FixtureYear, FixtureId, SourceRaceId, DivisionSequence, RaceId, CourseId,
                         CourseName, FixtureDate, RaceTime, RaceName, RaceType, Surface, RaceClass,
                         AgeLimit, DistanceYards, DistanceText, DistanceChangeYards, DistanceChangeText,
                         GoingText, TrackConditionText, TrackGoingStick, TrackGoingStickUpdatedAt,
                         PrizeAmount, PrizeCurrency, CapturedUtc, LastObservedUtc, Source, ContentHash)
                      OUTPUT INSERTED.RacecardSnapshotId
                      VALUES
                        (@FixtureYear, @FixtureId, @SourceRaceId, @DivisionSequence, @RaceId, @CourseId,
                         @CourseName, @FixtureDate, @RaceTime, @RaceName, @RaceType, @Surface, @RaceClass,
                         @AgeLimit, @DistanceYards, @DistanceText, @DistanceChangeYards, @DistanceChangeText,
                         @GoingText, @TrackConditionText, @TrackGoingStick, @TrackGoingStickUpdatedAt,
                         @PrizeAmount, @PrizeCurrency, @CapturedUtc, @LastObservedUtc, @Source, @ContentHash);",
                    new
                    {
                        snapshot.FixtureYear,
                        snapshot.FixtureId,
                        snapshot.SourceRaceId,
                        snapshot.DivisionSequence,
                        snapshot.RaceId,
                        snapshot.CourseId,
                        snapshot.CourseName,
                        snapshot.FixtureDate,
                        snapshot.RaceTime,
                        snapshot.RaceName,
                        snapshot.RaceType,
                        snapshot.Surface,
                        snapshot.RaceClass,
                        snapshot.AgeLimit,
                        snapshot.DistanceYards,
                        snapshot.DistanceText,
                        snapshot.DistanceChangeYards,
                        snapshot.DistanceChangeText,
                        snapshot.GoingText,
                        snapshot.TrackConditionText,
                        snapshot.TrackGoingStick,
                        snapshot.TrackGoingStickUpdatedAt,
                        snapshot.PrizeAmount,
                        snapshot.PrizeCurrency,
                        snapshot.CapturedUtc,
                        snapshot.LastObservedUtc,
                        snapshot.Source,
                        snapshot.ContentHash
                    },
                    transaction);

                snapshot.RacecardSnapshotId = racecardSnapshotId;
                int runnersInserted = 0;
                foreach (var runner in snapshot.Runners)
                {
                    runner.RacecardSnapshotId = racecardSnapshotId;
                    runner.HorseId = ResolveHorseId(connection, transaction, runner, snapshot.Source);
                    runner.TrainerId = ResolveTrainerId(connection, transaction, runner.TrainerName);
                    runner.JockeyId = ResolveJockeyId(connection, transaction, runner.JockeyName);

                    connection.Execute(
                        @"INSERT INTO dbo.RacecardRunnerSnapshot
                            (RacecardSnapshotId, SourceAnimalId, HorseId, SourceHorseName, HorseName,
                             ClothNumber, Draw, Age, Sex, SourceTrainerId, TrainerId, TrainerName,
                             SourceJockeyId, JockeyId, JockeyName, WeightLbs, WeightText, JockeyClaimLbs,
                             PenaltyLbs, OfficialRating, HeadgearCode, HeadgearDescription,
                             HeadgearAbbreviation, WindSurgeryFirstRun, IsReserve, ReserveNumber,
                             RunnerStatus, EntryStatus, IsNonRunner, NonRunnerReason,
                             NonRunnerDeclaredAt, IsCourseWinner, IsDistanceWinner)
                          VALUES
                            (@RacecardSnapshotId, @SourceAnimalId, @HorseId, @SourceHorseName, @HorseName,
                             @ClothNumber, @Draw, @Age, @Sex, @SourceTrainerId, @TrainerId, @TrainerName,
                             @SourceJockeyId, @JockeyId, @JockeyName, @WeightLbs, @WeightText, @JockeyClaimLbs,
                             @PenaltyLbs, @OfficialRating, @HeadgearCode, @HeadgearDescription,
                             @HeadgearAbbreviation, @WindSurgeryFirstRun, @IsReserve, @ReserveNumber,
                             @RunnerStatus, @EntryStatus, @IsNonRunner, @NonRunnerReason,
                             @NonRunnerDeclaredAt, @IsCourseWinner, @IsDistanceWinner);",
                        runner,
                        transaction);
                    runnersInserted++;
                }

                int nonRunnerEventsTouched = SaveNonRunnerEventsInternal(
                    connection,
                    transaction,
                    snapshot.NonRunnerEvents);
                transaction.Commit();
                return (racecardSnapshotId, true, runnersInserted, nonRunnerEventsTouched);
            }
            catch
            {
                try { transaction.Rollback(); } catch { /* preserve original exception */ }
                InvalidatePersonCache();
                throw;
            }
        }

        public int SaveNonRunnerEvents(IEnumerable<NonRunnerEvent> events)
        {
            var list = (events ?? Enumerable.Empty<NonRunnerEvent>())
                .Where(item => item is not null &&
                               !string.IsNullOrWhiteSpace(item.RaceKey) &&
                               !string.IsNullOrWhiteSpace(item.RunnerKey))
                .ToList();
            if (list.Count == 0)
            {
                return 0;
            }

            using var connection = OpenConnection();
            using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
            try
            {
                int touched = SaveNonRunnerEventsInternal(connection, transaction, list);
                transaction.Commit();
                return touched;
            }
            catch
            {
                try { transaction.Rollback(); } catch { /* preserve original exception */ }
                throw;
            }
        }

        /// <summary>
        /// Latest captured racecard metadata per BHA race, used to enrich the
        /// live day report with the official class/type/going/distance. The
        /// feed is keyed by fixture and source race, so a race can have several
        /// versions when declarations change.
        /// </summary>
        public List<RacecardSnapshot> GetLatestRacecards(DateTime fromDate, DateTime toDate)
        {
            using var connection = OpenConnection();
            const string sql = @"
WITH ranked AS
(
    SELECT rs.RacecardSnapshotId, rs.FixtureYear, rs.FixtureId, rs.SourceRaceId,
           rs.DivisionSequence, rs.RaceId, rs.CourseId, rs.CourseName,
           rs.FixtureDate, rs.RaceTime, rs.RaceName, rs.RaceType, rs.Surface,
           rs.RaceClass, rs.AgeLimit, rs.DistanceYards, rs.DistanceText,
           rs.GoingText, rs.CapturedUtc, rs.LastObservedUtc, rs.Source, rs.ContentHash,
           ROW_NUMBER() OVER
           (
               PARTITION BY rs.FixtureYear, rs.FixtureId, rs.SourceRaceId, rs.DivisionSequence
               ORDER BY rs.CapturedUtc DESC, rs.RacecardSnapshotId DESC
           ) AS RowNumber
    FROM dbo.RacecardSnapshot rs
    WHERE rs.FixtureDate >= @From AND rs.FixtureDate <= @To
)
SELECT RacecardSnapshotId, FixtureYear, FixtureId, SourceRaceId, DivisionSequence,
       RaceId, CourseId, CourseName, FixtureDate, RaceTime, RaceName, RaceType,
       Surface, RaceClass, AgeLimit, DistanceYards, DistanceText, GoingText,
       CapturedUtc, LastObservedUtc, Source, ContentHash
FROM ranked
WHERE RowNumber = 1;";
            return connection.Query<RacecardSnapshot>(
                sql,
                new { From = fromDate.Date, To = toDate.Date }).ToList();
        }

        public HashSet<string> GetCompletedFixtureKeys(DateTime fromDate, DateTime toDate)
        {
            using var connection = OpenConnection();
            var rows = connection.Query<(short FixtureYear, int FixtureId)>(
                @"SELECT FixtureYear, FixtureId
                  FROM dbo.BhaFixtureCaptureCheckpoint
                  WHERE FixtureDate >= @FromDate AND FixtureDate <= @ToDate;",
                new { FromDate = fromDate.Date, ToDate = toDate.Date });
            return rows
                .Select(row => $"{row.FixtureYear}:{row.FixtureId}")
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        public void MarkFixtureComplete(int fixtureYear, int fixtureId, DateTime fixtureDate, int raceCount)
        {
            using var connection = OpenConnection();
            connection.Execute(
                @"MERGE dbo.BhaFixtureCaptureCheckpoint AS target
                  USING (SELECT @FixtureYear AS FixtureYear, @FixtureId AS FixtureId) AS source
                  ON target.FixtureYear = source.FixtureYear AND target.FixtureId = source.FixtureId
                  WHEN MATCHED THEN UPDATE SET
                      FixtureDate = @FixtureDate,
                      RaceCount = @RaceCount,
                      LastCompletedUtc = SYSUTCDATETIME()
                  WHEN NOT MATCHED THEN INSERT
                      (FixtureYear, FixtureId, FixtureDate, RaceCount, LastCompletedUtc)
                  VALUES
                      (@FixtureYear, @FixtureId, @FixtureDate, @RaceCount, SYSUTCDATETIME());",
                new
                {
                    FixtureYear = fixtureYear,
                    FixtureId = fixtureId,
                    FixtureDate = fixtureDate.Date,
                    RaceCount = raceCount
                });
        }

        public BhaRacecardStatusCounts GetCounts()
        {
            using var connection = OpenConnection();
            return connection.QuerySingle<BhaRacecardStatusCounts>(
                @"SELECT
                    (SELECT COUNT(*) FROM dbo.CourseConditionSnapshot) AS ConditionSnapshots,
                    (SELECT COUNT(*) FROM dbo.CourseConditionHistory) AS ConditionHistoryRows,
                    (SELECT COUNT(*) FROM dbo.RacecardSnapshot) AS RacecardSnapshots,
                    (SELECT COUNT(*) FROM dbo.RacecardRunnerSnapshot) AS RunnerSnapshots,
                    (SELECT COUNT(*) FROM dbo.NonRunnerEvent) AS NonRunnerEvents,
                    (SELECT COUNT(*) FROM dbo.HorseSourceIdentity) AS HorseSourceIdentities,
                    (SELECT COUNT(*) FROM dbo.HorseSourceIdentity WHERE HorseId IS NOT NULL) AS LinkedHorseSourceIdentities;");
        }

        private static int SaveNonRunnerEventsInternal(
            IDbConnection connection,
            IDbTransaction transaction,
            IEnumerable<NonRunnerEvent>? events)
        {
            if (events is null)
            {
                return 0;
            }

            const string sql = @"
MERGE dbo.NonRunnerEvent AS target
USING (SELECT @Source AS Source, @RaceKey AS RaceKey, @RunnerKey AS RunnerKey) AS source
ON target.Source = source.Source
   AND target.RaceKey = source.RaceKey
   AND target.RunnerKey = source.RunnerKey
WHEN MATCHED THEN UPDATE SET
    LastObservedUtc = SYSUTCDATETIME(),
    FixtureYear = @FixtureYear,
    FixtureId = @FixtureId,
    SourceRaceId = COALESCE(@SourceRaceId, target.SourceRaceId),
    DivisionSequence = COALESCE(@DivisionSequence, target.DivisionSequence),
    FixtureDate = COALESCE(@FixtureDate, target.FixtureDate),
    CourseName = COALESCE(@CourseName, target.CourseName),
    ScheduledOff = COALESCE(@ScheduledOff, target.ScheduledOff),
    RaceTitle = COALESCE(@RaceTitle, target.RaceTitle),
    SourceAnimalId = COALESCE(@SourceAnimalId, target.SourceAnimalId),
    HorseName = @HorseName,
    NormalizedHorseName = @NormalizedHorseName,
    ClothNumber = COALESCE(@ClothNumber, target.ClothNumber),
    Draw = COALESCE(@Draw, target.Draw),
    Reason = COALESCE(@Reason, target.Reason),
    DeclaredAt = COALESCE(@DeclaredAt, target.DeclaredAt)
WHEN NOT MATCHED THEN INSERT
    (Source, RaceKey, RunnerKey, FixtureYear, FixtureId, SourceRaceId, DivisionSequence,
     FixtureDate, CourseName, ScheduledOff, RaceTitle, SourceAnimalId, HorseName,
     NormalizedHorseName, ClothNumber, Draw, Reason, DeclaredAt, FirstObservedUtc, LastObservedUtc)
VALUES
    (@Source, @RaceKey, @RunnerKey, @FixtureYear, @FixtureId, @SourceRaceId, @DivisionSequence,
     @FixtureDate, @CourseName, @ScheduledOff, @RaceTitle, @SourceAnimalId, @HorseName,
     @NormalizedHorseName, @ClothNumber, @Draw, @Reason, @DeclaredAt, @FirstObservedUtc, @LastObservedUtc);";

            int touched = 0;
            foreach (var item in events)
            {
                if (item is null ||
                    string.IsNullOrWhiteSpace(item.RaceKey) ||
                    string.IsNullOrWhiteSpace(item.RunnerKey))
                {
                    continue;
                }

                touched += connection.Execute(sql, new
                {
                    item.Source,
                    RaceKey = Truncate(item.RaceKey, 160),
                    RunnerKey = Truncate(item.RunnerKey, 320),
                    item.FixtureYear,
                    item.FixtureId,
                    item.SourceRaceId,
                    item.DivisionSequence,
                    item.FixtureDate,
                    CourseName = Truncate(item.CourseName, 256),
                    item.ScheduledOff,
                    RaceTitle = Truncate(item.RaceTitle, 512),
                    item.SourceAnimalId,
                    HorseName = Truncate(item.HorseName, 256),
                    NormalizedHorseName = Truncate(item.NormalizedHorseName, 256),
                    item.ClothNumber,
                    item.Draw,
                    Reason = Truncate(item.Reason, 256),
                    item.DeclaredAt,
                    item.FirstObservedUtc,
                    item.LastObservedUtc
                }, transaction);
            }

            return touched;
        }

        private static short? ResolveCourseId(
            IDbConnection connection,
            IDbTransaction transaction,
            string? courseName)
        {
            string? cleaned = Clean(courseName);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return null;
            }

            var courses = connection.Query<CourseRow>(
                "SELECT CourseId, Name FROM dbo.Course;",
                transaction: transaction).ToList();
            var exact = courses.FirstOrDefault(course =>
                string.Equals(course.Name?.Trim(), cleaned, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact.CourseId;
            }

            var alias = courses.FirstOrDefault(course =>
                RacingTvDataParser.CourseNamesMatch(course.Name, cleaned));
            if (alias is not null)
            {
                return alias.CourseId;
            }

            return connection.QuerySingle<short>(
                @"INSERT INTO dbo.Course(Name) VALUES(@Name);
                  SELECT CAST(SCOPE_IDENTITY() AS SMALLINT);",
                new { Name = Truncate(cleaned, 256) },
                transaction);
        }

        private static int? TryResolveRaceId(
            IDbConnection connection,
            IDbTransaction transaction,
            RacecardSnapshot snapshot)
        {
            if (!snapshot.RaceTime.HasValue)
            {
                return null;
            }

            var rows = connection.Query<RaceCandidateRow>(
                @"SELECT r.RaceId, r.CourseId, c.Name AS CourseName, r.ScheduledOff, r.Title
                  FROM dbo.Race r
                  JOIN dbo.Course c ON c.CourseId = r.CourseId
                  WHERE r.RaceDate = @RaceDate;",
                new { RaceDate = snapshot.FixtureDate.Date },
                transaction).ToList();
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

            DateTime local = snapshot.FixtureDate.Date + snapshot.RaceTime.Value;
            DateTimeOffset scheduled = BhaRacecardParser.ToUkOffset(local);
            var match = RacingTvDataParser.MatchRace(
                candidates,
                snapshot.CourseName,
                scheduled,
                snapshot.RaceName);
            return match?.RaceId;
        }

        private static int ResolveHorseId(
            IDbConnection connection,
            IDbTransaction transaction,
            RacecardRunnerSnapshot runner,
            string source)
        {
            string sourceName = Clean(runner.SourceHorseName) ?? Clean(runner.HorseName) ?? string.Empty;
            string normalized = RunnerMatcher.NormalizeHorseName(sourceName);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                normalized = Clean(runner.HorseName) ?? sourceName;
            }

            BhaRacecardParser.SplitCountrySuffix(sourceName, out string baseName, out string? countrySuffix);
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = Clean(runner.HorseName) ?? sourceName;
            }

            string sourceHorseId = runner.SourceAnimalId.HasValue && runner.SourceAnimalId.Value > 0
                ? runner.SourceAnimalId.Value.ToString(CultureInfo.InvariantCulture)
                : $"name:{normalized}";
            string sourceKey = Truncate(source ?? "BHA", 32) ?? "BHA";

            var existingIdentity = connection.QueryFirstOrDefault<HorseIdentityRow>(
                @"SELECT HorseId, CountrySuffix
                  FROM dbo.HorseSourceIdentity
                  WHERE Source = @Source AND SourceHorseId = @SourceHorseId;",
                new { Source = sourceKey, SourceHorseId = Truncate(sourceHorseId, 128) },
                transaction);
            if (existingIdentity?.HorseId is int existingHorseId)
            {
                connection.Execute(
                    @"UPDATE dbo.HorseSourceIdentity
                      SET SourceName = @SourceName,
                          NormalizedName = @NormalizedName,
                          CountrySuffix = COALESCE(@CountrySuffix, CountrySuffix),
                          Sex = COALESCE(@Sex, Sex),
                          LastSeenUtc = SYSUTCDATETIME()
                      WHERE Source = @Source AND SourceHorseId = @SourceHorseId;",
                    new
                    {
                        Source = sourceKey,
                        SourceHorseId = Truncate(sourceHorseId, 128),
                        SourceName = Truncate(sourceName, 256),
                        NormalizedName = Truncate(normalized, 256),
                        CountrySuffix = Truncate(countrySuffix, 16),
                        Sex = Truncate(runner.Sex, 32)
                    },
                    transaction);
                return existingHorseId;
            }

            int? horseId = null;
            var namedHorse = connection.QueryFirstOrDefault<int?>(
                @"SELECT TOP 1 HorseId
                  FROM dbo.Horse
                  WHERE Name = @Name
                  ORDER BY HorseId;",
                new { Name = Truncate(baseName, 256) },
                transaction);
            if (namedHorse.HasValue &&
                !HasCountrySuffixConflict(connection, transaction, namedHorse.Value, countrySuffix))
            {
                horseId = namedHorse.Value;
            }
            else if (namedHorse.HasValue && !string.Equals(sourceName, baseName, StringComparison.OrdinalIgnoreCase))
            {
                var fullNamedHorse = connection.QueryFirstOrDefault<int?>(
                    @"SELECT TOP 1 HorseId
                      FROM dbo.Horse
                      WHERE Name = @Name
                      ORDER BY HorseId;",
                    new { Name = Truncate(sourceName, 256) },
                    transaction);
                if (fullNamedHorse.HasValue &&
                    !HasCountrySuffixConflict(connection, transaction, fullNamedHorse.Value, countrySuffix))
                {
                    horseId = fullNamedHorse.Value;
                }
            }

            if (!horseId.HasValue)
            {
                string createName = namedHorse.HasValue &&
                                    !string.Equals(sourceName, baseName, StringComparison.OrdinalIgnoreCase)
                    ? sourceName
                    : baseName;
                if (string.IsNullOrWhiteSpace(createName))
                {
                    createName = sourceName;
                }

                horseId = connection.QuerySingle<int>(
                    @"IF EXISTS (SELECT 1 FROM dbo.Horse WHERE Name = @Name)
                          SELECT TOP 1 HorseId FROM dbo.Horse WHERE Name = @Name ORDER BY HorseId;
                      ELSE
                      BEGIN
                          INSERT INTO dbo.Horse(Name) VALUES(@Name);
                          SELECT CAST(SCOPE_IDENTITY() AS INT);
                      END;",
                    new { Name = Truncate(createName, 256) },
                    transaction);
            }

            if (existingIdentity is null)
            {
                connection.Execute(
                    @"INSERT INTO dbo.HorseSourceIdentity
                        (HorseId, Source, SourceHorseId, SourceName, NormalizedName,
                         CountrySuffix, Sex, FirstSeenUtc, LastSeenUtc)
                      VALUES
                        (@HorseId, @Source, @SourceHorseId, @SourceName, @NormalizedName,
                         @CountrySuffix, @Sex, SYSUTCDATETIME(), SYSUTCDATETIME());",
                    new
                    {
                        HorseId = horseId.Value,
                        Source = sourceKey,
                        SourceHorseId = Truncate(sourceHorseId, 128),
                        SourceName = Truncate(sourceName, 256),
                        NormalizedName = Truncate(normalized, 256),
                        CountrySuffix = Truncate(countrySuffix, 16),
                        Sex = Truncate(runner.Sex, 32)
                    },
                    transaction);
            }
            else
            {
                connection.Execute(
                    @"UPDATE dbo.HorseSourceIdentity
                      SET HorseId = COALESCE(HorseId, @HorseId),
                          SourceName = @SourceName,
                          NormalizedName = @NormalizedName,
                          CountrySuffix = COALESCE(CountrySuffix, @CountrySuffix),
                          Sex = COALESCE(Sex, @Sex),
                          LastSeenUtc = SYSUTCDATETIME()
                      WHERE Source = @Source AND SourceHorseId = @SourceHorseId;",
                    new
                    {
                        HorseId = horseId.Value,
                        Source = sourceKey,
                        SourceHorseId = Truncate(sourceHorseId, 128),
                        SourceName = Truncate(sourceName, 256),
                        NormalizedName = Truncate(normalized, 256),
                        CountrySuffix = Truncate(countrySuffix, 16),
                        Sex = Truncate(runner.Sex, 32)
                    },
                    transaction);
            }

            return horseId.Value;
        }

        private static bool HasCountrySuffixConflict(
            IDbConnection connection,
            IDbTransaction transaction,
            int horseId,
            string? countrySuffix)
        {
            if (string.IsNullOrWhiteSpace(countrySuffix))
            {
                return false;
            }

            return connection.ExecuteScalar<int>(
                @"SELECT COUNT(*)
                  FROM dbo.HorseSourceIdentity
                  WHERE HorseId = @HorseId
                    AND CountrySuffix IS NOT NULL
                    AND CountrySuffix <> ''
                    AND CountrySuffix <> @CountrySuffix;",
                new { HorseId = horseId, CountrySuffix = countrySuffix },
                transaction) > 0;
        }

        private sealed class PersonRow
        {
            public short Id { get; set; }
            public string? Name { get; set; }
        }

        private sealed class ActivePersonRow
        {
            public int? TrainerId { get; set; }
            public int? JockeyId { get; set; }
        }

        private sealed class RacecardPersonLink
        {
            public short PersonId { get; set; }
            public string? Name { get; set; }
        }

        private short? ResolveTrainerId(
            IDbConnection connection,
            IDbTransaction transaction,
            string? name)
        {
            return ResolvePersonId(connection, transaction, "Trainer", "TrainerId", name, trainer: true);
        }

        private short? ResolveJockeyId(
            IDbConnection connection,
            IDbTransaction transaction,
            string? name)
        {
            return ResolvePersonId(connection, transaction, "Jockey", "JockeyId", name, trainer: false);
        }

        private short? ResolvePersonId(
            IDbConnection connection,
            IDbTransaction transaction,
            string table,
            string idColumn,
            string? name,
            bool trainer)
        {
            string? cleaned = Clean(name);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return null;
            }

            string storedName = Truncate(cleaned, 256) ?? cleaned;
            var parsed = PersonNameMatcher.Parse(cleaned);
            lock (_personCacheLock)
            {
                EnsurePersonCacheLocked(connection, transaction);
                var candidates = trainer ? _trainerCandidates : _jockeyCandidates;
                var activeIds = trainer ? _activeTrainerIds : _activeJockeyIds;
                short? resolved = PersonNameMatcher.Resolve(parsed, candidates, activeIds);
                if (resolved.HasValue)
                {
                    return resolved.Value;
                }

                short id = connection.QuerySingle<short>(
                    $@"INSERT INTO dbo.{table}(Name) VALUES(@Name);
                       SELECT CAST(SCOPE_IDENTITY() AS SMALLINT);",
                    new { Name = storedName },
                    transaction);
                candidates.Add(new PersonCandidate(id, storedName, parsed));
                return id;
            }
        }

        private void InvalidatePersonCache()
        {
            lock (_personCacheLock)
            {
                _personCacheLoaded = false;
                _personCacheUtc = DateTime.MinValue;
            }
        }

        private void EnsurePersonCacheLocked(
            IDbConnection connection,
            IDbTransaction transaction)
        {
            if (_personCacheLoaded &&
                DateTime.UtcNow - _personCacheUtc < PersonCacheDuration)
            {
                return;
            }

            _trainerCandidates = LoadPersonCandidates(connection, transaction, "Trainer", "TrainerId");
            _jockeyCandidates = LoadPersonCandidates(connection, transaction, "Jockey", "JockeyId");
            var active = LoadActivePersonIds(
                connection,
                transaction,
                DateTime.UtcNow.Date.AddDays(-PersonActivityLookbackDays));
            _activeTrainerIds = active.TrainerIds;
            _activeJockeyIds = active.JockeyIds;
            _personCacheUtc = DateTime.UtcNow;
            _personCacheLoaded = true;
        }

        private static List<PersonCandidate> LoadPersonCandidates(
            IDbConnection connection,
            IDbTransaction? transaction,
            string table,
            string idColumn)
        {
            var rows = connection.Query<PersonRow>(
                $"SELECT {idColumn} AS Id, Name FROM dbo.{table} WHERE Name IS NOT NULL;",
                transaction: transaction).ToList();
            var candidates = new List<PersonCandidate>(rows.Count);
            foreach (var row in rows)
            {
                string name = row.Name ?? string.Empty;
                if (name.Length == 0)
                {
                    continue;
                }

                candidates.Add(new PersonCandidate(row.Id, name, PersonNameMatcher.Parse(name)));
            }

            return candidates;
        }

        private static (HashSet<short> TrainerIds, HashSet<short> JockeyIds) LoadActivePersonIds(
            IDbConnection connection,
            IDbTransaction? transaction,
            DateTime sinceDate)
        {
            var rows = connection.Query<ActivePersonRow>(
                @"SELECT DISTINCT rr.TrainerId, rr.JockeyId
                  FROM dbo.RunnerResult rr
                  JOIN dbo.Race r ON r.RaceId = rr.RaceId
                  WHERE r.RaceDate >= @Since;",
                new { Since = sinceDate },
                transaction).ToList();
            var trainerIds = new HashSet<short>();
            var jockeyIds = new HashSet<short>();
            foreach (var row in rows)
            {
                if (row.TrainerId.HasValue &&
                    row.TrainerId.Value > 0 &&
                    row.TrainerId.Value <= short.MaxValue)
                {
                    trainerIds.Add((short)row.TrainerId.Value);
                }
                if (row.JockeyId.HasValue &&
                    row.JockeyId.Value > 0 &&
                    row.JockeyId.Value <= short.MaxValue)
                {
                    jockeyIds.Add((short)row.JockeyId.Value);
                }
            }

            return (trainerIds, jockeyIds);
        }

        /// <summary>
        /// One-time repair for racecard snapshots captured before alias-aware
        /// trainer/jockey resolution existed. Re-points snapshot runner rows to
        /// the active historical person record when the name is a safe match.
        /// </summary>
        internal static (int TrainersUpdated, int JockeysUpdated) ReconcileRacecardPersonLinks(
            SqlConnection connection,
            SqlTransaction? transaction)
        {
            var active = LoadActivePersonIds(
                connection,
                transaction,
                DateTime.UtcNow.Date.AddDays(-PersonActivityLookbackDays));
            var trainerCandidates = LoadPersonCandidates(connection, transaction, "Trainer", "TrainerId");
            var jockeyCandidates = LoadPersonCandidates(connection, transaction, "Jockey", "JockeyId");

            int trainersUpdated = 0;
            foreach (var link in LoadRacecardPersonLinks(connection, transaction, "TrainerId", "TrainerName"))
            {
                if (string.IsNullOrWhiteSpace(link.Name))
                {
                    continue;
                }

                short? resolved = PersonNameMatcher.Resolve(
                    PersonNameMatcher.Parse(link.Name),
                    trainerCandidates,
                    active.TrainerIds);
                if (resolved.HasValue && resolved.Value != link.PersonId)
                {
                    trainersUpdated += connection.Execute(
                        @"UPDATE dbo.RacecardRunnerSnapshot
                          SET TrainerId = @NewId
                          WHERE TrainerId = @OldId AND TrainerName = @Name;",
                        new { NewId = resolved.Value, OldId = link.PersonId, link.Name },
                        transaction);
                }
            }

            int jockeysUpdated = 0;
            foreach (var link in LoadRacecardPersonLinks(connection, transaction, "JockeyId", "JockeyName"))
            {
                if (string.IsNullOrWhiteSpace(link.Name))
                {
                    continue;
                }

                short? resolved = PersonNameMatcher.Resolve(
                    PersonNameMatcher.Parse(link.Name),
                    jockeyCandidates,
                    active.JockeyIds);
                if (resolved.HasValue && resolved.Value != link.PersonId)
                {
                    jockeysUpdated += connection.Execute(
                        @"UPDATE dbo.RacecardRunnerSnapshot
                          SET JockeyId = @NewId
                          WHERE JockeyId = @OldId AND JockeyName = @Name;",
                        new { NewId = resolved.Value, OldId = link.PersonId, link.Name },
                        transaction);
                }
            }

            return (trainersUpdated, jockeysUpdated);
        }

        private static List<RacecardPersonLink> LoadRacecardPersonLinks(
            IDbConnection connection,
            IDbTransaction? transaction,
            string idColumn,
            string nameColumn)
        {
            return connection.Query<RacecardPersonLink>(
                $@"SELECT DISTINCT {idColumn} AS PersonId, {nameColumn} AS Name
                   FROM dbo.RacecardRunnerSnapshot
                   WHERE {idColumn} IS NOT NULL AND {nameColumn} IS NOT NULL;",
                transaction: transaction).ToList();
        }

        private SqlConnection OpenConnection()
        {
            var connection = new SqlConnection(_connectionString);
            connection.Open();
            return connection;
        }

        private static string? Clean(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string trimmed = value.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        private static string? Truncate(string? value, int maxLength)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }

            return value.Length <= maxLength ? value : value[..maxLength];
        }

        private sealed class CourseRow
        {
            public CourseRow() { }
            public short CourseId { get; set; }
            public string? Name { get; set; }
        }

        private sealed class RaceCandidateRow
        {
            public RaceCandidateRow() { }
            public int RaceId { get; set; }
            public short CourseId { get; set; }
            public string? CourseName { get; set; }
            public TimeSpan? ScheduledOff { get; set; }
            public string? Title { get; set; }
        }

        private sealed class HorseIdentityRow
        {
            public HorseIdentityRow() { }
            public int? HorseId { get; set; }
            public string? CountrySuffix { get; set; }
        }
    }
}
