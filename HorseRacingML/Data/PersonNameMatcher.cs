using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Normalised representation of a trainer/jockey name. Historical result
    /// feeds often store "P Neville" while the BHA racecard feed stores
    /// "Patrick Neville"; matching both forms prevents duplicate person rows
    /// and keeps live trainer/jockey features aligned with the history.
    /// </summary>
    internal readonly record struct PersonNameTokens(
        string Key,
        string[] Tokens,
        string Surname,
        char[] Initials);

    internal sealed record PersonCandidate(short Id, string Name, PersonNameTokens Parsed);

    internal static class PersonNameMatcher
    {
        private static readonly HashSet<string> Honorifics = new(StringComparer.OrdinalIgnoreCase)
        {
            "mr", "mrs", "ms", "miss", "dr"
        };

        public static PersonNameTokens Parse(string? value)
        {
            string normalized = Normalize(value);
            if (normalized.Length == 0)
            {
                return new PersonNameTokens(
                    string.Empty,
                    Array.Empty<string>(),
                    string.Empty,
                    Array.Empty<char>());
            }

            var allTokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int start = 0;
            while (start < allTokens.Length - 1 && Honorifics.Contains(allTokens[start]))
            {
                start++;
            }

            var tokens = allTokens[start..];
            if (tokens.Length == 0)
            {
                return new PersonNameTokens(
                    string.Empty,
                    Array.Empty<string>(),
                    string.Empty,
                    Array.Empty<char>());
            }

            string surname = tokens[^1];
            var initials = new char[Math.Max(0, tokens.Length - 1)];
            for (int i = 0; i < initials.Length; i++)
            {
                initials[i] = tokens[i][0];
            }

            return new PersonNameTokens(
                string.Join(' ', tokens),
                tokens,
                surname,
                initials);
        }

        public static bool AreCompatible(PersonNameTokens left, PersonNameTokens right)
        {
            if (left.Tokens.Length < 2 || right.Tokens.Length < 2)
            {
                return false;
            }

            if (!string.Equals(left.Surname, right.Surname, StringComparison.Ordinal))
            {
                return false;
            }

            int initialCount = Math.Min(left.Initials.Length, right.Initials.Length);
            if (initialCount == 0)
            {
                return false;
            }

            // Compare first/middle initials; one side may omit a middle name.
            for (int i = 0; i < initialCount; i++)
            {
                if (left.Initials[i] != right.Initials[i])
                {
                    return false;
                }
            }

            string leftFirst = left.Tokens[0];
            string rightFirst = right.Tokens[0];
            if (string.Equals(leftFirst, rightFirst, StringComparison.Ordinal))
            {
                return true;
            }

            if (leftFirst.Length == 1 || rightFirst.Length == 1)
            {
                return leftFirst[0] == rightFirst[0];
            }

            // Allow short-name variants such as Susan/Sue or David/Dave while
            // rejecting different names that only share one initial.
            return CommonPrefixLength(leftFirst, rightFirst) >= 2;
        }

        /// <summary>
        /// Selects an existing person id for a racecard name. Candidates with
        /// recent result history are preferred over stale duplicate rows that
        /// may share the full name but have not appeared for years.
        /// </summary>
        public static short? Resolve(
            PersonNameTokens input,
            IReadOnlyList<PersonCandidate> candidates,
            IReadOnlySet<short> activeIds)
        {
            if (input.Tokens.Length == 0 || candidates.Count == 0)
            {
                return null;
            }

            var compatible = new List<PersonCandidate>();
            foreach (var candidate in candidates)
            {
                if (string.Equals(candidate.Parsed.Key, input.Key, StringComparison.Ordinal) ||
                    AreCompatible(input, candidate.Parsed))
                {
                    compatible.Add(candidate);
                }
            }

            if (compatible.Count == 0)
            {
                return null;
            }

            var active = new List<PersonCandidate>();
            foreach (var candidate in compatible)
            {
                if (activeIds.Contains(candidate.Id))
                {
                    active.Add(candidate);
                }
            }

            if (active.Count == 1)
            {
                return active[0].Id;
            }

            if (active.Count > 1)
            {
                var exactActive = active
                    .Where(candidate => string.Equals(candidate.Parsed.Key, input.Key, StringComparison.Ordinal))
                    .ToList();
                if (exactActive.Count == 1)
                {
                    return exactActive[0].Id;
                }
                if (exactActive.Count > 1)
                {
                    return exactActive.OrderBy(candidate => candidate.Id).First().Id;
                }

                var sameFirstName = active
                    .Where(candidate => candidate.Parsed.Tokens.Length > 0 &&
                                        string.Equals(candidate.Parsed.Tokens[0], input.Tokens[0], StringComparison.Ordinal))
                    .ToList();
                if (sameFirstName.Count == 1)
                {
                    return sameFirstName[0].Id;
                }

                // Multiple active people fit the name: do not guess.
                return null;
            }

            // No recent history: preserve exact-name matching and only use a
            // unique compatible alias to avoid creating an obvious duplicate.
            var exact = compatible
                .Where(candidate => string.Equals(candidate.Parsed.Key, input.Key, StringComparison.Ordinal))
                .ToList();
            if (exact.Count > 0)
            {
                return exact.OrderBy(candidate => candidate.Id).First().Id;
            }

            return compatible.Count == 1 ? compatible[0].Id : null;
        }

        private static string Normalize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            bool lastWasSpace = true;
            foreach (char raw in value.Trim().ToLowerInvariant())
            {
                char c = raw;
                if (c == '\'' || c == '\u2019' || c == '-' || c == '`')
                {
                    // Apostrophes and hyphens join name parts (O'Dwyer,
                    // Smyth-Osbourne) instead of splitting the surname.
                    continue;
                }

                if (char.IsLetterOrDigit(c))
                {
                    builder.Append(c);
                    lastWasSpace = false;
                }
                else if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
            }

            return builder.ToString().Trim();
        }

        private static int CommonPrefixLength(string left, string right)
        {
            int count = Math.Min(left.Length, right.Length);
            int index = 0;
            while (index < count && left[index] == right[index])
            {
                index++;
            }

            return index;
        }
    }
}
