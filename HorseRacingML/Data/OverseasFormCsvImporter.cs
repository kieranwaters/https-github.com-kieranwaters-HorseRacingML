using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    public sealed class OverseasFormCsvParseResult
    {
        public List<OverseasFormCsvRow> Rows { get; } = new();
        public List<string> Errors { get; } = new();
        public int DataRowsRead { get; set; }
        public int SkippedRows { get; set; }
    }

    public sealed class OverseasFormCsvRow
    {
        public int? HorseId { get; set; }
        public string? HorseName { get; set; }
        public string Source { get; set; } = "OverseasCsv";
        public string? SourceRaceId { get; set; }
        public string? SourceRunnerId { get; set; }
        public string Country { get; set; } = string.Empty;
        public DateTime RaceDate { get; set; }
        public string? CourseName { get; set; }
        public string? RaceType { get; set; }
        public string? Surface { get; set; }
        public string? Going { get; set; }
        public int? DistanceYards { get; set; }
        public byte? FinishPos { get; set; }
        public byte? RunnerCount { get; set; }
        public string? OutcomeCode { get; set; }
        public decimal? DistanceBeatenLengths { get; set; }
        public short? OfficialRating { get; set; }
        public byte? Age { get; set; }
        public byte? WeightLbs { get; set; }
    }

    /// <summary>
    /// Parser for the overseas past-performance CSV format. Kept separate from
    /// SQL persistence so the format and validation rules can be unit-tested
    /// without a database.
    /// </summary>
    public static class OverseasFormCsv
    {
        private static readonly Regex FinishPattern =
            new(@"^(\d{1,3})(?:st|nd|rd|th)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex BracketedText =
            new(@"\s*\([^\)]*\)|\s*\[[^\]]*\]", RegexOptions.Compiled);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);

        private static readonly Dictionary<string, string> HeaderAliases =
            new(StringComparer.Ordinal)
            {
                ["horsename"] = "horse_name",
                ["horse"] = "horse_name",
                ["horseid"] = "horse_id",
                ["racedate"] = "race_date",
                ["date"] = "race_date",
                ["country"] = "country",
                ["countrycode"] = "country",
                ["jurisdiction"] = "country",
                ["source"] = "source",
                ["sourceraceid"] = "source_race_id",
                ["raceid"] = "source_race_id",
                ["sourcerunnerid"] = "source_runner_id",
                ["runnerid"] = "source_runner_id",
                ["course"] = "course_name",
                ["coursename"] = "course_name",
                ["track"] = "course_name",
                ["racetype"] = "race_type",
                ["type"] = "race_type",
                ["surface"] = "surface",
                ["going"] = "going",
                ["ground"] = "going",
                ["distanceyards"] = "distance_yards",
                ["distance"] = "distance_yards",
                ["dist"] = "distance_yards",
                ["distancemetres"] = "distance_metres",
                ["distancemeters"] = "distance_metres",
                ["distancem"] = "distance_metres",
                ["metres"] = "distance_metres",
                ["meters"] = "distance_metres",
                ["finishpos"] = "finish_pos",
                ["position"] = "finish_pos",
                ["pos"] = "finish_pos",
                ["finish"] = "finish_pos",
                ["placing"] = "finish_pos",
                ["runnercount"] = "runner_count",
                ["fieldsize"] = "runner_count",
                ["runners"] = "runner_count",
                ["ran"] = "runner_count",
                ["outcomecode"] = "outcome_code",
                ["outcome"] = "outcome_code",
                ["distancebeatenlengths"] = "beaten_lengths",
                ["distancebeaten"] = "beaten_lengths",
                ["beatenlengths"] = "beaten_lengths",
                ["btn"] = "beaten_lengths",
                ["margin"] = "beaten_lengths",
                ["officialrating"] = "official_rating",
                ["rating"] = "official_rating",
                ["age"] = "age",
                ["weightlbs"] = "weight_lbs",
                ["weight"] = "weight_lbs"
            };

        public static OverseasFormCsvParseResult Parse(TextReader reader, string? defaultSource = null)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));

            var result = new OverseasFormCsvParseResult();
            var records = ReadRecords(reader).GetEnumerator();
            if (!records.MoveNext())
            {
                result.Errors.Add("CSV file is empty.");
                return result;
            }

            var headerRecord = records.Current;
            var headerIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < headerRecord.Fields.Count; i++)
            {
                var normalized = NormalizeHeader(headerRecord.Fields[i]);
                if (normalized.Length == 0)
                {
                    continue;
                }

                if (!HeaderAliases.TryGetValue(normalized, out var canonical))
                {
                    canonical = normalized;
                }

                headerIndex.TryAdd(canonical, i);
            }

            bool hasHorse =
                headerIndex.ContainsKey("horse_name") || headerIndex.ContainsKey("horse_id");
            if (!hasHorse || !headerIndex.ContainsKey("race_date") || !headerIndex.ContainsKey("country"))
            {
                result.Errors.Add(
                    "CSV header must include horse_name (or horse_id), race_date and country columns.");
                return result;
            }

            while (records.MoveNext())
            {
                var record = records.Current;
                result.DataRowsRead++;
                try
                {
                    var row = ParseRow(record.Fields, headerIndex, defaultSource);
                    if (row is not null)
                    {
                        result.Rows.Add(row);
                    }
                    else
                    {
                        result.SkippedRows++;
                    }
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException)
                {
                    result.Errors.Add($"Line {record.Line}: {ex.Message}");
                }
            }

            return result;
        }

        internal static string CleanHorseDisplayName(string? horseName)
        {
            if (string.IsNullOrWhiteSpace(horseName))
            {
                return string.Empty;
            }

            string cleaned = BracketedText.Replace(horseName, " ");
            cleaned = Whitespace.Replace(cleaned.Trim(), " ");
            return cleaned.Length == 0 ? horseName.Trim() : cleaned;
        }

        private static OverseasFormCsvRow? ParseRow(
            IReadOnlyList<string> fields,
            IReadOnlyDictionary<string, int> headerIndex,
            string? defaultSource)
        {
            string? Get(string canonical)
            {
                if (!headerIndex.TryGetValue(canonical, out int index) || index >= fields.Count)
                {
                    return null;
                }

                var value = fields[index]?.Trim();
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }

            string? horseName = Get("horse_name");
            int? horseId = ParseNullableInt(Get("horse_id"), "horse_id");
            if (horseId.HasValue && horseId.Value <= 0)
            {
                throw new FormatException("horse_id must be a positive integer.");
            }
            if (string.IsNullOrWhiteSpace(horseName) && !horseId.HasValue)
            {
                throw new FormatException("horse_name or horse_id is required.");
            }

            string? raceDateText = Get("race_date");
            if (string.IsNullOrWhiteSpace(raceDateText) || !TryParseDate(raceDateText, out var raceDate))
            {
                throw new FormatException($"race_date '{raceDateText ?? "<blank>"}' is not a recognised date.");
            }

            string? countryText = Get("country");
            if (string.IsNullOrWhiteSpace(countryText))
            {
                throw new FormatException("country is required.");
            }

            var country = RacingJurisdiction.NormalizeCountry(countryText);
            if (!RacingJurisdiction.IsOverseas(country))
            {
                throw new FormatException(
                    $"country '{countryText}' is a UK/Irish jurisdiction; only overseas runs belong in OverseasRunnerResult.");
            }

            string? finishText = Get("finish_pos");
            byte? finishPos = ParseFinish(finishText);
            string? outcomeText = Get("outcome_code");
            if (string.IsNullOrWhiteSpace(outcomeText) && !finishPos.HasValue)
            {
                outcomeText = finishText;
            }

            string? outcomeCode = null;
            if (!string.IsNullOrWhiteSpace(outcomeText))
            {
                outcomeCode = MapOutcomeText(outcomeText)
                    ?? NormalizeOutcomeCode(outcomeText);
            }

            if (IsNonRunnerOutcome(outcomeCode))
            {
                return null;
            }

            if (finishPos.HasValue)
            {
                outcomeCode = null;
            }

            byte? runnerCount = ParseNullableByte(Get("runner_count"), "runner_count", min: 1);
            if (finishPos.HasValue && runnerCount.HasValue && finishPos.Value > runnerCount.Value)
            {
                throw new FormatException(
                    $"finish_pos {finishPos.Value} exceeds runner_count {runnerCount.Value}.");
            }

            string? surfaceText = Get("surface");
            var surface = surfaceText is null ? null : FeatureText.NormalizeSurface(surfaceText);
            if (string.Equals(surface, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                surface = null;
            }

            string? goingText = Get("going");
            var going = goingText is null ? null : FeatureText.NormalizeGoing(goingText);
            if (string.Equals(going, "unknown", StringComparison.OrdinalIgnoreCase))
            {
                going = null;
            }

            string? raceTypeText = Get("race_type");
            string? raceType = null;
            if (raceTypeText is not null)
            {
                var derived = FeatureText.DeriveRaceType(raceTypeText, null, surface);
                raceType = string.Equals(derived, "unknown", StringComparison.OrdinalIgnoreCase)
                    ? null
                    : derived;
            }

            int? distanceYards = ParseDistanceYards(Get("distance_yards"), Get("distance_metres"));
            byte? age = ParseNullableByte(Get("age"), "age", min: 1);
            byte? weight = ParseWeightLbs(Get("weight_lbs"));
            decimal? beatenLengths = ParseBeatenLengths(Get("beaten_lengths"));
            short? rating = ParseNullableShort(Get("official_rating"), "official_rating");

            string source = Truncate(Get("source") ?? defaultSource?.Trim(), 32) ?? "OverseasCsv";

            return new OverseasFormCsvRow
            {
                HorseId = horseId,
                HorseName = horseName,
                Source = source,
                SourceRaceId = Truncate(Get("source_race_id"), 128),
                SourceRunnerId = Truncate(Get("source_runner_id"), 128),
                Country = country,
                RaceDate = raceDate.Date,
                CourseName = Truncate(Get("course_name"), 256),
                RaceType = raceType,
                Surface = surface,
                Going = going,
                DistanceYards = distanceYards,
                FinishPos = finishPos,
                RunnerCount = runnerCount,
                OutcomeCode = outcomeCode,
                DistanceBeatenLengths = beatenLengths,
                OfficialRating = rating,
                Age = age,
                WeightLbs = weight
            };
        }

        private static bool TryParseDate(string text, out DateTime date)
        {
            string[] formats =
            {
                "yyyy-MM-dd", "yyyy/MM/dd", "yyyyMMdd", "dd/MM/yyyy", "dd-MM-yyyy"
            };
            if (DateTime.TryParseExact(
                    text.Trim(),
                    formats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out date))
            {
                return true;
            }

            return DateTime.TryParse(
                text.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out date);
        }

        private static byte? ParseFinish(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var trimmed = text.Trim();
            var match = FinishPattern.Match(trimmed);
            if (!match.Success)
            {
                return null;
            }

            if (!byte.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
                value == 0)
            {
                throw new FormatException($"finish_pos '{text}' must be between 1 and 255.");
            }

            return value;
        }

        private static string? NormalizeOutcomeCode(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var normalized = Regex.Replace(text.Trim().ToUpperInvariant(), @"\s+", " ");
            return Truncate(normalized, 32);
        }

        private static string? MapOutcomeText(string text)
        {
            var normalized = Regex.Replace(text.Trim().ToUpperInvariant(), @"[\s\-_]+", " ");
            return normalized switch
            {
                "PULLED UP" or "PU" or "P U" => "PU",
                "FELL" or "F" => "F",
                "UNSEATED RIDER" or "UNSEATED" or "UR" => "UR",
                "BROUGHT DOWN" or "BD" => "BD",
                "REFUSED" or "REF" => "REF",
                "DID NOT FINISH" or "DNF" => "DNF",
                "NON RUNNER" or "NONRUNNER" or "NR" => "NR",
                "WITHDRAWN" or "WD" => "WD",
                _ => null
            };
        }

        private static bool IsNonRunnerOutcome(string? outcomeCode)
        {
            return string.Equals(outcomeCode, "NR", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(outcomeCode, "WD", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(outcomeCode, "NONRUNNER", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(outcomeCode, "WITHDRAWN", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(outcomeCode, "VOID", StringComparison.OrdinalIgnoreCase);
        }

        private static int? ParseDistanceYards(string? yardsText, string? metresText)
        {
            if (!string.IsNullOrWhiteSpace(yardsText))
            {
                if (int.TryParse(yardsText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var yards))
                {
                    if (yards <= 0)
                    {
                        throw new FormatException("distance_yards must be positive.");
                    }

                    return yards;
                }

                int parsed = RaceResultsScraper.ParseDistanceToYards(yardsText);
                if (parsed > 0 && parsed <= 10_000)
                {
                    return parsed;
                }

                throw new FormatException(
                    $"distance_yards '{yardsText}' is not a recognised distance; use numeric yards or distance_metres.");
            }

            if (!string.IsNullOrWhiteSpace(metresText))
            {
                if (!double.TryParse(
                        metresText.Replace(",", string.Empty),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var metres) ||
                    metres <= 0 ||
                    !double.IsFinite(metres))
                {
                    throw new FormatException($"distance_metres '{metresText}' must be a positive number.");
                }

                return (int)Math.Round(metres * 1.0936133, MidpointRounding.AwayFromZero);
            }

            return null;
        }

        private static byte? ParseNullableByte(string? text, string field, byte min)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            if (!byte.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
                value < min)
            {
                throw new FormatException($"{field} '{text}' must be an integer >= {min}.");
            }

            return value;
        }

        private static short? ParseNullableShort(string? text, string field)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            if (!short.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ||
                value <= 0)
            {
                throw new FormatException($"{field} '{text}' must be a positive integer.");
            }

            return value;
        }

        private static int? ParseNullableInt(string? text, string field)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                throw new FormatException($"{field} '{text}' must be an integer.");
            }

            return value;
        }

        private static byte? ParseWeightLbs(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var trimmed = text.Trim();
            if (byte.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric))
            {
                return numeric > 0 ? numeric : throw new FormatException($"weight_lbs '{text}' must be positive.");
            }

            var parsed = BhaRacecardParser.ParseWeightLbs(trimmed);
            if (!parsed.HasValue || parsed.Value <= 0 || parsed.Value > byte.MaxValue)
            {
                throw new FormatException($"weight_lbs '{text}' is not a recognised weight.");
            }

            return (byte)parsed.Value;
        }

        private static decimal? ParseBeatenLengths(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var parsed = RaceResultsScraper.ParseBeatenLengths(text.Trim());
            if (!parsed.HasValue)
            {
                throw new FormatException($"beaten_lengths '{text}' is not a recognised margin.");
            }

            return parsed.Value;
        }

        private static string NormalizeHeader(string? header)
        {
            if (string.IsNullOrWhiteSpace(header))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(header.Length);
            foreach (char character in header.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(character))
                {
                    builder.Append(character);
                }
            }

            return builder.ToString();
        }

        internal static string? Truncate(string? value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var trimmed = value.Trim();
            return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
        }

        private static IEnumerable<(int Line, List<string> Fields)> ReadRecords(TextReader reader)
        {
            var fields = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;
            bool recordHasData = false;
            int line = 1;
            int recordStartLine = 1;

            int next;
            while ((next = reader.Read()) != -1)
            {
                char character = (char)next;
                if (inQuotes)
                {
                    if (character == '"')
                    {
                        if (reader.Peek() == '"')
                        {
                            reader.Read();
                            field.Append('"');
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(character);
                        if (character == '\n')
                        {
                            line++;
                        }
                    }

                    continue;
                }

                if (character == '"')
                {
                    recordHasData = true;
                    if (field.Length == 0)
                    {
                        inQuotes = true;
                    }
                    else
                    {
                        field.Append(character);
                    }

                    continue;
                }

                if (character == ',')
                {
                    fields.Add(field.ToString());
                    field.Clear();
                    recordHasData = true;
                    continue;
                }

                if (character == '\r' || character == '\n')
                {
                    if (character == '\r' && reader.Peek() == '\n')
                    {
                        reader.Read();
                    }

                    fields.Add(field.ToString());
                    field.Clear();
                    if (recordHasData || fields.Count > 1 || !string.IsNullOrWhiteSpace(fields[0]))
                    {
                        yield return (recordStartLine, fields);
                    }

                    fields = new List<string>();
                    recordHasData = false;
                    line++;
                    recordStartLine = line;
                    continue;
                }

                field.Append(character);
                recordHasData = true;
            }

            if (recordHasData || field.Length > 0 || fields.Count > 0)
            {
                fields.Add(field.ToString());
                if (fields.Count > 1 || !string.IsNullOrWhiteSpace(fields[0]))
                {
                    yield return (recordStartLine, fields);
                }
            }
        }
    }

    public sealed class OverseasFormImportSummary
    {
        public bool DryRun { get; set; }
        public int RowsRead { get; set; }
        public int ValidRows { get; set; }
        public int Imported { get; set; }
        public int Updated { get; set; }
        public int Skipped { get; set; }
        public int Failed { get; set; }
        public int HorsesCreated { get; set; }
        public List<string> Errors { get; } = new();

        public string FormatSummary()
        {
            return $"overseas form {(DryRun ? "(dry run) " : string.Empty)}: " +
                   $"rows {RowsRead}, valid {ValidRows}, inserted {Imported}, updated {Updated}, " +
                   $"skipped {Skipped}, failed {Failed}, horses created {HorsesCreated}";
        }
    }

    public sealed class OverseasFormCsvImporter
    {
        private readonly string _connectionString;
        private readonly Action<string> _log;

        public OverseasFormCsvImporter(string connectionString, Action<string>? log = null)
        {
            _connectionString = connectionString
                ?? throw new ArgumentNullException(nameof(connectionString));
            _log = log ?? Console.WriteLine;
        }

        public OverseasFormImportSummary ImportFile(
            string path,
            string? defaultSource = null,
            bool dryRun = false,
            bool createMissingHorses = true)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("A CSV file path is required.", nameof(path));
            }
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"Overseas form CSV was not found: {path}", path);
            }

            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return Import(reader, defaultSource, dryRun, createMissingHorses);
        }

        public OverseasFormImportSummary Import(
            TextReader reader,
            string? defaultSource = null,
            bool dryRun = false,
            bool createMissingHorses = true)
        {
            if (reader is null) throw new ArgumentNullException(nameof(reader));

            var parsed = OverseasFormCsv.Parse(reader, defaultSource);
            var summary = new OverseasFormImportSummary
            {
                DryRun = dryRun,
                RowsRead = parsed.DataRowsRead,
                ValidRows = parsed.Rows.Count,
                Skipped = parsed.SkippedRows,
                Failed = parsed.Errors.Count
            };
            summary.Errors.AddRange(parsed.Errors);

            if (dryRun)
            {
                _log(summary.FormatSummary());
                foreach (var error in summary.Errors.Take(20))
                {
                    _log($"[overseas-form] {error}");
                }
                return summary;
            }

            using var conn = new SqlConnection(_connectionString);
            conn.Open();
            using var tx = conn.BeginTransaction(IsolationLevel.Serializable);

            var horseRows = conn.Query<(int HorseId, string Name)>(
                "SELECT HorseId, Name FROM dbo.Horse ORDER BY HorseId;",
                transaction: tx).ToList();
            var ids = new HashSet<int>(horseRows.Select(row => row.HorseId));
            var byNormalizedName = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var horse in horseRows)
            {
                var normalized = FeatureText.NormalizeHorseName(horse.Name);
                if (normalized.Length > 0)
                {
                    byNormalizedName.TryAdd(normalized, horse.HorseId);
                }
            }

            const string upsertSql = @"
IF EXISTS (SELECT 1 FROM dbo.OverseasRunnerResult WHERE ImportKey = @ImportKey)
BEGIN
    UPDATE dbo.OverseasRunnerResult
       SET HorseId = @HorseId,
           Source = @Source,
           SourceRaceId = @SourceRaceId,
           SourceRunnerId = @SourceRunnerId,
           HorseName = @HorseName,
           Country = @Country,
           RaceDate = @RaceDate,
           CourseName = @CourseName,
           RaceType = @RaceType,
           Surface = @Surface,
           Going = @Going,
           DistanceYards = @DistanceYards,
           FinishPos = @FinishPos,
           RunnerCount = @RunnerCount,
           OutcomeCode = @OutcomeCode,
           DistanceBeatenLengths = @DistanceBeatenLengths,
           OfficialRating = @OfficialRating,
           Age = @Age,
           WeightLbs = @WeightLbs,
           UpdatedUtc = SYSUTCDATETIME()
     WHERE ImportKey = @ImportKey;
    SELECT 1;
END
ELSE
BEGIN
    INSERT INTO dbo.OverseasRunnerResult
        (HorseId, Source, SourceRaceId, SourceRunnerId, HorseName, Country, RaceDate,
         CourseName, RaceType, Surface, Going, DistanceYards, FinishPos, RunnerCount,
         OutcomeCode, DistanceBeatenLengths, OfficialRating, Age, WeightLbs, ImportKey)
    VALUES
        (@HorseId, @Source, @SourceRaceId, @SourceRunnerId, @HorseName, @Country, @RaceDate,
         @CourseName, @RaceType, @Surface, @Going, @DistanceYards, @FinishPos, @RunnerCount,
         @OutcomeCode, @DistanceBeatenLengths, @OfficialRating, @Age, @WeightLbs, @ImportKey);
    SELECT 0;
END";

            const string insertHorseSql = @"
IF EXISTS (SELECT 1 FROM dbo.Horse WHERE Name = @Name)
    SELECT TOP (1) HorseId FROM dbo.Horse WHERE Name = @Name ORDER BY HorseId;
ELSE
BEGIN
    INSERT INTO dbo.Horse(Name) VALUES (@Name);
    SELECT CAST(SCOPE_IDENTITY() AS INT);
END";

            foreach (var row in parsed.Rows)
            {
                try
                {
                    int horseId;
                    if (row.HorseId.HasValue)
                    {
                        if (!ids.Contains(row.HorseId.Value))
                        {
                            throw new InvalidOperationException(
                                $"horse_id {row.HorseId.Value} was not found in dbo.Horse.");
                        }

                        horseId = row.HorseId.Value;
                    }
                    else
                    {
                        var normalized = FeatureText.NormalizeHorseName(row.HorseName);
                        if (normalized.Length == 0)
                        {
                            throw new InvalidOperationException("horse_name is empty after normalisation.");
                        }

                        if (!byNormalizedName.TryGetValue(normalized, out horseId))
                        {
                            if (!createMissingHorses)
                            {
                                throw new InvalidOperationException(
                                    $"No Horse row matches '{row.HorseName}' and --no-create-horses is set.");
                            }

                            var displayName = OverseasFormCsv.CleanHorseDisplayName(row.HorseName);
                            if (string.IsNullOrWhiteSpace(displayName))
                            {
                                throw new InvalidOperationException(
                                    $"Could not derive a Horse.Name from '{row.HorseName}'.");
                            }

                            horseId = conn.QuerySingle<int>(
                                insertHorseSql,
                                new { Name = displayName },
                                transaction: tx);
                            ids.Add(horseId);
                            byNormalizedName[normalized] = horseId;
                            summary.HorsesCreated++;
                        }
                    }

                    var entity = new OverseasRunnerResult
                    {
                        HorseId = horseId,
                        Source = row.Source,
                        SourceRaceId = row.SourceRaceId,
                        SourceRunnerId = row.SourceRunnerId,
                        HorseName = OverseasFormCsv.Truncate(row.HorseName, 256),
                        Country = row.Country,
                        RaceDate = row.RaceDate.Date,
                        CourseName = row.CourseName,
                        RaceType = row.RaceType,
                        Surface = row.Surface,
                        Going = row.Going,
                        DistanceYards = row.DistanceYards,
                        FinishPos = row.FinishPos,
                        RunnerCount = row.RunnerCount,
                        OutcomeCode = row.OutcomeCode,
                        DistanceBeatenLengths = row.DistanceBeatenLengths,
                        OfficialRating = row.OfficialRating,
                        Age = row.Age,
                        WeightLbs = row.WeightLbs
                    };
                    entity.ImportKey = BuildImportKey(entity);

                    int updated = conn.QuerySingle<int>(upsertSql, entity, tx);
                    if (updated == 1)
                    {
                        summary.Updated++;
                    }
                    else
                    {
                        summary.Imported++;
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or FormatException)
                {
                    summary.Failed++;
                    summary.Errors.Add($"horse '{row.HorseName ?? row.HorseId?.ToString(CultureInfo.InvariantCulture) ?? "?"}': {ex.Message}");
                }
            }

            tx.Commit();
            _log(summary.FormatSummary());
            foreach (var error in summary.Errors.Take(20))
            {
                _log($"[overseas-form] {error}");
            }
            if (summary.Errors.Count > 20)
            {
                _log($"[overseas-form] {summary.Errors.Count - 20} more validation error(s) not shown.");
            }

            return summary;
        }

        internal static string BuildImportKey(OverseasRunnerResult row)
        {
            if (row is null) throw new ArgumentNullException(nameof(row));

            string payload;
            if (!string.IsNullOrWhiteSpace(row.SourceRaceId) &&
                !string.IsNullOrWhiteSpace(row.SourceRunnerId))
            {
                payload = $"ids|{row.Source}|{row.SourceRaceId}|{row.SourceRunnerId}|{row.HorseId}";
            }
            else if (!string.IsNullOrWhiteSpace(row.SourceRaceId))
            {
                payload = $"race|{row.Source}|{row.SourceRaceId}|{row.HorseId}";
            }
            else
            {
                string course = NormalizeKeyPart(row.CourseName);
                string raceType = NormalizeKeyPart(row.RaceType);
                string result = row.FinishPos?.ToString(CultureInfo.InvariantCulture)
                    ?? row.OutcomeCode
                    ?? string.Empty;
                payload = $"natural|{row.Source}|{row.HorseId}|{row.RaceDate:yyyy-MM-dd}|" +
                          $"{course}|{raceType}|{row.DistanceYards?.ToString(CultureInfo.InvariantCulture) ?? string.Empty}|{result}";
            }

            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(payload));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static string NormalizeKeyPart(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return Regex.Replace(value.Trim().ToLowerInvariant(), @"\s+", " ");
        }
    }
}
