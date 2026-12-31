using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Temporarily materialises dated pre-1988 clean races with a parsed winner
    /// as synthetic modern-schema Race/RunnerResult rows for an MLP A/B run.
    /// Rows are marked with Source='Pre1988MLPAB' and IDs are tracked in a
    /// command-owned map table so cleanup is exact even after a failed run.
    /// </summary>
    public sealed class Pre1988MlpExperimentImporter
    {
        public const string SourceMarker = "Pre1988MLPAB";
        private readonly string _connectionString;

        public Pre1988MlpExperimentImporter(string connectionString)
        {
            _connectionString = connectionString ?? throw new ArgumentNullException(nameof(connectionString));
        }

        public Pre1988MlpImportResult Import()
        {
            using var connection = new SqlConnection(_connectionString);
            connection.Open();
            EnsureMapTable(connection);
            CleanupCore(connection);

            var rows = connection.Query<OldRow>(@"
SELECT rc.CleanRaceId, rc.MeetingDate, rc.MeetingName, rc.RaceTitle, rc.DistanceText,
       rr.HistoricalHorseId, rr.HorseName, rr.AgeYears, rr.WeightText, rr.FinishPosition
FROM dbo.Pre1988CleanRace rc
JOIN dbo.Pre1988CleanRunner rr ON rr.CleanRaceId = rc.CleanRaceId
WHERE rc.MeetingDate IS NOT NULL
  AND rc.MeetingDate BETWEEN '1753-01-01' AND '1987-12-31'
ORDER BY rc.MeetingDate, rc.MeetingName, rc.CleanRaceId, rr.SequenceNo;",
                commandTimeout: 120).ToList();

            if (rows.Count == 0)
            {
                return new Pre1988MlpImportResult();
            }

            var groups = rows.GroupBy(row => row.CleanRaceId).ToList();
            var courseMap = connection.Query<CourseRow>(
                    "SELECT CourseId, Name FROM dbo.Course ORDER BY CourseId;")
                .GroupBy(course => course.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().CourseId, StringComparer.OrdinalIgnoreCase);
            var identityNames = connection.Query<IdentityNameRow>(
                    "SELECT HistoricalHorseId, HorseName FROM dbo.Pre1988HistoricalHorse;")
                .ToDictionary(row => row.HistoricalHorseId, row => row.HorseName);

            using var transaction = connection.BeginTransaction();
            var result = new Pre1988MlpImportResult();
            var horseIds = new Dictionary<long, int>();

            try
            {
                foreach (var group in groups)
                {
                    var first = group.First();
                    if (string.IsNullOrWhiteSpace(first.MeetingName))
                    {
                        continue;
                    }

                    if (!courseMap.TryGetValue(first.MeetingName.Trim(), out short courseId))
                    {
                        courseId = connection.ExecuteScalar<short>(@"
INSERT INTO dbo.Course (Name, Country)
OUTPUT INSERTED.CourseId
VALUES (@Name, @Country);",
                            new { Name = first.MeetingName.Trim(), Country = (string?)null },
                            transaction);
                        courseMap[first.MeetingName.Trim()] = courseId;
                        connection.Execute(
                            "INSERT INTO dbo.Pre1988MlpAbMap (Kind, EntityId) VALUES ('Course', @Id);",
                            new { Id = (long)courseId },
                            transaction);
                    }

                    string raceTitle = first.RaceTitle ?? "Historical race";
                    if (raceTitle.Length > 1024)
                    {
                        raceTitle = raceTitle[..1024];
                    }

                    int raceId = connection.ExecuteScalar<int>(@"
INSERT INTO dbo.Race
    (CourseId, RaceDate, Title, RaceType, Surface, DistanceYards, RunnerCount,
     Status, Source, SourceRaceId, IngestedUtc)
OUTPUT INSERTED.RaceId
VALUES
    (@CourseId, @RaceDate, @Title, @RaceType, @Surface, @DistanceYards, @RunnerCount,
     @Status, @Source, @SourceRaceId, SYSUTCDATETIME());",
                        new
                        {
                            CourseId = courseId,
                            RaceDate = first.MeetingDate.Date,
                            Title = raceTitle,
                            RaceType = InferRaceType(raceTitle),
                            Surface = "Turf",
                            DistanceYards = ParseDistanceYards(first.DistanceText),
                            RunnerCount = (byte)Math.Clamp(group.Count(), 1, 255),
                            Status = "Finished",
                            Source = SourceMarker,
                            SourceRaceId = first.CleanRaceId.ToString(CultureInfo.InvariantCulture)
                        },
                        transaction);
                    result.RaceIds.Add(raceId);
                    if (group.Any(row => row.FinishPosition == 1))
                    {
                        result.TrainingRaceIds.Add(raceId);
                    }

                    connection.Execute(
                        "INSERT INTO dbo.Pre1988MlpAbMap (Kind, EntityId) VALUES ('Race', @Id);",
                        new { Id = (long)raceId },
                        transaction);

                    foreach (var row in group)
                    {
                        if (!row.HistoricalHorseId.HasValue)
                        {
                            continue;
                        }

                        long historicalId = row.HistoricalHorseId.Value;
                        if (!horseIds.TryGetValue(historicalId, out int horseId))
                        {
                            string name = identityNames.TryGetValue(historicalId, out string? identityName) &&
                                          !string.IsNullOrWhiteSpace(identityName)
                                ? identityName
                                : row.HorseName ?? "Historical Horse";
                            // Horse names are unique in the modern schema and
                            // historical identities intentionally never share
                            // a modern Horse row by name.
                            string syntheticName = $"{name} [P1988:{historicalId}]";
                            if (syntheticName.Length > 256)
                            {
                                syntheticName = syntheticName[^256..];
                            }

                            horseId = connection.ExecuteScalar<int>(@"
INSERT INTO dbo.Horse (Name)
OUTPUT INSERTED.HorseId
VALUES (@Name);",
                                new { Name = syntheticName },
                                transaction);
                            horseIds[historicalId] = horseId;
                            connection.Execute(
                                "INSERT INTO dbo.Pre1988MlpAbMap (Kind, EntityId) VALUES ('Horse', @Id);",
                                new { Id = (long)horseId },
                                transaction);
                        }

                        int? weightLbs = ParseWeightLbs(row.WeightText);
                        connection.Execute(@"
INSERT INTO dbo.RunnerResult
    (RaceId, HorseId, Age, WeightLbs, WeightText, FinishPos, Source, SourceRunnerId, IngestedUtc)
VALUES
    (@RaceId, @HorseId, @Age, @WeightLbs, @WeightText, @FinishPos, @Source, @SourceRunnerId, SYSUTCDATETIME());",
                            new
                            {
                                RaceId = raceId,
                                HorseId = horseId,
                                Age = row.AgeYears.HasValue ? (byte?)Math.Clamp(row.AgeYears.Value, 1, 255) : null,
                                WeightLbs = weightLbs.HasValue ? (byte?)Math.Clamp(weightLbs.Value, 1, 255) : null,
                                WeightText = row.WeightText,
                                FinishPos = row.FinishPosition.HasValue
                                    ? (byte?)Math.Clamp(row.FinishPosition.Value, 1, 255)
                                    : null,
                                Source = SourceMarker,
                                SourceRunnerId = row.CleanRunnerId.ToString(CultureInfo.InvariantCulture)
                            },
                            transaction);
                        result.RunnerRows++;
                    }
                }

                transaction.Commit();
                result.HorseRows = horseIds.Count;
                result.CourseRows = connection.ExecuteScalar<int>(
                    "SELECT COUNT(*) FROM dbo.Pre1988MlpAbMap WHERE Kind = 'Course';");
                return result;
            }
            catch
            {
                try { transaction.Rollback(); } catch { }
                Cleanup();
                throw;
            }
        }

        public void Cleanup()
        {
            using var connection = new SqlConnection(_connectionString);
            connection.Open();
            EnsureMapTable(connection);
            CleanupCore(connection);
        }

        private static void EnsureMapTable(SqlConnection connection)
        {
            connection.Execute(@"
IF OBJECT_ID(N'dbo.Pre1988MlpAbMap', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Pre1988MlpAbMap
    (
        Kind     NVARCHAR(16) NOT NULL,
        EntityId BIGINT       NOT NULL,
        CONSTRAINT PK_Pre1988MlpAbMap PRIMARY KEY (Kind, EntityId)
    );
END;");
        }

        private static void CleanupCore(SqlConnection connection)
        {
            using var transaction = connection.BeginTransaction();
            try
            {
                connection.Execute(@"
DELETE FROM dbo.RunnerResult
WHERE Source = @Marker
   OR RaceId IN (SELECT CAST(EntityId AS INT) FROM dbo.Pre1988MlpAbMap WHERE Kind = 'Race');
DELETE FROM dbo.Race
WHERE Source = @Marker
   OR RaceId IN (SELECT CAST(EntityId AS INT) FROM dbo.Pre1988MlpAbMap WHERE Kind = 'Race');
DELETE FROM dbo.Horse
WHERE HorseId IN (SELECT CAST(EntityId AS INT) FROM dbo.Pre1988MlpAbMap WHERE Kind = 'Horse')
  AND NOT EXISTS (SELECT 1 FROM dbo.RunnerResult rr WHERE rr.HorseId = dbo.Horse.HorseId);
DELETE FROM dbo.Course
WHERE CourseId IN (SELECT CAST(EntityId AS INT) FROM dbo.Pre1988MlpAbMap WHERE Kind = 'Course')
  AND NOT EXISTS (SELECT 1 FROM dbo.Race r WHERE r.CourseId = dbo.Course.CourseId);
DELETE FROM dbo.Pre1988MlpAbMap;",
                    new { Marker = SourceMarker },
                    transaction,
                    commandTimeout: 180);
                transaction.Commit();
            }
            catch
            {
                try { transaction.Rollback(); } catch { }
                throw;
            }
        }

        private static string InferRaceType(string title)
        {
            if (title.Contains("Hurdle", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Hnrdle", StringComparison.OrdinalIgnoreCase))
            {
                return "Hurdle";
            }

            if (title.Contains("Steeple", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Chase", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Chose", StringComparison.OrdinalIgnoreCase))
            {
                return "Chase";
            }

            return "Flat";
        }

        private static int? ParseWeightLbs(string? weightText)
        {
            if (string.IsNullOrWhiteSpace(weightText))
            {
                return null;
            }

            var match = Regex.Match(weightText, @"(\d{1,2})\s*st(?:\s*(\d{1,2})\s*lb)?", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                return null;
            }

            int stone = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int pounds = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            int total = stone * 14 + pounds;
            return total is >= 70 and <= 260 ? total : null;
        }

        private static int? ParseDistanceYards(string? distanceText)
        {
            if (string.IsNullOrWhiteSpace(distanceText))
            {
                return null;
            }

            string text = distanceText.ToLowerInvariant();
            int total = 0;
            bool found = false;
            var mileMatch = Regex.Match(text, @"(\d+)\s*m(?:iles?)?\b");
            if (mileMatch.Success)
            {
                total += int.Parse(mileMatch.Groups[1].Value, CultureInfo.InvariantCulture) * 1760;
                found = true;
            }
            else if (text.Contains("one mile") || text.Contains("a mile"))
            {
                total += 1760;
                found = true;
            }
            else if (text.Contains("two miles"))
            {
                total += 3520;
                found = true;
            }

            var furlongMatch = Regex.Match(text, @"(\d+)\s*f(?:ur(?:longs?)?)?\b");
            if (furlongMatch.Success)
            {
                total += int.Parse(furlongMatch.Groups[1].Value, CultureInfo.InvariantCulture) * 220;
                found = true;
            }

            return found && total is >= 440 and <= 10000 ? total : null;
        }

        private sealed class OldRow
        {
            public long CleanRaceId { get; set; }
            public DateTime MeetingDate { get; set; }
            public string? MeetingName { get; set; }
            public string? RaceTitle { get; set; }
            public string? DistanceText { get; set; }
            public long? HistoricalHorseId { get; set; }
            public string? HorseName { get; set; }
            public int? AgeYears { get; set; }
            public string? WeightText { get; set; }
            public int? FinishPosition { get; set; }
            public long CleanRunnerId { get; set; }
        }

        private sealed class CourseRow
        {
            public short CourseId { get; set; }
            public string Name { get; set; } = string.Empty;
        }

        private sealed class IdentityNameRow
        {
            public long HistoricalHorseId { get; set; }
            public string HorseName { get; set; } = string.Empty;
        }
    }

    public sealed class Pre1988MlpImportResult
    {
        public List<int> RaceIds { get; set; } = new();
        public List<int> TrainingRaceIds { get; set; } = new();
        public int RunnerRows { get; set; }
        public int HorseRows { get; set; }
        public int CourseRows { get; set; }
    }
}
