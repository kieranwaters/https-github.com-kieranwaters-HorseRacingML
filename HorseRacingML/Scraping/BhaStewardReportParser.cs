using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using HorseRacingML.Models;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Parses the BHA public stewards-room report feed. The API is the same
    /// public read-only endpoint used by the BHA website; reports are stored
    /// as raw HTML alongside normalised course/date keys for later horse-level
    /// parsing.
    /// </summary>
    public static class BhaStewardReportParser
    {
        public static IReadOnlyList<BhaStewardReportInfo> Parse(JsonElement root)
        {
            var results = new List<BhaStewardReportInfo>();
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetProperty(root, "data", out var data) ||
                data.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (!TryGetInt(item, "fixtureId", out int fixtureId) || fixtureId <= 0)
                {
                    continue;
                }

                int year = TryGetInt(item, "year", out int parsedYear) && parsedYear > 0
                    ? parsedYear
                    : DateTime.UtcNow.Year;
                if (!TryGetDate(item, out DateTime reportDate))
                {
                    reportDate = DateTime.MinValue;
                }

                string course = ReadString(item, "course")?.Trim() ?? string.Empty;
                if (string.IsNullOrEmpty(course) && reportDate == DateTime.MinValue)
                {
                    continue;
                }

                results.Add(new BhaStewardReportInfo
                {
                    FixtureId = fixtureId,
                    FixtureYear = year,
                    ReportDate = reportDate,
                    CourseName = course,
                    PdfReportUrl = EmptyToNull(ReadString(item, "pdfReportUrl")),
                    AbandonedReason = EmptyToNull(ReadString(item, "abandonedReason")),
                    FixtureComments = EmptyToNull(ReadString(item, "fixtureComments")),
                    EnquiryHtml = EmptyToNull(ReadString(item, "enquiry"))
                });
            }

            return results;
        }

        private static bool TryGetDate(JsonElement item, out DateTime date)
        {
            date = default;
            string? text = ReadString(item, "date");
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            return DateTime.TryParseExact(
                       text.Trim(),
                       "yyyy-MM-dd",
                       CultureInfo.InvariantCulture,
                       DateTimeStyles.None,
                       out date) ||
                   DateTime.TryParse(
                       text.Trim(),
                       CultureInfo.InvariantCulture,
                       DateTimeStyles.None,
                       out date);
        }

        private static bool TryGetInt(JsonElement item, string name, out int value)
        {
            value = 0;
            if (!TryGetProperty(item, name, out var property))
            {
                return false;
            }

            if (property.ValueKind == JsonValueKind.Number)
            {
                return property.TryGetInt32(out value);
            }

            return property.ValueKind == JsonValueKind.String &&
                   int.TryParse(
                       property.GetString(),
                       NumberStyles.Integer,
                       CultureInfo.InvariantCulture,
                       out value);
        }

        private static string? ReadString(JsonElement item, string name)
        {
            if (!TryGetProperty(item, name, out var property))
            {
                return null;
            }

            return property.ValueKind switch
            {
                JsonValueKind.String => property.GetString(),
                JsonValueKind.Number => property.GetRawText(),
                _ => null
            };
        }

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = property.Value;
                        return true;
                    }
                }
            }

            value = default;
            return false;
        }

        private static string? EmptyToNull(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
