using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Controlled dev-only epoch sweep. Trains one model for the maximum target
    /// epoch count and captures the same run's weights at each requested epoch
    /// (so every checkpoint has identical initialization and shuffle order),
    /// then scores each checkpoint on the chronological dev split. The test
    /// window is never loaded or scored, and nothing is persisted/activated.
    /// </summary>
    public static class EpochSweepBenchmark
    {
        public sealed class EpochReport
        {
            public int Epoch { get; init; }
            public double DevRaceLogLoss { get; init; }
            public double DevTop1Accuracy { get; init; }
            public double DevTop3Accuracy { get; init; }
            public double DevRunnerLogLoss { get; init; }
            public double DevBrier { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
            public double MarketOffsetScale { get; init; }
            public double Temperature { get; init; }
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
            public int FeatureCount { get; init; }
            public int Units { get; init; }
            public int Layers { get; init; }
            public double Dropout { get; init; }
            public double LearningRate { get; init; }
            public List<int> TargetEpochs { get; init; } = new();
            public List<EpochReport> Epochs { get; init; } = new();
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            int seed,
            IReadOnlyList<int> targetEpochs,
            Action<string>? log = null,
            int? unitsOverride = null,
            int? layersOverride = null,
            double? dropoutOverride = null,
            double? learningRateOverride = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;
            var epochs = (targetEpochs ?? Array.Empty<int>())
                .Where(epoch => epoch > 0)
                .Distinct()
                .OrderBy(epoch => epoch)
                .ToList();
            if (epochs.Count == 0)
            {
                throw new ArgumentException("At least one positive target epoch is required.", nameof(targetEpochs));
            }

            var trainingStart = template.TrainingStartDate
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
                ?? new DateTime(2017, 1, 1);
            var dataEnd = template.TestEndDate ?? DateTime.Today;
            var devEnd = template.DevEndDate ?? template.TestStartDate ?? dataEnd;
            var allRaceIds = repository.GetRaceIdsWithOpeningPrice(trainingStart, dataEnd);
            if (allRaceIds.Count < 4)
            {
                throw new InvalidOperationException("Not enough eligible races for an epoch sweep.");
            }

            int testCount = template.TestRaceCount is > 0
                ? template.TestRaceCount.Value
                : Math.Max(1, (int)Math.Round(allRaceIds.Count * configuration.GetValue<double>("Training:TestFraction", 0.10)));
            int devCount = template.DevRaceCount is > 0
                ? template.DevRaceCount.Value
                : Math.Max(1, (int)Math.Round(allRaceIds.Count * configuration.GetValue<double>("Training:DevFraction", 0.10)));
            int testStartIndex = allRaceIds.Count - testCount;
            int devStartIndex = testStartIndex - devCount;
            if (devStartIndex <= 0)
            {
                throw new InvalidOperationException("Epoch sweep split has no training races.");
            }

            var trainIds = new HashSet<int>(allRaceIds.Take(devStartIndex));
            var devIds = new HashSet<int>(allRaceIds.Skip(devStartIndex).Take(testStartIndex - devStartIndex));
            var allIncluded = new HashSet<int>(trainIds);
            allIncluded.UnionWith(devIds);

            log(
                $"[epoch-sweep] template row {template.Id}, seed {seed}: {allRaceIds.Count} eligible races " +
                $"(train {trainIds.Count}, dev {devIds.Count}); target epochs [{string.Join(",", epochs)}]");

            var sweepConfigBuilder = new ConfigurationBuilder().AddConfiguration(configuration);
            if (!string.IsNullOrWhiteSpace(template.FeatureBlocks))
            {
                sweepConfigBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = template.FeatureBlocks
                });
            }

            var sweepConfig = sweepConfigBuilder.Build();
            var trainer = new HyperparameterTrainer(sweepConfig);
            bool keepUnpriced = configuration.GetValue<bool?>("Training:KeepUnpricedRunners") ?? false;
            var full = trainer.LoadEncodedTrainingDataset(
                includeRaceIds: allIncluded,
                includeIdentifiers: false,
                minimumRaceDate: null,
                requireMarketPrice: !keepUnpriced,
                metadataRaceIds: trainIds,
                marketBlind: template.MarketBlind ?? false);
            var view = HyperparameterTrainer.SplitDataset(full, trainIds, devIds);
            log(
                $"[epoch-sweep] encoded features {full.FeatureCount}; rows train {view.TrainingRowCount}, dev {view.ValidationRowCount}");

            int units = unitsOverride is > 0 ? unitsOverride.Value : template.Units;
            int layers = layersOverride is > 0 ? layersOverride.Value : template.Layers;
            double dropout = dropoutOverride is >= 0 ? dropoutOverride.Value : template.Dropout;
            double learningRate = learningRateOverride is > 0 ? learningRateOverride.Value : template.LearningRate;
            var parameter = new MLParameter
            {
                RunDate = DateTime.UtcNow,
                Units = units,
                Layers = layers,
                Dropout = dropout,
                LearningRate = learningRate,
                Epochs = epochs[epochs.Count - 1],
                BatchSize = template.BatchSize,
                Folds = 1,
                Objective = string.IsNullOrWhiteSpace(template.Objective) ? "RaceSoftmax" : template.Objective,
                MarketOffsetMode = template.MarketOffsetMode ?? "LogProb",
                MarketBlind = template.MarketBlind ?? false,
                RaceBatchSize = template.RaceBatchSize ?? 64,
                WinRateAlpha = template.WinRateAlpha,
                WinRateBeta = template.WinRateBeta,
                FeatureBlocks = template.FeatureBlocks,
                NormalizationMode = string.IsNullOrWhiteSpace(template.NormalizationMode)
                    ? "PerRaceSoftmax"
                    : template.NormalizationMode,
                Seed = seed
            };

            log(
                $"[epoch-sweep] training single run to epoch {parameter.Epochs} " +
                $"(layers {parameter.Layers}, units {parameter.Units}, lr {parameter.LearningRate})");
            var started = DateTime.UtcNow;
            var training = trainer.Train(
                parameter,
                0,
                1,
                view,
                persistWeights: false,
                temperatureOverride: 1.0f,
                earlyStopOnValidation: false,
                checkpointEpochs: epochs);
            log($"[epoch-sweep] training finished in {(DateTime.UtcNow - started).TotalMinutes:F1} min");
            if (training.EpochCheckpoints.Count == 0)
            {
                throw new InvalidOperationException("Epoch sweep produced no checkpoints.");
            }

            var devRaces = view.ValidationRaces;
            var report = new Report
            {
                TemplateParameterId = template.Id,
                Seed = seed,
                TrainingStart = trainingStart,
                DevStart = template.DevStartDate ?? trainingStart,
                DevEnd = devEnd,
                TrainRaces = trainIds.Count,
                DevRaces = devIds.Count,
                FeatureCount = full.FeatureCount,
                Units = units,
                Layers = layers,
                Dropout = dropout,
                LearningRate = learningRate,
                TargetEpochs = epochs
            };

            foreach (var checkpoint in training.EpochCheckpoints.OrderBy(item => item.Epoch))
            {
                var runtime = TrainedModelRuntime.FromModel(checkpoint.Model, out var status)
                    ?? throw new InvalidOperationException(
                        $"Checkpoint epoch {checkpoint.Epoch} could not be loaded: {status}");
                var metrics = EvaluateOnDev(runtime, devRaces);
                report.Epochs.Add(new EpochReport
                {
                    Epoch = checkpoint.Epoch,
                    DevRaceLogLoss = metrics.RaceLogLoss,
                    DevTop1Accuracy = metrics.Top1Accuracy,
                    DevTop3Accuracy = metrics.Top3Accuracy,
                    DevRunnerLogLoss = metrics.RunnerLogLoss,
                    DevBrier = metrics.Brier,
                    RaceCount = metrics.RaceCount,
                    RunnerCount = metrics.RunnerCount,
                    MarketOffsetScale = checkpoint.MarketOffsetScale,
                    Temperature = checkpoint.Model.Temperature
                });
                log(
                    $"[epoch-sweep] epoch {checkpoint.Epoch,2}: dev race LL {metrics.RaceLogLoss:F6}, " +
                    $"top1 {metrics.Top1Accuracy:P2}, top3 {metrics.Top3Accuracy:P2}, " +
                    $"runner LL {metrics.RunnerLogLoss:F6}, Brier {metrics.Brier:F6}, " +
                    $"offset {checkpoint.MarketOffsetScale:F4}");
            }

            return report;
        }

        private static RaceEvaluationMetrics EvaluateOnDev(
            TrainedModelRuntime runtime,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var raceIds = new List<int>();
            var predictions = new List<float>();
            var labels = new List<float>();
            foreach (var race in races)
            {
                var runners = race.Runners;
                if (runners.Count < 2 ||
                    !runtime.TryPredictEncodedRace(runners, out var probabilities) ||
                    probabilities.Length != runners.Count)
                {
                    continue;
                }

                var indices = new List<int>(runners.Count);
                for (int i = 0; i < runners.Count; i++)
                {
                    if (runners[i].HasMarketPrice && runners[i].MarketProbability > 1e-6)
                    {
                        indices.Add(i);
                    }
                }

                if (indices.Count < 2 || !indices.Any(index => runners[index].FinishPosition == 1))
                {
                    continue;
                }

                double sum = indices.Sum(index => Math.Max(0d, probabilities[index]));
                if (sum <= 0d || !double.IsFinite(sum))
                {
                    continue;
                }

                foreach (int index in indices)
                {
                    raceIds.Add(race.RaceId);
                    predictions.Add((float)(Math.Max(0d, probabilities[index]) / sum));
                    labels.Add(runners[index].FinishPosition == 1 ? 1f : 0f);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }
    }
}
