using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Paired dev-only screen for a DeepFM-style factorization-machine cross
    /// layer on the current RaceSoftmax MLP. The encoded dataset is built once
    /// and every candidate (baseline FmDimension=0 plus each requested k) is
    /// trained on the same chronological split and seed. Nothing is persisted
    /// or activated.
    /// </summary>
    public static class DeepFmBenchmark
    {
        public sealed class CandidateSpec
        {
            public string Name { get; init; } = string.Empty;
            public int FmDimension { get; init; }
            public bool FmCategoricalOnly { get; init; } = true;
            public double FmL2WeightDecay { get; init; } = 0.05;
            public double FmDropout { get; init; }
            public double FmLearningRateScale { get; init; } = 0.1;
        }

        public sealed class CandidateReport
        {
            public string Name { get; init; } = string.Empty;
            public int FmDimension { get; init; }
            public bool FmCategoricalOnly { get; init; }
            public double FmL2WeightDecay { get; init; }
            public double FmDropout { get; init; }
            public double FmLearningRateScale { get; init; }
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
            public double ElapsedSeconds { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
            public int TrainRaces { get; init; }
        }

        public sealed class Report
        {
            public int TemplateParameterId { get; init; }
            public int Seed { get; init; }
            public int EpochCap { get; init; }
            public DateTime TrainingStart { get; init; }
            public DateTime DevStart { get; init; }
            public DateTime DevEnd { get; init; }
            public int TrainRaces { get; init; }
            public int DevRaces { get; init; }
            public int TrainRows { get; init; }
            public int DevRows { get; init; }
            public int FeatureCount { get; init; }
            public string ActiveBlocks { get; init; } = string.Empty;
            public int BaselineFeatureKeys { get; init; }
            public List<CandidateReport> Candidates { get; init; } = new();
        }

        public static IReadOnlyList<CandidateSpec> DefaultRegularizedCandidates() => new[]
        {
            new CandidateSpec
            {
                Name = "Baseline", FmDimension = 0
            },
            new CandidateSpec
            {
                Name = "DenseFm2", FmDimension = 2, FmCategoricalOnly = false,
                FmL2WeightDecay = 0.05, FmDropout = 0.2, FmLearningRateScale = 0.1
            },
            new CandidateSpec
            {
                Name = "CatFm2", FmDimension = 2, FmCategoricalOnly = true,
                FmL2WeightDecay = 0.05, FmDropout = 0.2, FmLearningRateScale = 0.1
            },
            new CandidateSpec
            {
                Name = "CatFm4", FmDimension = 4, FmCategoricalOnly = true,
                FmL2WeightDecay = 0.1, FmDropout = 0.3, FmLearningRateScale = 0.1
            }
        };

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            int seed,
            int? maxEpochs,
            IReadOnlyList<CandidateSpec>? candidates = null,
            Action<string>? log = null,
            Action<Report>? progress = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var plan = (candidates is { Count: > 0 }
                    ? candidates
                    : DefaultRegularizedCandidates())
                .ToList();
            if (plan.All(candidate => candidate.FmDimension != 0))
            {
                plan.Insert(0, new CandidateSpec { Name = "Baseline", FmDimension = 0 });
            }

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
            var datasetConfig = new ConfigurationBuilder()
                .AddConfiguration(configuration)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(activeBlocks)
                })
                .Build();
            var datasetTrainer = new HyperparameterTrainer(datasetConfig);
            bool requireMarketPrice =
                configuration.GetValue<bool?>("Training:RequirePreOffPrice") ?? true;
            log(
                $"[deepfm] loading blocks {FeatureBlockNames.Format(activeBlocks)} once " +
                $"for {allSet.Count} races (train {trainSet.Count}, dev {devSet.Count})");
            var full = datasetTrainer.LoadEncodedTrainingDataset(
                includeRaceIds: allSet,
                includeIdentifiers: false,
                minimumRaceDate: null,
                requireMarketPrice: requireMarketPrice,
                metadataRaceIds: trainSet,
                marketBlind: template.MarketBlind ?? false);
            var view = HyperparameterTrainer.SplitDataset(full, trainSet, devSet);
            int trainRows = view.TrainingRaces.Sum(race => race.Runners.Count);
            int devRows = view.ValidationRaces.Sum(race => race.Runners.Count);
            log(
                $"[deepfm] features {view.FeatureCount}; rows train {trainRows}, dev {devRows}; " +
                $"candidates {string.Join(",", plan.Select(candidate => candidate.Name))}");
            if (devRows == 0)
            {
                throw new InvalidOperationException(
                    "No dev rows were loaded; check the template's dev split dates.");
            }

            int epochCap = maxEpochs ?? 10;
            var report = new Report
            {
                TemplateParameterId = template.Id,
                Seed = seed,
                EpochCap = epochCap,
                TrainingStart = trainingStart,
                DevStart = devStart,
                DevEnd = devEnd,
                TrainRaces = trainSet.Count,
                DevRaces = devSet.Count,
                TrainRows = trainRows,
                DevRows = devRows,
                FeatureCount = view.FeatureCount,
                ActiveBlocks = FeatureBlockNames.Format(activeBlocks),
                BaselineFeatureKeys = view.FeatureKeys.Count
            };

            foreach (var candidate in plan)
            {
                int fmDimension = candidate.FmDimension;
                var overrides = new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(activeBlocks),
                    ["Training:FmDimension"] = fmDimension.ToString(CultureInfo.InvariantCulture),
                    ["Training:FmCategoricalOnly"] = candidate.FmCategoricalOnly ? "true" : "false",
                    ["Training:FmL2WeightDecay"] = candidate.FmL2WeightDecay.ToString(CultureInfo.InvariantCulture),
                    ["Training:FmDropout"] = candidate.FmDropout.ToString(CultureInfo.InvariantCulture),
                    ["Training:FmLearningRateScale"] = candidate.FmLearningRateScale.ToString(CultureInfo.InvariantCulture)
                };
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
                    RaceBatchSize = template.RaceBatchSize ?? 128,
                    WinRateAlpha = template.WinRateAlpha,
                    WinRateBeta = template.WinRateBeta,
                    FeatureBlocks = FeatureBlockNames.Format(activeBlocks),
                    NormalizationMode = "PerRaceSoftmax",
                    Seed = seed
                };
                string name = string.IsNullOrWhiteSpace(candidate.Name) ? $"Fm{fmDimension}" : candidate.Name;
                log(
                    $"[deepfm] {name}: {view.FeatureCount} features, train races {trainSet.Count}, " +
                    $"epochs {epochCap}, seed {seed}; training");
                var started = Stopwatch.StartNew();
                var result = trainer.Train(
                    parameter,
                    0,
                    1,
                    view,
                    persistWeights: false,
                    earlyStopOnValidation: true);
                started.Stop();
                var priced = ComputePricedMetrics(result);
                log(
                    $"[deepfm] {name}: race LL {priced.RaceLogLoss:F6}, " +
                    $"top1 {priced.Top1Accuracy:P2}, top3 {priced.Top3Accuracy:P2}, " +
                    $"runner LL {priced.RunnerLogLoss:F6}, Brier {priced.Brier:F6}, " +
                    $"epoch {result.BestEpoch}, offset {result.MarketOffsetScale:F4}, " +
                    $"elapsed {started.Elapsed.TotalSeconds:F1}s");
                report.Candidates.Add(new CandidateReport
                {
                    Name = name,
                    FmDimension = fmDimension,
                    FmCategoricalOnly = candidate.FmCategoricalOnly,
                    FmL2WeightDecay = candidate.FmL2WeightDecay,
                    FmDropout = candidate.FmDropout,
                    FmLearningRateScale = candidate.FmLearningRateScale,
                    FeatureKeyCount = view.FeatureKeys.Count,
                    FeatureCount = view.FeatureCount,
                    DevRaceLogLoss = priced.RaceLogLoss,
                    DevTop1Accuracy = priced.Top1Accuracy,
                    DevTop3Accuracy = priced.Top3Accuracy,
                    DevRunnerLogLoss = priced.RunnerLogLoss,
                    DevBrier = priced.Brier,
                    BestEpoch = result.BestEpoch,
                    Temperature = result.ValidationTemperature,
                    MarketOffsetScale = result.MarketOffsetScale,
                    ElapsedSeconds = started.Elapsed.TotalSeconds,
                    RaceCount = priced.RaceCount,
                    RunnerCount = priced.RunnerCount,
                    TrainRaces = trainSet.Count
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
