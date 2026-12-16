using System;
using System.Collections.Generic;
using HorseRacingML.Services;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Small jurisdiction helper shared by the overseas-form importer and the
    /// feature builder. Domestic means Great Britain or Ireland; any other
    /// non-empty country/jurisdiction code is treated as overseas.
    /// </summary>
    public static class RacingJurisdiction
    {
        private static readonly HashSet<string> DomesticNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "GB", "GBR", "UK", "UNITED KINGDOM", "GREAT BRITAIN", "BRITAIN",
            "ENGLAND", "SCOTLAND", "WALES", "NORTHERN IRELAND",
            "IRE", "IRL", "IRELAND", "REPUBLIC OF IRELAND"
        };

        public static string NormalizeCountry(string? country)
        {
            if (string.IsNullOrWhiteSpace(country))
            {
                return string.Empty;
            }

            return string.Join(
                " ",
                country.Trim().Split(
                    new[] { ' ', '\t', '\r', '\n', '-', '_' },
                    StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        }

        public static bool IsUkOrIreland(string? country)
        {
            var normalized = NormalizeCountry(country);
            return normalized.Length > 0 && DomesticNames.Contains(normalized);
        }

        public static bool IsOverseas(string? country)
        {
            var normalized = NormalizeCountry(country);
            return normalized.Length > 0 && !DomesticNames.Contains(normalized);
        }

        /// <summary>
        /// Classifies a target race. An explicit country wins; when older
        /// imported races have no Course.Country, the UK/Ireland course
        /// catalogue is used as a conservative fallback. Unknown tracks are
        /// not treated as domestic.
        /// </summary>
        public static bool IsUkOrIrelandRace(string? country, string? courseName)
        {
            if (!string.IsNullOrWhiteSpace(country))
            {
                return IsUkOrIreland(country);
            }

            return CourseLocationCatalog.TryMatch(courseName, out _);
        }
    }
}
