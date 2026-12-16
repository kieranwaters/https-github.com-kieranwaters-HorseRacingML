using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Services;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Normalised overseas past-performance entry. Imported race class and
    /// official rating are deliberately not exposed to the model because they
    /// are not comparable across jurisdictions.
    /// </summary>
    internal sealed class OverseasFormEntry
    {
        public DateTime RaceDate { get; init; }
        public string Country { get; init; } = string.Empty;
        public string? CourseName { get; init; }
        public string? RaceType { get; init; }
        public string? Surface { get; init; }
        public string? Going { get; init; }
        public int? DistanceYards { get; init; }
        public int? FinishPos { get; init; }
        public int? RunnerCount { get; init; }
        public string? OutcomeCode { get; init; }

        public bool IsNonRunner =>
            string.Equals(OutcomeCode, "NR", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(OutcomeCode, "WD", StringComparison.OrdinalIgnoreCase);

        public bool Completed => FinishPos is > 0;
        public bool Won => FinishPos == 1;

        public float NormFinish
        {
            get
            {
                if (FinishPos is not > 0)
                {
                    return OverseasFormFeatureBuilder.NeutralNormPosition;
                }

                if (FinishPos.Value == 1)
                {
                    return 1f;
                }

                if (RunnerCount is > 1 && FinishPos.Value <= RunnerCount.Value)
                {
                    return (RunnerCount.Value - FinishPos.Value) / (float)(RunnerCount.Value - 1);
                }

                return OverseasFormFeatureBuilder.NeutralNormPosition;
            }
        }
    }

    internal static class OverseasFormFeatureBuilder
    {
        public const float NeutralNormPosition = 0.5f;
        private const float PlacedPriorWeight = 2f;
        private const float PlacedPriorStarts = 8f;

        public static void AddFeatures(
            Dictionary<string, object?> row,
            IReadOnlyList<OverseasFormEntry>? history,
            DateTime raceDate,
            string? targetSurface,
            int? targetGoingOrdinal,
            string? targetDistanceBucket,
            string? targetRaceType,
            bool targetIsUkOrIrish,
            float winRateAlpha,
            float winRateBeta)
        {
            if (row is null) throw new ArgumentNullException(nameof(row));

            var normalizedSurface = FeatureText.NormalizeSurface(targetSurface);
            var normalizedRaceType = FeatureText.DeriveRaceType(targetRaceType, null, normalizedSurface);
            var eligible = new List<OverseasFormEntry>();
            if (targetIsUkOrIrish && history is not null)
            {
                eligible = history
                    .Where(entry =>
                        entry is not null &&
                        !entry.IsNonRunner &&
                        RacingJurisdiction.IsOverseas(entry.Country) &&
                        entry.RaceDate.Date < raceDate.Date)
                    .OrderBy(entry => entry.RaceDate.Date)
                    .ToList();
            }

            if (eligible.Count == 0)
            {
                WriteNeutral(row, winRateAlpha, winRateBeta);
                return;
            }

            int starts = eligible.Count;
            int completed = eligible.Count(entry => entry.Completed);
            int wins = eligible.Count(entry => entry.Won);
            int placed = eligible.Count(entry =>
                entry.Completed &&
                entry.FinishPos.HasValue &&
                entry.FinishPos.Value <= 3 &&
                (!entry.RunnerCount.HasValue ||
                 entry.RunnerCount.Value <= 0 ||
                 entry.FinishPos.Value <= entry.RunnerCount.Value));

            var completedEntries = eligible.Where(entry => entry.Completed).ToList();
            float avgNorm = completedEntries.Count > 0
                ? completedEntries.Average(entry => entry.NormFinish)
                : NeutralNormPosition;
            var lastCompleted = completedEntries.LastOrDefault();
            float lastNorm = lastCompleted is not null
                ? lastCompleted.NormFinish
                : NeutralNormPosition;
            float daysSinceLast = (float)Math.Max(0d, (raceDate.Date - eligible[^1].RaceDate.Date).TotalDays);

            var last3 = eligible.Skip(Math.Max(0, starts - 3)).ToList();
            var last5 = eligible.Skip(Math.Max(0, starts - 5)).ToList();

            row["OverseasHasHistory"] = true;
            row["OverseasStarts"] = starts;
            row["OverseasCompletedStarts"] = completed;
            row["OverseasWins"] = wins;
            row["OverseasWinRate"] = Smoothed(wins, starts, winRateAlpha, winRateBeta);
            row["OverseasPlacedRate"] =
                (placed + PlacedPriorWeight) / (starts + PlacedPriorStarts);
            row["OverseasAvgNormPos"] = avgNorm;
            row["OverseasLastNormPos"] = lastNorm;
            row["OverseasDaysSinceLastRun"] = daysSinceLast;
            row["OverseasWinRateLast3"] = Smoothed(last3.Count(entry => entry.Won), last3.Count, winRateAlpha, winRateBeta);
            row["OverseasAvgNormPosLast3"] = AverageCompletedNorm(last3);
            row["OverseasWinRateLast5"] = Smoothed(last5.Count(entry => entry.Won), last5.Count, winRateAlpha, winRateBeta);
            row["OverseasAvgNormPosLast5"] = AverageCompletedNorm(last5);

            var sameSurface = normalizedSurface == "unknown"
                ? new List<OverseasFormEntry>()
                : eligible.Where(entry =>
                    FeatureText.NormalizeSurface(entry.Surface) == normalizedSurface).ToList();
            row["OverseasSurfaceStarts"] = sameSurface.Count;
            row["OverseasSurfaceWinRate"] = Smoothed(
                sameSurface.Count(entry => entry.Won),
                sameSurface.Count,
                winRateAlpha,
                winRateBeta);

            var sameDistance = string.IsNullOrWhiteSpace(targetDistanceBucket)
                ? new List<OverseasFormEntry>()
                : eligible.Where(entry =>
                    entry.DistanceYards is > 0 &&
                    string.Equals(DistanceBucket(entry.DistanceYards.Value), targetDistanceBucket, StringComparison.Ordinal)).ToList();
            row["OverseasDistanceStarts"] = sameDistance.Count;
            row["OverseasDistanceWinRate"] = Smoothed(
                sameDistance.Count(entry => entry.Won),
                sameDistance.Count,
                winRateAlpha,
                winRateBeta);

            var similarGoing = targetGoingOrdinal.HasValue
                ? eligible.Where(entry =>
                {
                    var entryGoing = WeatherFeatureCalculator.GoingIndex(entry.Going);
                    return entryGoing.HasValue &&
                           Math.Abs(entryGoing.Value - targetGoingOrdinal.Value) <= 1;
                }).ToList()
                : new List<OverseasFormEntry>();
            row["OverseasSimilarGoingStarts"] = similarGoing.Count;
            row["OverseasSimilarGoingWinRate"] = Smoothed(
                similarGoing.Count(entry => entry.Won),
                similarGoing.Count,
                winRateAlpha,
                winRateBeta);

            var sameRaceType = normalizedRaceType == "unknown"
                ? new List<OverseasFormEntry>()
                : eligible.Where(entry =>
                    string.Equals(
                        FeatureText.DeriveRaceType(entry.RaceType, null, entry.Surface),
                        normalizedRaceType,
                        StringComparison.Ordinal)).ToList();
            row["OverseasRaceTypeStarts"] = sameRaceType.Count;
            row["OverseasRaceTypeWinRate"] = Smoothed(
                sameRaceType.Count(entry => entry.Won),
                sameRaceType.Count,
                winRateAlpha,
                winRateBeta);
        }

        private static void WriteNeutral(
            Dictionary<string, object?> row,
            float winRateAlpha,
            float winRateBeta)
        {
            float priorWinRate = Smoothed(0, 0, winRateAlpha, winRateBeta);
            row["OverseasHasHistory"] = false;
            row["OverseasStarts"] = 0;
            row["OverseasCompletedStarts"] = 0;
            row["OverseasWins"] = 0;
            row["OverseasWinRate"] = priorWinRate;
            row["OverseasPlacedRate"] = PlacedPriorWeight / PlacedPriorStarts;
            row["OverseasAvgNormPos"] = NeutralNormPosition;
            row["OverseasLastNormPos"] = NeutralNormPosition;
            row["OverseasDaysSinceLastRun"] = 0f;
            row["OverseasWinRateLast3"] = priorWinRate;
            row["OverseasAvgNormPosLast3"] = NeutralNormPosition;
            row["OverseasWinRateLast5"] = priorWinRate;
            row["OverseasAvgNormPosLast5"] = NeutralNormPosition;
            row["OverseasSurfaceStarts"] = 0;
            row["OverseasSurfaceWinRate"] = priorWinRate;
            row["OverseasDistanceStarts"] = 0;
            row["OverseasDistanceWinRate"] = priorWinRate;
            row["OverseasSimilarGoingStarts"] = 0;
            row["OverseasSimilarGoingWinRate"] = priorWinRate;
            row["OverseasRaceTypeStarts"] = 0;
            row["OverseasRaceTypeWinRate"] = priorWinRate;
        }

        private static float Smoothed(int wins, int starts, float alpha, float beta)
            => (wins + alpha) / (starts + beta);

        private static float AverageCompletedNorm(IReadOnlyList<OverseasFormEntry> entries)
        {
            var completed = entries.Where(entry => entry.Completed).ToList();
            return completed.Count > 0
                ? completed.Average(entry => entry.NormFinish)
                : NeutralNormPosition;
        }

        private static string DistanceBucket(int yards)
            => yards < 1760 ? "Sprint" : yards < 2640 ? "Middle" : "Long";
    }
}
