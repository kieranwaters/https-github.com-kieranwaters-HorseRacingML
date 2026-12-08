using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Persists a FeatureBlockDevSweep report as one MLParameters row per seed
    /// and candidate. The rows share an ExperimentKey so the three seeds of a
    /// baseline or ablation can be selected and compared as a group.
    /// </summary>
    public static class FeatureBlockReportStore
    {
        public static int Store(
            RacingRepository repository,
            MLParameter template,
            FeatureBlockDevSweep.Report report,
            Guid experimentKey,
            Action<string>? log = null)
        {
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            if (report is null) throw new ArgumentNullException(nameof(report));

            var rows = BuildParameters(template, report, experimentKey).ToList();
            int inserted = repository.ReplaceMLParameterExperiment(experimentKey, rows);

            log?.Invoke(
                $"[store] experiment {experimentKey}: wrote {inserted} row(s) from " +
                $"{report.Candidates.Count} candidate(s), seeds [{string.Join(",", report.Seeds)}]");
            foreach (var row in rows)
            {
                log?.Invoke(
                    $"[store] {row.SelectedOn} seed {row.Seed}: race LL {row.DevRaceLogLoss:F6}, " +
                    $"top1 {row.DevAccuracy:P2}, top3 {row.DevTop3Accuracy:P2}, " +
                    $"keys {row.FeatureKeyCount}, dims {row.FeatureCount}, id {row.Id}");
            }

            return inserted;
        }

        public static IEnumerable<MLParameter> BuildParameters(
            MLParameter template,
            FeatureBlockDevSweep.Report report,
            Guid experimentKey)
        {
            if (template is null) throw new ArgumentNullException(nameof(template));
            if (report is null) throw new ArgumentNullException(nameof(report));
            if (experimentKey == Guid.Empty)
            {
                throw new ArgumentException("An experiment key is required.", nameof(experimentKey));
            }

            foreach (var candidate in report.Candidates)
            {
                bool baseline = string.Equals(
                    candidate.Block,
                    "Baseline",
                    StringComparison.OrdinalIgnoreCase);
                int seed = candidate.Seed > 0
                    ? candidate.Seed
                    : report.Seed ?? template.Seed ?? 42;

                yield return new MLParameter
                {
                    RunDate = DateTime.UtcNow,
                    EarliestTrainingDate = template.EarliestTrainingDate,
                    Units = template.Units,
                    Dropout = template.Dropout,
                    Layers = template.Layers,
                    LearningRate = template.LearningRate,
                    Epochs = template.Epochs,
                    BatchSize = template.BatchSize,
                    Folds = 1,
                    Objective = template.Objective ?? "RaceSoftmax",
                    Seed = seed,
                    BestEpoch = candidate.BestEpoch,
                    MarketOffsetScale = template.MarketOffsetScale,
                    MarketOffsetMode = template.MarketOffsetMode ?? "LogProb",
                    MarketBlind = template.MarketBlind ?? false,
                    NormalizationMode = "PerRaceSoftmax",
                    FeatureBlocks = report.ActiveBlocks,
                    RaceBatchSize = template.RaceBatchSize ?? 64,
                    TrainingStartDate = template.TrainingStartDate,
                    TrainingEndDate = report.DevStart.AddDays(-1),
                    DevStartDate = report.DevStart,
                    DevEndDate = report.DevEnd,
                    TrainingRaceCount = report.TrainRaces,
                    DevRaceCount = report.DevRaces,
                    TrainingRowCount = report.TrainRows,
                    DevRowCount = candidate.RunnerCount,
                    DevAccuracy = candidate.DevTop1Accuracy,
                    DevLoss = candidate.DevRunnerLogLoss,
                    DevBrier = candidate.DevBrier,
                    DevRaceLogLoss = candidate.DevRaceLogLoss,
                    DevTop3Accuracy = candidate.DevTop3Accuracy,
                    DevTemperature = candidate.Temperature,
                    WinRateAlpha = template.WinRateAlpha,
                    WinRateBeta = template.WinRateBeta,
                    SelectedOn = baseline ? "Baseline" : "Ablation",
                    ExperimentKey = experimentKey,
                    DroppedFeatures = baseline
                        ? report.BaselineDropFeatures
                        : candidate.DroppedFeatures.Count == 0
                            ? null
                            : string.Join(",", candidate.DroppedFeatures),
                    FeatureKeyCount = candidate.FeatureKeyCount,
                    FeatureCount = candidate.FeatureCount,
                    EnsembleSize = 1,
                    IsActive = false
                };
            }
        }
    }
}
