using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HorseRacingML.Models;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Resolves synthetic, non-cross-century horse identities from cleaned
    /// pre-1988 OCR runner names. A name alone is never treated as identity:
    /// dated appearances are linked only when conservative temporal, owner and
    /// age constraints agree. Identities remain purely historical and are not
    /// linked to modern Horse rows by name.
    /// </summary>
    public static class Pre1988HorseIdentityResolver
    {
        private const int MaxCareerYears = 12;
        private const int MaxOwnerMatchedGapYears = 6;
        private const int MaxAgeMatchedGapYears = 4;
        private const int MaxWeakSignalGapYears = 2;
        private const int MaxWeakSignalCareerYears = 6;

        private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

        public static List<Pre1988HistoricalHorseRecord> Resolve(IReadOnlyList<Pre1988CleanRaceRecord> races)
        {
            var identities = new List<Pre1988HistoricalHorseRecord>();
            var states = new List<IdentityState>();
            var byName = new Dictionary<string, List<IdentityState>>(StringComparer.OrdinalIgnoreCase);
            var undatedByKey = new Dictionary<string, IdentityState>(StringComparer.OrdinalIgnoreCase);

            if (races is null)
            {
                return identities;
            }

            var datedRaces = races
                .Where(race => race.MeetingDate.HasValue)
                .OrderBy(race => race.MeetingDate)
                .ThenBy(race => race.SourceYear)
                .ThenBy(race => race.MeetingName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(race => race.RaceTitle, StringComparer.OrdinalIgnoreCase)
                .ThenBy(race => race.OcrRaceCandidateId)
                .ToList();

            foreach (var race in datedRaces)
            {
                DateTime raceDate = race.MeetingDate!.Value.Date;
                foreach (var runner in race.Runners.OrderBy(runner => runner.SequenceNo))
                {
                    string normalized = runner.NormalizedHorseName?.Trim() ?? string.Empty;
                    if (normalized.Length < 2)
                    {
                        continue;
                    }

                    string? ownerKey = NormalizeOwnerKey(runner.OwnerName);
                    int? birthYear = EstimateBirthYear(raceDate.Year, runner.AgeYears);
                    IdentityState? best = null;
                    double bestScore = double.NegativeInfinity;

                    if (byName.TryGetValue(normalized, out var candidates))
                    {
                        foreach (var candidate in candidates)
                        {
                            if (!candidate.Dated ||
                                !IsCompatible(candidate, raceDate, ownerKey, birthYear, out double score))
                            {
                                continue;
                            }

                            if (score > bestScore ||
                                (Math.Abs(score - bestScore) < 1e-9 &&
                                 (best is null || candidate.Record.Ordinal < best.Record.Ordinal)))
                            {
                                best = candidate;
                                bestScore = score;
                            }
                        }
                    }

                    if (best is null)
                    {
                        best = CreateState(identities, states, byName, runner, normalized, raceDate, ownerKey, birthYear);
                    }
                    else
                    {
                        UpdateState(best, runner, raceDate, ownerKey, birthYear);
                    }

                    runner.HistoricalHorseOrdinal = best.Record.Ordinal;
                }
            }

            var undatedRaces = races
                .Where(race => !race.MeetingDate.HasValue)
                .OrderBy(race => race.SourceYear)
                .ThenBy(race => race.SourceIdentifier, StringComparer.OrdinalIgnoreCase)
                .ThenBy(race => race.OcrRaceCandidateId);

            foreach (var race in undatedRaces)
            {
                foreach (var runner in race.Runners.OrderBy(runner => runner.SequenceNo))
                {
                    string normalized = runner.NormalizedHorseName?.Trim() ?? string.Empty;
                    if (normalized.Length < 2)
                    {
                        continue;
                    }

                    string? ownerKey = NormalizeOwnerKey(runner.OwnerName);
                    string undatedKey = string.Join(
                        "|",
                        normalized,
                        race.SourceYear?.ToString() ?? "unknown",
                        race.SourceIdentifier ?? string.Empty,
                        ownerKey ?? "unknown-owner");
                    if (!undatedByKey.TryGetValue(undatedKey, out var state))
                    {
                        state = CreateState(
                            identities,
                            states,
                            byName,
                            runner,
                            normalized,
                            raceDate: null,
                            ownerKey,
                            birthYear: null,
                            dated: false);
                        undatedByKey[undatedKey] = state;
                    }
                    else
                    {
                        UpdateState(state, runner, raceDate: null, ownerKey, birthYear: null);
                    }

                    runner.HistoricalHorseOrdinal = state.Record.Ordinal;
                }
            }

            foreach (var state in states)
            {
                state.Record.IdentityKey = ComputeIdentityKey(state);
            }

            return identities;
        }

        private static bool IsCompatible(
            IdentityState state,
            DateTime raceDate,
            string? ownerKey,
            int? birthYear,
            out double score)
        {
            score = double.NegativeInfinity;
            if (!state.Record.FirstRaceDate.HasValue || !state.Record.LastRaceDate.HasValue)
            {
                return false;
            }

            DateTime firstDate = state.Record.FirstRaceDate.Value;
            DateTime lastDate = state.Record.LastRaceDate.Value;
            if (raceDate < firstDate)
            {
                return false;
            }

            double careerYears = (raceDate - firstDate).TotalDays / 365.25;
            if (careerYears > MaxCareerYears)
            {
                return false;
            }

            double gapDays = (raceDate - lastDate).TotalDays;
            if (gapDays < -1)
            {
                return false;
            }

            double gapYears = Math.Max(0, gapDays) / 365.25;
            bool hasOwner = ownerKey is not null;
            bool stateHasOwner = state.Owners.Count > 0;
            bool ownerMatch = false;
            if (hasOwner && stateHasOwner)
            {
                if (!state.Owners.Contains(ownerKey!))
                {
                    return false;
                }

                ownerMatch = true;
            }

            bool hasBirth = birthYear.HasValue;
            bool stateHasBirth = state.Record.BirthYearEstimate.HasValue;
            bool birthMatch = false;
            if (hasBirth && stateHasBirth)
            {
                if (Math.Abs(birthYear!.Value - state.Record.BirthYearEstimate!.Value) > 1)
                {
                    return false;
                }

                birthMatch = true;
            }

            if (ownerMatch)
            {
                if (gapYears > MaxOwnerMatchedGapYears)
                {
                    return false;
                }

                score = 10 + (birthMatch ? 3 : 0) + Math.Max(0, 2 - gapYears);
                return true;
            }

            if (hasOwner && stateHasOwner)
            {
                return false;
            }

            if (!hasOwner && !stateHasOwner)
            {
                if (hasBirth && stateHasBirth)
                {
                    if (gapYears > MaxAgeMatchedGapYears)
                    {
                        return false;
                    }

                    score = 5 + Math.Max(0, 2 - gapYears);
                    return true;
                }

                if (gapYears <= MaxWeakSignalGapYears && careerYears <= MaxWeakSignalCareerYears)
                {
                    score = 1 + Math.Max(0, 1 - gapYears);
                    return true;
                }

                return false;
            }

            // One side has an owner and the other does not. Allow a link only
            // across a short gap so the owner can be carried forward.
            if (gapYears <= MaxWeakSignalGapYears)
            {
                score = 2 + (birthMatch ? 2 : 0) + Math.Max(0, 1 - gapYears);
                return true;
            }

            return false;
        }

        private static IdentityState CreateState(
            List<Pre1988HistoricalHorseRecord> identities,
            List<IdentityState> states,
            Dictionary<string, List<IdentityState>> byName,
            Pre1988CleanRunnerRecord runner,
            string normalized,
            DateTime? raceDate,
            string? ownerKey,
            int? birthYear,
            bool dated = true)
        {
            var record = new Pre1988HistoricalHorseRecord
            {
                Ordinal = identities.Count + 1,
                HorseName = runner.HorseName,
                NormalizedHorseName = normalized,
                PrimaryOwnerName = runner.OwnerName,
                FirstRaceDate = raceDate,
                LastRaceDate = raceDate,
                BirthYearEstimate = birthYear,
                RaceCount = 0,
                WinCount = 0
            };
            identities.Add(record);
            var state = new IdentityState(record, dated, ownerKey);
            states.Add(state);
            if (!byName.TryGetValue(normalized, out var list))
            {
                list = new List<IdentityState>();
                byName[normalized] = list;
            }

            list.Add(state);
            UpdateState(state, runner, raceDate, ownerKey, birthYear);
            return state;
        }

        private static void UpdateState(
            IdentityState state,
            Pre1988CleanRunnerRecord runner,
            DateTime? raceDate,
            string? ownerKey,
            int? birthYear)
        {
            state.Record.RaceCount++;
            if (runner.FinishPosition == 1)
            {
                state.Record.WinCount++;
            }

            if (ownerKey is not null)
            {
                state.Owners.Add(ownerKey);
                if (string.IsNullOrWhiteSpace(state.Record.PrimaryOwnerName))
                {
                    state.Record.PrimaryOwnerName = runner.OwnerName;
                }
            }

            if (birthYear.HasValue && !state.Record.BirthYearEstimate.HasValue)
            {
                state.Record.BirthYearEstimate = birthYear;
            }

            if (raceDate.HasValue)
            {
                if (!state.Record.FirstRaceDate.HasValue || raceDate.Value < state.Record.FirstRaceDate.Value)
                {
                    state.Record.FirstRaceDate = raceDate;
                }

                if (!state.Record.LastRaceDate.HasValue || raceDate.Value > state.Record.LastRaceDate.Value)
                {
                    state.Record.LastRaceDate = raceDate;
                }
            }
        }

        private static int? EstimateBirthYear(int raceYear, int? ageYears)
            => ageYears is >= 2 and <= 20 ? raceYear - ageYears.Value : null;

        private static string? NormalizeOwnerKey(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string normalized = WhitespaceRegex.Replace(value.Trim().ToLowerInvariant(), " ");
            return normalized.Length == 0 ? null : normalized;
        }

        private static string ComputeIdentityKey(IdentityState state)
        {
            string payload = string.Join(
                "|",
                "pre1988",
                state.Record.NormalizedHorseName,
                state.Record.PrimaryOwnerName?.Trim().ToLowerInvariant() ?? string.Empty,
                state.Record.FirstRaceDate?.ToString("yyyy-MM-dd") ?? "undated",
                state.Record.BirthYearEstimate?.ToString() ?? "unknown-birth",
                state.Record.Ordinal);
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        private sealed class IdentityState
        {
            public IdentityState(Pre1988HistoricalHorseRecord record, bool dated, string? ownerKey)
            {
                Record = record;
                Dated = dated;
                if (ownerKey is not null)
                {
                    Owners.Add(ownerKey);
                }
            }

            public Pre1988HistoricalHorseRecord Record { get; }
            public bool Dated { get; }
            public HashSet<string> Owners { get; } = new(StringComparer.OrdinalIgnoreCase);
        }
    }
}
