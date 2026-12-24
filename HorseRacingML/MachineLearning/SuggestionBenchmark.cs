using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Shared-dataset dev-only benchmark for the follow-up experiments:
    /// pairwise/smooth-max/place auxiliary losses and candidate feature blocks
    /// (including the re-enabled market-movement detail block). The encoded
    /// dataset is built once so every candidate is judged on the same rows.
    /// Nothing is persisted or activated.
    /// </summary>
    public static class SuggestionBenchmark
    {
        public sealed class CandidateReport
        {
            public string Name { get; init; } = string.Empty;
            public string Group { get; init; } = string.Empty;
            public int FeatureKeyCount { get; init; }
            public int FeatureCount { get; init; }
            public double DevRaceLogLoss { get; init; }
            public double DevTop1Accuracy { get; init; }
            public double DevTop3Accuracy { get; init; }
            public double DevRunnerLogLoss { get; init; }
            public double DevBrier { get; init; }
            public int? BestEpoch { get; init; }
            public double Temperature { get; init; }
            public double MarketOffsetScale { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
            public int TrainRaces { get; init; }
        }

        public sealed class Report
        {
            public int TemplateParameterId { get; init; }
            public int Seed { get; init; }
            public DateTime TrainingStart { get; init; }
            public DateTime DevStart { get; init; }
            public DateTime DevEnd { get; init; }
            public int TrainRaces { get; init; }
            public int DevRaces { get; init; }
            public int TrainRows { get; init; }
            public int DevRows { get; init; }
            public string ActiveBlocks { get; init; } = string.Empty;
            public int BaselineFeatureKeys { get; init; }
            public List<CandidateReport> Candidates { get; init; } = new();
        }

        private sealed class PlannedCandidate
        {
            public string Name { get; init; } = string.Empty;
            public string Group { get; init; } = string.Empty;
            public FeatureBlocks ExtraBlock { get; init; }
            public double? PairwiseWeight { get; init; }
            public double? SmoothMaxWeight { get; init; }
            public double? PlaceWeight { get; init; }
            public double? ClosingPriceDistillWeight { get; init; }
            public double? RecencyHalfLifeDays { get; init; }
            public DateTime? MinimumTrainDate { get; init; }
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            int seed,
            int? maxEpochs,
            Action<string>? log = null,
            Action<Report>? progress = null,
            IReadOnlyList<string>? candidateNames = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var trainingStart = template.TrainingStartDate
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
                ?? new DateTime(2017, 1, 1);
            var devStart = template.DevStartDate ?? trainingStart.AddYears(8);
            var devEnd = template.DevEndDate ?? devStart.AddYears(1);
            var trainIds = repository.GetRaceIdsBetweenDates(trainingStart, devStart.AddDays(-1));
            var devIds = repository.GetRaceIdsBetweenDates(devStart, devEnd);
            var trainSet = new HashSet<int>(trainIds);
            var devSet = new HashSet<int>(devIds);
            var allSet = new HashSet<int>(trainSet);
            allSet.UnionWith(devSet);

            var activeBlocks = FeatureBlockNames.Parse(
                template.FeatureBlocks,
                FeatureBlocks.Default);
            var requiredBlocks = activeBlocks
                | FeatureBlocks.MarketMovementDetail
                | FeatureBlocks.FormContext
                | FeatureBlocks.BeatenLengths
                | FeatureBlocks.WeatherBalance;

            var datasetConfig = new ConfigurationBuilder()
                .AddConfiguration(configuration)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(requiredBlocks)
                })
                .Build();
            var datasetTrainer = new HyperparameterTrainer(datasetConfig);
            bool requireMarketPrice =
                configuration.GetValue<bool?>("Training:RequirePreOffPrice") ?? true;
            log(
                $"[suggestions] loading blocks {FeatureBlockNames.Format(requiredBlocks)} once " +
                $"for {allSet.Count} races (train {trainSet.Count}, dev {devSet.Count})");
            var full = datasetTrainer.LoadEncodedTrainingDataset(
                includeRaceIds: allSet,
                includeIdentifiers: true,
                minimumRaceDate: null,
                requireMarketPrice: requireMarketPrice,
                metadataRaceIds: trainSet,
                marketBlind: false);
            int trainRows = full.TrainingRaces.Sum(race => race.Runners.Count);
            int devRows = full.ValidationRaces.Sum(race => race.Runners.Count);
            log($"[suggestions] features {full.FeatureCount}; rows train {trainRows}, dev {devRows}");

            var baselineKeys = full.FeatureKeys
                .Where(key => HyperparameterTrainer.IsFeatureEnabled(key, activeBlocks))
                .ToList();
            log($"[suggestions] active schema {FeatureBlockNames.Format(activeBlocks)}: {baselineKeys.Count} feature keys");

            var plan = new List<PlannedCandidate>
            {
                new() { Name = "Baseline", Group = "Baseline" },
                new()
                {
                    Name = "Pairwise0.02", Group = "RankingLoss",
                    PairwiseWeight = 0.02
                },
                new()
                {
                    Name = "Pairwise0.05", Group = "RankingLoss",
                    PairwiseWeight = 0.05
                },
                new()
                {
                    Name = "SmoothMax0.02", Group = "RankingLoss",
                    SmoothMaxWeight = 0.02
                },
                new()
                {
                    Name = "Place0.10", Group = "RankingLoss",
                    PlaceWeight = 0.10
                },
                new()
                {
                    Name = "ClosingDistill0.00", Group = "ClosingPriceDistill",
                    ClosingPriceDistillWeight = 0.00
                },
                new()
                {
                    Name = "ClosingDistill0.02", Group = "ClosingPriceDistill",
                    ClosingPriceDistillWeight = 0.02
                },
                new()
                {
                    Name = "ClosingDistill0.10", Group = "ClosingPriceDistill",
                    ClosingPriceDistillWeight = 0.10
                },
                new()
                {
                    Name = "ClosingDistill0.20", Group = "ClosingPriceDistill",
                    ClosingPriceDistillWeight = 0.20
                },
                new()
                {
                    Name = "BlockMarketMovementDetail", Group = "FeatureBlock",
                    ExtraBlock = FeatureBlocks.MarketMovementDetail
                },
                new()
                {
                    Name = "BlockFormContext", Group = "FeatureBlock",
                    ExtraBlock = FeatureBlocks.FormContext
                },
                new()
                {
                    Name = "BlockBeatenLengths", Group = "FeatureBlock",
                    ExtraBlock = FeatureBlocks.BeatenLengths
                },
                new()
                {
                    Name = "BlockWeatherBalance", Group = "FeatureBlock",
                    ExtraBlock = FeatureBlocks.WeatherBalance
                },
                new()
                {
                    Name = "Recency1095", Group = "TrainingWindow",
                    RecencyHalfLifeDays = 1095
                },
                new()
                {
                    Name = "Recent2022", Group = "TrainingWindow",
                    MinimumTrainDate = new DateTime(2022, 1, 1)
                }
            };

            if (candidateNames is { Count: > 0 })
            {
                var requested = new HashSet<string>(
                    candidateNames.Where(name => !string.IsNullOrWhiteSpace(name)),
                    StringComparer.OrdinalIgnoreCase);
                plan = plan.Where(candidate => requested.Contains(candidate.Name)).ToList();
            }

            var report = new Report
            {
                TemplateParameterId = template.Id,
                Seed = seed,
                TrainingStart = trainingStart,
                DevStart = devStart,
                DevEnd = devEnd,
                TrainRaces = trainSet.Count,
                DevRaces = devSet.Count,
                TrainRows = trainRows,
                DevRows = devRows,
                ActiveBlocks = FeatureBlockNames.Format(activeBlocks),
                BaselineFeatureKeys = baselineKeys.Count
            };
            var epochCap = maxEpochs ?? Math.Max(10, (template.BestEpoch ?? 0) + 5);

            foreach (var candidate in plan)
            {
                var candidateKeys = candidate.ExtraBlock == FeatureBlocks.None
                    ? baselineKeys
                    : full.FeatureKeys
                        .Where(key =>
                            baselineKeys.Contains(key, StringComparer.OrdinalIgnoreCase) ||
                            HyperparameterTrainer.IsFeatureEnabled(key, activeBlocks | candidate.ExtraBlock))
                        .ToList();
                var subset = FeatureBlockBenchmark.SubsetFeatures(
                    full,
                    candidateKeys,
                    allowSharedSource: true,
                    allowProjection: true);
                var candidateTrainSet = trainSet;
                if (candidate.MinimumTrainDate.HasValue)
                {
                    var recentIds = repository.GetRaceIdsBetweenDates(
                        candidate.MinimumTrainDate.Value,
                        devStart.AddDays(-1));
                    candidateTrainSet = new HashSet<int>(
                        recentIds.Where(trainSet.Contains));
                }
                var view = HyperparameterTrainer.SplitDataset(subset, candidateTrainSet, devSet);

                var overrides = new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(requiredBlocks)
                };
                if (candidate.RecencyHalfLifeDays.HasValue)
                {
                    overrides["Training:RecencyHalfLifeDays"] =
                        candidate.RecencyHalfLifeDays.Value.ToString(
                            System.Globalization.CultureInfo.InvariantCulture);
                }
                if (candidate.PairwiseWeight.HasValue)
                {
                    overrides["Training:PairwiseLossWeight"] =
                        candidate.PairwiseWeight.Value.ToString(
                            System.Globalization.CultureInfo.InvariantCulture);
                }
                if (candidate.SmoothMaxWeight.HasValue)
                {
                    overrides["Training:SmoothMaxLossWeight"] =
                        candidate.SmoothMaxWeight.Value.ToString(
                            System.Globalization.CultureInfo.InvariantCulture);
                }
                if (candidate.PlaceWeight.HasValue)
                {
                    overrides["Training:AuxiliaryPlaceLossWeight"] =
                        candidate.PlaceWeight.Value.ToString(
                            System.Globalization.CultureInfo.InvariantCulture);
                }
                if (candidate.ClosingPriceDistillWeight.HasValue)
                {
                    overrides["Training:ClosingPriceDistillWeight"] =
                        candidate.ClosingPriceDistillWeight.Value.ToString(
                            System.Globalization.CultureInfo.InvariantCulture);
                }

                var candidateConfig = new ConfigurationBuilder()
                    .AddConfiguration(configuration)
                    .AddInMemoryCollection(overrides)
                    .Build();
                var trainer = new HyperparameterTrainer(candidateConfig);
                var parameter = new MLParameter
                {
                    RunDate = DateTime.UtcNow,
                    Units = template.Units,
                    Layers = template.Layers,
                    Dropout = template.Dropout,
                    LearningRate = template.LearningRate,
                    Epochs = epochCap,
                    BatchSize = template.BatchSize,
                    Folds = 1,
                    Objective = "RaceSoftmax",
                    MarketOffsetMode = template.MarketOffsetMode ?? "LogProb",
                    MarketBlind = template.MarketBlind ?? false,
                    RaceBatchSize = template.RaceBatchSize ?? 64,
                    WinRateAlpha = template.WinRateAlpha,
                    WinRateBeta = template.WinRateBeta,
                    FeatureBlocks = FeatureBlockNames.Format(requiredBlocks),
                    NormalizationMode = "PerRaceSoftmax",
                    Seed = seed
                };

                log(
                    $"[suggestions] {candidate.Name}: {candidateKeys.Count} keys / " +
                    $"{subset.FeatureCount} dimensions, train races {candidateTrainSet.Count}; training");
                var result = trainer.Train(
                    parameter,
                    0,
                    1,
                    view,
                    persistWeights: false,
                    earlyStopOnValidation: true);
                var priced = ComputePricedMetrics(result);
                log(
                    $"[suggestions] {candidate.Name}: race LL {priced.RaceLogLoss:F6}, " +
                    $"top1 {priced.Top1Accuracy:P2}, top3 {priced.Top3Accuracy:P2}, " +
                    $"runner LL {priced.RunnerLogLoss:F6}, Brier {priced.Brier:F6}, " +
                    $"epoch {result.BestEpoch}, offset {result.MarketOffsetScale:F4}");
                report.Candidates.Add(new CandidateReport
                {
                    Name = candidate.Name,
                    Group = candidate.Group,
                    FeatureKeyCount = candidateKeys.Count,
                    FeatureCount = subset.FeatureCount,
                    DevRaceLogLoss = priced.RaceLogLoss,
                    DevTop1Accuracy = priced.Top1Accuracy,
                    DevTop3Accuracy = priced.Top3Accuracy,
                    DevRunnerLogLoss = priced.RunnerLogLoss,
                    DevBrier = priced.Brier,
                    BestEpoch = result.BestEpoch,
                    Temperature = result.ValidationTemperature,
                    MarketOffsetScale = result.MarketOffsetScale,
                    RaceCount = priced.RaceCount,
                    RunnerCount = priced.RunnerCount,
                    TrainRaces = candidateTrainSet.Count
                });
                progress?.Invoke(report);
            }

            return report;
        }

        private static RaceEvaluationMetrics ComputePricedMetrics(
            HyperparameterTrainer.TrainingResult result)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            int count = Math.Min(
                result.ValidationPredictions.Count,
                Math.Min(
                    result.ValidationLabels.Count,
                    Math.Min(result.ValidationRaceIds.Count, result.ValidationExamples.Count)));
            for (int i = 0; i < count; i++)
            {
                if (!result.ValidationExamples[i].HasMarketPrice)
                {
                    continue;
                }

                predictions.Add(result.ValidationPredictions[i]);
                labels.Add(result.ValidationLabels[i]);
                raceIds.Add(result.ValidationRaceIds[i]);
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }
    }
}
