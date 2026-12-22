using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;

namespace HorseRacingML.Services
{
    public static class DayReportRaceService
    {
        /// <summary>
        /// Re-scores one race with the currently active model using the feature
        /// values already captured on the Day Report race, without re-opening
        /// Betfair. Use Reparse live odds first when the market prices changed.
        /// </summary>
        public static bool RecalculateAiOdds(
            RaceDayReport race,
            HyperparameterTrainer trainer,
            out string? warning)
        {
            warning = null;
            if (race is null)
            {
                warning = "Race was not found.";
                return false;
            }

            if (race.Runners is null || race.Runners.Count == 0)
            {
                warning = "AI odds were not recalculated: race has no runners.";
                ClearAiOdds(race);
                return false;
            }

            if (BetfairMarketScraper.IsUnitedStatesRace(race))
            {
                warning = "AI probabilities skipped for United States race.";
                ClearAiOdds(race);
                return false;
            }

            if (race.Runners.Any(runner =>
                    runner is null ||
                    !runner.HasPreparedFeatures ||
                    runner.FeatureValues is null ||
                    runner.FeatureValues.Count == 0))
            {
                warning = "AI odds were not recalculated: no prepared features were stored for one or more runners. Use Reparse live odds to fetch and score it.";
                ClearAiOdds(race);
                return false;
            }

            string weightPath;
            try
            {
                weightPath = ModelArtifactStore.ResolveActivePath(trainer.ModelDirectory)
                    ?? Path.Combine(trainer.ModelDirectory, ModelArtifactStore.LegacyFileName);
            }
            catch (InvalidOperationException ex)
            {
                warning = $"AI odds were not recalculated: {ex.Message}";
                ClearAiOdds(race);
                return false;
            }

            var calculator = new AIOddsCalculator(weightPath);
            if (calculator.HasTrainedModel)
            {
                var activeSchemaHash = calculator.FeatureSchemaHash;
                if (string.IsNullOrWhiteSpace(race.ModelFeatureSchemaHash) ||
                    string.IsNullOrWhiteSpace(activeSchemaHash) ||
                    !string.Equals(
                        race.ModelFeatureSchemaHash,
                        activeSchemaHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    warning = "AI odds were not recalculated: the stored features were prepared for a different model schema. Use Reparse live odds to rebuild the features with the active model.";
                    ClearAiOdds(race);
                    return false;
                }
            }

            var flows = race.Runners
                .Select(runner => new RunnerFlow
                {
                    MarketId = race.MarketId,
                    SelectionId = runner.SelectionId,
                    ClothNumber = runner.ClothNumber,
                    Draw = runner.Draw,
                    HorseName = runner.HorseName,
                    JockeyName = runner.JockeyName,
                    BackPrice1 = runner.MarketDecimalOdds,
                    LayPrice1 = runner.LayDecimalOdds,
                    FeatureValues = new Dictionary<string, object?>(
                        runner.FeatureValues,
                        StringComparer.OrdinalIgnoreCase),
                    HasPreparedFeatures = runner.HasPreparedFeatures
                })
                .ToList();

            double[] raceProbabilities = Array.Empty<double>();
            bool hasRaceProbabilities = calculator.TryCalculateRaceOdds(flows, out raceProbabilities)
                || calculator.TryCalculateBinaryRaceOdds(flows, out raceProbabilities);

            if (calculator.IsRaceSoftmax && !hasRaceProbabilities)
            {
                warning = "AI probabilities unavailable: race-softmax model could not score the complete field.";
                ClearAiOdds(race);
                return false;
            }

            for (int i = 0; i < flows.Count; i++)
            {
                double probability;
                if (hasRaceProbabilities)
                {
                    probability = i < raceProbabilities.Length ? raceProbabilities[i] : 0d;
                }
                else
                {
                    probability = calculator.CalculateOdds(flows[i]);
                }

                flows[i].AiOdds = double.IsFinite(probability) && probability > 0d && probability <= 1d
                    ? probability
                    : null;
            }

            if (!BetfairMarketScraper.NormalizeAiOdds(flows))
            {
                warning = "AI probabilities unavailable: model output was missing, degenerate, or too uniform to rank.";
                ClearAiOdds(race);
                return false;
            }

            for (int i = 0; i < race.Runners.Count; i++)
            {
                var probability = flows[i].AiOdds;
                if (probability.HasValue && double.IsFinite(probability.Value) && probability.Value > 0d)
                {
                    race.Runners[i].AiProbability = probability.Value;
                    race.Runners[i].AiDecimalOdds = BettingMath.CalculateAiDecimalOdds(probability.Value);
                }
                else
                {
                    race.Runners[i].AiProbability = null;
                    race.Runners[i].AiDecimalOdds = null;
                }
            }

            race.AiWarning = null;
            return true;
        }

        private static void ClearAiOdds(RaceDayReport race)
        {
            foreach (var runner in race.Runners ?? new List<RunnerDayReport>())
            {
                if (runner is null)
                {
                    continue;
                }

                runner.AiProbability = null;
                runner.AiDecimalOdds = null;
            }
        }
    }
}
