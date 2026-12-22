using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HorseRacingML.Models;
using HorseRacingML.ML;
using HorseRacingML.Scraping;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Lightweight CSV importers for licensed external data exports that are
    /// not available over a public API: independent ratings/speed figures and
    /// GPS/tracking data (TPD/Trakus-style columns). The importers are
    /// idempotent through the MarketDataRepository content-hash upserts.
    /// </summary>
    public sealed class ExternalDataCsvImporter
    {
        private readonly MarketDataRepository _repository;

        public ExternalDataCsvImporter(MarketDataRepository repository)
        {
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        public (int Inserted, int Touched, int Skipped) ImportRatings(
            string path,
            string defaultSource,
            bool isPreRace = true,
            Action<string>? log = null)
        {
            var rows = ReadCsv(path);
            var snapshots = new List<RunnerRatingSnapshot>();
            int skipped = 0;
            foreach (var row in rows)
            {
                if (!TryGetDate(row, out var raceDate) || !TryGetNonEmpty(row, out var horseName, "horse_name", "horse", "runner"))
                {
                    skipped++;
                    continue;
                }
                string source = FirstNonEmpty(row, "source") ?? defaultSource;
                if (string.IsNullOrWhiteSpace(source))
                {
                    skipped++;
                    continue;
                }
                string normalized = ExternalMarketFeatureLookup.NormalizeHorse(horseName!);
                var snapshot = new RunnerRatingSnapshot
                {
                    Source = source!.Trim(),
                    FixtureDate = raceDate,
                    CourseName = FirstNonEmpty(row, "course_name", "course", "venue"),
                    ScheduledOff = TryGetTime(row, out var off) ? off : null,
                    RaceTitle = FirstNonEmpty(row, "race_title", "race", "title"),
                    HorseName = horseName!.Trim(),
                    NormalizedHorseName = normalized,
                    ClothNumber = TryGetByte(row, "cloth_number", "cloth"),
                    CapturedUtc = DateTime.UtcNow,
                    LastObservedUtc = DateTime.UtcNow,
                    TimeformStars = TryGetByte(row, "timeform_stars", "stars"),
                    TimeformRating123 = TryGetByte(row, "timeform_rating123", "rating123"),
                    OfficialRating = TryGetShort(row, "official_rating", "or", "rating"),
                    PerformanceFigure = TryGetFloat(row, "performance_figure", "speed_figure", "figure"),
                    RatingValue = TryGetFloat(row, "rating_value", "value", "rating"),
                    RatingType = FirstNonEmpty(row, "rating_type", "type") ?? "Rating",
                    IsPreRace = TryGetBool(row, "is_pre_race") ?? isPreRace
                };
                snapshots.Add(snapshot);
            }

            var (inserted, touched) = _repository.UpsertRunnerRatings(snapshots);
            log?.Invoke($"[external-ratings] rows {rows.Count}, inserted {inserted}, updated/touched {touched}, skipped {skipped}.");
            return (inserted, touched, skipped);
        }

        public (int Inserted, int Touched, int Skipped) ImportTracking(
            string path,
            string defaultSource,
            Action<string>? log = null)
        {
            var rows = ReadCsv(path);
            var snapshots = new List<RunnerTrackingData>();
            int skipped = 0;
            foreach (var row in rows)
            {
                if (!TryGetNonEmpty(row, out var horseName, "horse_name", "horse", "runner"))
                {
                    skipped++;
                    continue;
                }
                string source = FirstNonEmpty(row, "source") ?? defaultSource;
                if (string.IsNullOrWhiteSpace(source))
                {
                    skipped++;
                    continue;
                }
                TryGetDate(row, out var raceDate);
                var snapshot = new RunnerTrackingData
                {
                    Source = source!.Trim(),
                    FixtureDate = raceDate == default ? (DateTime?)null : raceDate,
                    CourseName = FirstNonEmpty(row, "course_name", "course", "venue"),
                    HorseName = horseName!.Trim(),
                    NormalizedHorseName = ExternalMarketFeatureLookup.NormalizeHorse(horseName!),
                    GroundLossLengths = TryGetFloat(row, "ground_loss_lengths", "ground_loss"),
                    GroundLossYards = TryGetFloat(row, "ground_loss_yards"),
                    WideTripFlag = TryGetBool(row, "wide_trip_flag", "wide"),
                    WideTripYards = TryGetFloat(row, "wide_trip_yards"),
                    StrideLengthM = TryGetFloat(row, "stride_length_m", "stride_length"),
                    StrideFrequencyHz = TryGetFloat(row, "stride_frequency_hz", "stride_frequency"),
                    EarlyPositionNorm = TryGetFloat(row, "early_position_norm"),
                    ClosingPositionNorm = TryGetFloat(row, "closing_position_norm"),
                    MaxSpeedMps = TryGetFloat(row, "max_speed_mps"),
                    AverageSpeedMps = TryGetFloat(row, "average_speed_mps"),
                    PositionDataJson = FirstNonEmpty(row, "position_data_json", "positions_json"),
                    CapturedUtc = DateTime.UtcNow,
                    SourceKey = FirstNonEmpty(row, "source_key", "race_id", "source_race_id")
                };
                // Require at least one tracking metric or position payload.
                if (!snapshot.GroundLossLengths.HasValue && !snapshot.GroundLossYards.HasValue &&
                    !snapshot.WideTripFlag.HasValue && !snapshot.WideTripYards.HasValue &&
                    !snapshot.StrideLengthM.HasValue && !snapshot.StrideFrequencyHz.HasValue &&
                    !snapshot.MaxSpeedMps.HasValue && !snapshot.AverageSpeedMps.HasValue &&
                    string.IsNullOrWhiteSpace(snapshot.PositionDataJson))
                {
                    skipped++;
                    continue;
                }
                snapshots.Add(snapshot);
            }

            var (inserted, touched) = _repository.UpsertTrackingData(snapshots);
            log?.Invoke($"[external-tracking] rows {rows.Count}, inserted {inserted}, updated/touched {touched}, skipped {skipped}.");
            return (inserted, touched, skipped);
        }

        public static List<Dictionary<string, string>> ReadCsv(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                throw new FileNotFoundException("CSV file was not found.", path);
            }

            var lines = File.ReadAllLines(path, Encoding.UTF8);
            var rows = new List<Dictionary<string, string>>();
            if (lines.Length == 0)
            {
                return rows;
            }

            var headers = ParseLine(lines[0]);
            for (int i = 1; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i]))
                {
                    continue;
                }
                var values = ParseLine(lines[i]);
                var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < headers.Count; c++)
                {
                    string header = headers[c].Trim().Trim('\uFEFF');
                    if (header.Length == 0)
                    {
                        continue;
                    }
                    row[header] = c < values.Count ? values[c].Trim() : string.Empty;
                }
                rows.Add(row);
            }
            return rows;
        }

        private static List<string> ParseLine(string line)
        {
            var result = new List<string>();
            var current = new StringBuilder();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }
                }
                else if (ch == ',' && !inQuotes)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(ch);
                }
            }
            result.Add(current.ToString());
            return result;
        }

        private static string? FirstNonEmpty(Dictionary<string, string> row, params string[] names)
        {
            foreach (var name in names)
            {
                if (row.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
            return null;
        }

        private static bool TryGetNonEmpty(Dictionary<string, string> row, out string? value, params string[] names)
        {
            value = FirstNonEmpty(row, names);
            return !string.IsNullOrWhiteSpace(value);
        }

        private static bool TryGetDate(Dictionary<string, string> row, out DateTime date)
        {
            string? text = FirstNonEmpty(row, "race_date", "date", "fixture_date");
            if (!string.IsNullOrWhiteSpace(text) &&
                DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                date = date.Date;
                return true;
            }
            date = default;
            return false;
        }

        private static bool TryGetTime(Dictionary<string, string> row, out TimeSpan time)
        {
            string? text = FirstNonEmpty(row, "scheduled_off", "off_time", "time");
            if (!string.IsNullOrWhiteSpace(text) &&
                TimeSpan.TryParse(text.Trim(), CultureInfo.InvariantCulture, out time))
            {
                return true;
            }
            time = default;
            return false;
        }

        private static float? TryGetFloat(Dictionary<string, string> row, params string[] names)
        {
            string? text = FirstNonEmpty(row, names);
            return !string.IsNullOrWhiteSpace(text) &&
                   float.TryParse(text.Replace(",", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                   float.IsFinite(value)
                ? value
                : null;
        }

        private static short? TryGetShort(Dictionary<string, string> row, params string[] names)
        {
            string? text = FirstNonEmpty(row, names);
            if (!string.IsNullOrWhiteSpace(text) &&
                int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) &&
                value >= short.MinValue && value <= short.MaxValue)
            {
                return (short)value;
            }
            return null;
        }

        private static byte? TryGetByte(Dictionary<string, string> row, params string[] names)
        {
            string? text = FirstNonEmpty(row, names);
            if (!string.IsNullOrWhiteSpace(text) &&
                int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) &&
                value >= 0 && value <= byte.MaxValue)
            {
                return (byte)value;
            }
            return null;
        }

        private static bool? TryGetBool(Dictionary<string, string> row, params string[] names)
        {
            string? text = FirstNonEmpty(row, names);
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            string normalized = text.Trim().ToLowerInvariant();
            if (normalized is "1" or "true" or "yes" or "y") return true;
            if (normalized is "0" or "false" or "no" or "n") return false;
            return null;
        }
    }
}
