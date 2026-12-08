using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Canonical text values used by both the historical feature builder and the
    /// live scraper. Keeping these in one place prevents values such as
    /// "Allweather" and "All Weather" from occupying different one-hot slots.
    /// </summary>
    internal static class FeatureText
    {
        private static readonly Regex Whitespace = new("\\s+", RegexOptions.Compiled);
        private static readonly Regex NonAlphanumeric = new("[^a-z0-9]+", RegexOptions.Compiled);
        private static readonly Regex Bracketed = new("\\s*\\([^\\)]*\\)|\\s*\\[[^\\]]*\\]", RegexOptions.Compiled);
        private static readonly Regex TrailingPunctuation = new("[)\\]\\s]+$", RegexOptions.Compiled);
        private static readonly Regex Digit = new("[0-9]", RegexOptions.Compiled);
        private static readonly Regex GoingDashSeparator = new(@"\s*-\s*", RegexOptions.Compiled);
        private static readonly Regex AgeRangePattern = new(
            @"^(?<min>\d{1,2})\s*(?:yo|yrs?|years?)?\s*(?:-|to)\s*(?<max>\d{1,2})\s*(?:yo|yrs?|years?)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AgePlusPattern = new(
            @"^(?<age>\d{1,2})\s*(?:yo|yrs?|years?)\s*\+$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AgeBarePattern = new(
            @"^(?<age>\d{1,2})\s*(?:yo|yrs?|years?)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex RaceClassPattern =
            new(@"\b(?:class|cl)\.?\s*([1-7])\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string NormalizeCategory(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "unknown";
            }

            var collapsed = Whitespace.Replace(value.Trim(), " ");
            return collapsed.ToLowerInvariant();
        }

        /// <summary>
        /// Key-aware canonicalisation for categorical feature text. The historical
        /// feature builder and the live path must agree on the category spelling,
        /// otherwise the same value occupies two one-hot slots or falls into the
        /// unknown bucket.
        /// </summary>
        public static string NormalizeFeatureString(string key, string? value)
        {
            if (key.Equals("Surface", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeSurface(value);
            }

            if (key.Equals("Going", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("LastGoingAtCourse", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeGoing(value);
            }

            if (key.Equals("AgeRestriction", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeAgeRestriction(value);
            }

            if (key.Equals("Headgear", StringComparison.OrdinalIgnoreCase))
            {
                return NormalizeHeadgear(value);
            }

            return NormalizeCategory(value);
        }

        /// <summary>
        /// Canonical age-condition text. In this dataset a bare age ("4yo") means
        /// that exact age, while a plus/plus word ("4yo+", "4YO plus") is an open
        /// condition for that age and older. The two must not be merged: the
        /// empirical runner-age distribution is 4.00 average for bare "4yo" and
        /// 6.27 for "4yo+". Ranges are stored as "4yo-6yo".
        /// </summary>
        public static string NormalizeAgeRestriction(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "unknown";
            }

            var normalized = NormalizeCategory(value)
                .Trim()
                .TrimEnd('.', ')', ']', ' ');
            normalized = Regex.Replace(normalized, @"\s+plus\b", "+", RegexOptions.IgnoreCase);
            normalized = Regex.Replace(normalized, @"\s+only\b", string.Empty, RegexOptions.IgnoreCase);
            normalized = Whitespace.Replace(normalized, " ").Trim();

            if (normalized.Length == 0 ||
                normalized is "unknown" or "any" or "open" or "all ages")
            {
                return "unknown";
            }

            var range = AgeRangePattern.Match(normalized);
            if (range.Success)
            {
                return $"{range.Groups["min"].Value}yo-{range.Groups["max"].Value}yo";
            }

            var plus = AgePlusPattern.Match(normalized);
            if (plus.Success)
            {
                return $"{plus.Groups["age"].Value}yo+";
            }

            var bare = AgeBarePattern.Match(normalized);
            if (bare.Success)
            {
                return $"{bare.Groups["age"].Value}yo";
            }

            return normalized;
        }

        /// <summary>
        /// Headgear is a comma-separated set. Sorting the components means
        /// "Tongue Strap, Blinkers" and "Blinkers, Tongue strap" share one
        /// category instead of creating two one-hot slots.
        /// </summary>
        public static string NormalizeHeadgear(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "unknown";
            }

            var parts = value
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(part => NormalizeCategory(part))
                .Where(part => part.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(part => part, StringComparer.Ordinal)
                .ToList();

            return parts.Count == 0 ? "unknown" : string.Join(", ", parts);
        }

        public static string NormalizeSurface(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "unknown";
            }

            var normalized = NormalizeCategory(value);
            if (normalized.Contains("all weather") ||
                normalized.Contains("allweather") ||
                normalized.Contains("all-weather") ||
                normalized == "aw" ||
                normalized.Contains("polytrack") ||
                normalized.Contains("tapeta") ||
                normalized.Contains("fibresand"))
            {
                return "allweather";
            }

            if (normalized.Contains("dirt"))
            {
                return "dirt";
            }

            if (normalized.Contains("turf"))
            {
                return "turf";
            }

            return normalized;
        }

        /// <summary>
        /// Normalises going descriptions. The scraper occasionally stores values
        /// with a trailing parenthesis ("Good)") or an entire result comment
        /// ("good race 2. 1340 1440 0840"); those should share the canonical
        /// going categories instead of creating new one-hot slots.
        /// </summary>
        public static string NormalizeGoing(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "unknown";
            }

            var normalized = NormalizeCategory(value);
            normalized = TrailingPunctuation.Replace(normalized, string.Empty).Trim();
            // Scraped variants such as "Good - Firm" mean the same as
            // "Good to Firm"; without this they become a separate unknown slot.
            normalized = GoingDashSeparator.Replace(normalized, " to ");
            if (normalized.Length == 0 || Digit.IsMatch(normalized))
            {
                return "unknown";
            }

            return normalized;
        }

        /// <summary>
        /// Canonical flat/jumps race type. Returns "unknown" when the value
        /// cannot be classified so the caller can try another source (title or
        /// surface).
        /// </summary>
        public static string NormalizeRaceType(string? value)
        {
            var normalized = NormalizeCategory(value);
            if (normalized == "unknown" || normalized.Length == 0)
            {
                return "unknown";
            }

            if (normalized.Contains("nh flat", StringComparison.Ordinal) ||
                normalized.Contains("national hunt flat", StringComparison.Ordinal) ||
                normalized.Contains("bumper", StringComparison.Ordinal) ||
                normalized.Contains("flat race", StringComparison.Ordinal))
            {
                return "nh flat";
            }

            if (normalized.Contains("hurdle", StringComparison.Ordinal))
            {
                return "hurdle";
            }

            if (normalized.Contains("chase", StringComparison.Ordinal))
            {
                return "chase";
            }

            if (normalized.Contains("flat", StringComparison.Ordinal))
            {
                return "flat";
            }

            return "unknown";
        }

        /// <summary>
        /// The Race.RaceType column is empty for most imported results, so the
        /// model previously received a dead one-hot. Derive a usable type from
        /// the stored value, the race title, or the surface (all-weather and
        /// unlabelled turf races default to Flat, matching the simulator
        /// breakdown).
        /// </summary>
        public static string DeriveRaceType(string? storedRaceType, string? title, string? surface)
        {
            var stored = NormalizeRaceType(storedRaceType);
            if (!string.Equals(stored, "unknown", StringComparison.Ordinal))
            {
                return stored;
            }

            var fromTitle = NormalizeRaceType(title);
            if (!string.Equals(fromTitle, "unknown", StringComparison.Ordinal))
            {
                return fromTitle;
            }

            var normalizedSurface = NormalizeSurface(surface);
            if (string.Equals(normalizedSurface, "allweather", StringComparison.Ordinal) ||
                !string.Equals(normalizedSurface, "unknown", StringComparison.Ordinal))
            {
                return "flat";
            }

            return "unknown";
        }

        /// <summary>
        /// Extracts "Class 3"/"Cl 4" from a race title. Grade races are left
        /// untouched because the Grade-to-Class mapping is not one-to-one.
        /// </summary>
        public static byte? TryParseRaceClass(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var match = RaceClassPattern.Match(title);
            if (match.Success &&
                byte.TryParse(match.Groups[1].Value, out var value) &&
                value is >= 1 and <= 7)
            {
                return value;
            }

            return null;
        }

        public static string NormalizeHorseName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var withoutBracketed = Bracketed.Replace(value, " ");
            var normalized = NonAlphanumeric.Replace(withoutBracketed.Trim().ToLowerInvariant(), " ");
            return Whitespace.Replace(normalized, " ").Trim();
        }
    }
}
