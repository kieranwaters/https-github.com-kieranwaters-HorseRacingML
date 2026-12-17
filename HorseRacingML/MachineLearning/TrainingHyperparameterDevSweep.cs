using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Dev-only hyperparameter screen that encodes the chronological dataset
    /// once and evaluates several regularisation configurations with early
    /// stopping on the same dev window. No test rows are scored and no model
    /// artifact is persisted.
    /// </summary>
    public static class TrainingHyperparameterDevSweep
    {
        public sealed class CandidateReport
        {
            public string Name { get; init; } = string.Empty;
            public int Seed { get; init; }
            public int Units { get; init; }
            public int Layers { get; init; }
            public double Dropout { get; init; }
            public double LearningRate { get; init; }
            public double L2WeightDecay { get; init; }
            public int RaceBatchSize { get; init; }
            public double RecencyHalfLifeDays { get; init; }
            public int EarlyStoppingPatience { get; init; }
            public int MaxEpochs { get; init; }
            public int? BestEpoch { get; init; }
            public double Temperature { get; init; }
            public double DevRaceLogLoss { get; init; }
            public double DevTop1Accuracy { get; init; }
            public double DevTop3Accuracy { get; init; }
            public double DevRunnerLogLoss { get; init; }
            public double DevBrier { get; init; }
            public double TrainRaceLogLoss { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
        }

        public sealed class Report
        {
            public int ParameterId { get; init; }
            public int Seed { get; init; }
            public DateTime TrainStart { get; init; }
            public DateTime TrainEnd { get; init; }
            public DateTime DevStart { get; init; }
            public DateTime DevEnd { get; init; }
            public int TrainRaces { get; init; }
            public int DevRaces { get; init; }
            public int TrainRows { get; init; }
            public int DevRows { get; init; }
            public int FeatureCount { get; init; }
            public List<CandidateReport> Candidates { get; init; } = new();
        }

        private sealed class Candidate
        {
            public string Name { get; init; } = string.Empty;
            public int Units { get; init; } = 128;
            public int Layers { get; init; } = 2;
            public double Dropout { get; init; } = 0.15;
            public double LearningRate { get; init; } = 0.0007;
            public double L2WeightDecay { get; init; } = 0.0005;
            public int RaceBatchSize { get; init; } = 64;
            public double RecencyHalfLifeDays { get; init; } = 1825;
            public int EarlyStoppingPatience { get; init; } = 5;
            public int MaxEpochs { get; init; } = 12;
            public double? AuxiliaryWinLossWeight { get; init; }
            public double? AuxiliaryFinishLossWeight { get; init; }
            public double? AuxiliaryPlaceLossWeight { get; init; }
            public double? PairwiseLossWeight { get; init; }
            public double? SmoothMaxLossWeight { get; init; }
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var minimumRaceDate = configuration.GetValue<DateTime?>("Training:MinimumMarketRaceDate")
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
                ?? new DateTime(2017, 1, 1);
            bool requirePreOffPrice = configuration.GetValue<bool?>("Training:RequirePreOffPrice") ?? true;
            bool keepUnpricedRunners = configuration.GetValue<bool?>("Training:KeepUnpricedRunners") ?? true;
            double devFraction = Math.Clamp(configuration.GetValue<double?>("Training:DevFraction") ?? 0.10, 0.01, 0.40);
            double testFraction = Math.Clamp(configuration.GetValue<double?>("Training:TestFraction") ?? 0.10, 0.01, 0.40);
            int seed = template.Seed ?? configuration.GetValue<int?>("Training:Seed") ?? 42;

            var allRaceIds = requirePreOffPrice
                ? repository.GetRaceIdsWithOpeningPrice(minimumRaceDate, DateTime.Today)
                : repository.GetRaceIdsBetweenDates(minimumRaceDate, DateTime.Today);
            if (allRaceIds.Count < 5)
            {
                throw new InvalidOperationException(
                    $"Not enough eligible races from {minimumRaceDate:yyyy-MM-dd} to run the dev sweep.");
            }

            int testCount = Math.Max(1, (int)Math.Round(allRaceIds.Count * testFraction));
            int devCount = Math.Max(1, (int)Math.Round(allRaceIds.Count * devFraction));
            if (testCount + devCount >= allRaceIds.Count)
            {
                devCount = Math.Max(1, (allRaceIds.Count - testCount) / 2);
            }
            if (testCount + devCount >= allRaceIds.Count)
            {
                throw new InvalidOperationException("Unable to create non-empty train/dev/test splits.");
            }

            int testStartIndex = allRaceIds.Count - testCount;
            int devStartIndex = testStartIndex - devCount;
            var trainingRaceIds = new HashSet<int>(allRaceIds.Take(devStartIndex));
            var devRaceIds = new HashSet<int>(allRaceIds.Skip(devStartIndex).Take(devCount));
            var trainDevIncluded = new HashSet<int>(trainingRaceIds);
            trainDevIncluded.UnionWith(devRaceIds);

            DateTime trainStartDate = repository.GetRaceDate(allRaceIds[0]) ?? minimumRaceDate;
            DateTime trainEndDate = repository.GetRaceDate(allRaceIds[devStartIndex - 1]) ?? trainStartDate;
            DateTime devStartDate = repository.GetRaceDate(allRaceIds[devStartIndex]) ?? trainEndDate;
            DateTime devEndDate = repository.GetRaceDate(allRaceIds[testStartIndex - 1]) ?? devStartDate;

            log(
                $"[reg-sweep] parameter {template.Id}: split train={trainingRaceIds.Count} dev={devRaceIds.Count}; " +
                $"train {trainStartDate:yyyy-MM-dd}..{trainEndDate:yyyy-MM-dd}, dev {devStartDate:yyyy-MM-dd}..{devEndDate:yyyy-MM-dd}");

            var datasetTrainer = new HyperparameterTrainer(configuration);
            var full = datasetTrainer.LoadEncodedTrainingDataset(
                includeRaceIds: trainDevIncluded,
                includeIdentifiers: true,
                minimumRaceDate: null,
                requireMarketPrice: !keepUnpricedRunners,
                metadataRaceIds: trainingRaceIds,
                marketBlind: template.MarketBlind ?? false);
            var devView = HyperparameterTrainer.SplitDataset(full, trainingRaceIds, devRaceIds);
            int trainRows = devView.TrainingRaces.Sum(race => race.Runners.Count);
            int devRows = devView.ValidationRaces.Sum(race => race.Runners.Count);
            log(
                $"[reg-sweep] features={full.FeatureCount}; rows train={trainRows}, dev={devRows}; seed={seed}");

            // Neighbourhood search around the current best dev configuration:
            // NoRecencyDecay (lr 0.0003, dropout 0.25, l2 0.0015,
            // raceBatch 128, recency 0, patience 8, best epoch 5).
            // Stronger dropout/L2 hurt in sweep 2, so test milder
            // regularization, extra capacity, stronger auxiliary
            // regularizers and a ranking loss.
            var candidates = new List<Candidate>
            {
                new()
                {
                    Name = "MildReg",
                    Units = 128,
                    Layers = 2,
                    Dropout = 0.20,
                    LearningRate = 0.0003,
                    L2WeightDecay = 0.001,
                    RaceBatchSize = 128,
                    RecencyHalfLifeDays = 0,
                    EarlyStoppingPatience = 8,
                    MaxEpochs = 20
                },
                new()
                {
                    Name = "Units192",
                    Units = 192,
                    Layers = 2,
                    Dropout = 0.25,
                    LearningRate = 0.0003,
                    L2WeightDecay = 0.0015,
                    RaceBatchSize = 128,
                    RecencyHalfLifeDays = 0,
                    EarlyStoppingPatience = 8,
                    MaxEpochs = 20
                },
                new()
                {
                    Name = "Aux02",
                    Units = 128,
                    Layers = 2,
                    Dropout = 0.25,
                    LearningRate = 0.0003,
                    L2WeightDecay = 0.0015,
                    RaceBatchSize = 128,
                    RecencyHalfLifeDays = 0,
                    EarlyStoppingPatience = 8,
                    MaxEpochs = 20,
                    AuxiliaryWinLossWeight = 0.2,
                    AuxiliaryFinishLossWeight = 0.2,
                    AuxiliaryPlaceLossWeight = 0.2
                },
                new()
                {
                    Name = "Pairwise005",
                    Units = 128,
                    Layers = 2,
                    Dropout = 0.25,
                    LearningRate = 0.0003,
                    L2WeightDecay = 0.0015,
                    RaceBatchSize = 128,
                    RecencyHalfLifeDays = 0,
                    EarlyStoppingPatience = 8,
                    MaxEpochs = 20,
                    PairwiseLossWeight = 0.05
                }
            };

            var report = new Report
            {
                ParameterId = template.Id,
                Seed = seed,
                TrainStart = trainStartDate,
                TrainEnd = trainEndDate,
                DevStart = devStartDate,
                DevEnd = devEndDate,
                TrainRaces = trainingRaceIds.Count,
                DevRaces = devRaceIds.Count,
                TrainRows = trainRows,
                DevRows = devRows,
                FeatureCount = full.FeatureCount
            };

            foreach (var candidate in candidates)
            {
                log(
                    $"[reg-sweep] {candidate.Name}: units={candidate.Units}, layers={candidate.Layers}, " +
                    $"dropout={candidate.Dropout:F2}, lr={candidate.LearningRate}, l2={candidate.L2WeightDecay}, " +
                    $"raceBatch={candidate.RaceBatchSize}, recency={candidate.RecencyHalfLifeDays}, " +
                    $"patience={candidate.EarlyStoppingPatience}, maxEpochs={candidate.MaxEpochs}");

                var overrides = new Dictionary<string, string?>
                {
                    ["Training:L2WeightDecay"] = candidate.L2WeightDecay.ToString(CultureInfo.InvariantCulture),
                    ["Training:RecencyHalfLifeDays"] = candidate.RecencyHalfLifeDays.ToString(CultureInfo.InvariantCulture),
                    ["Training:EarlyStoppingPatience"] = candidate.EarlyStoppingPatience.ToString(CultureInfo.InvariantCulture),
                    ["Training:EvaluationFrequency"] = "1"
                };
                if (candidate.AuxiliaryWinLossWeight.HasValue)
                {
                    overrides["Training:AuxiliaryWinLossWeight"] =
                        candidate.AuxiliaryWinLossWeight.Value.ToString(CultureInfo.InvariantCulture);
                }
                if (candidate.AuxiliaryFinishLossWeight.HasValue)
                {
                    overrides["Training:AuxiliaryFinishLossWeight"] =
                        candidate.AuxiliaryFinishLossWeight.Value.ToString(CultureInfo.InvariantCulture);
                }
                if (candidate.AuxiliaryPlaceLossWeight.HasValue)
                {
                    overrides["Training:AuxiliaryPlaceLossWeight"] =
                        candidate.AuxiliaryPlaceLossWeight.Value.ToString(CultureInfo.InvariantCulture);
                }
                if (candidate.PairwiseLossWeight.HasValue)
                {
                    overrides["Training:PairwiseLossWeight"] =
                        candidate.PairwiseLossWeight.Value.ToString(CultureInfo.InvariantCulture);
                }
                if (candidate.SmoothMaxLossWeight.HasValue)
                {
                    overrides["Training:SmoothMaxLossWeight"] =
                        candidate.SmoothMaxLossWeight.Value.ToString(CultureInfo.InvariantCulture);
                }
                var candidateConfiguration = new ConfigurationBuilder()
                    .AddConfiguration(configuration)
                    .AddInMemoryCollection(overrides)
                    .Build();
                var trainer = new HyperparameterTrainer(candidateConfiguration);
                var parameter = PaceFeatureBenchmark.Clone(template, seed);
                parameter.Units = candidate.Units;
                parameter.Layers = candidate.Layers;
                parameter.Dropout = candidate.Dropout;
                parameter.LearningRate = candidate.LearningRate;
                parameter.Epochs = candidate.MaxEpochs;
                parameter.RaceBatchSize = candidate.RaceBatchSize;
                parameter.Folds = 1;
                parameter.Fold = null;
                parameter.Objective = template.Objective ?? configuration.GetValue<string>("Training:Objective") ?? "RaceSoftmax";
                parameter.MarketOffsetMode = template.MarketOffsetMode ?? HyperparameterTrainer.NormalizeOffsetMode(
                    configuration.GetValue<string>("Training:MarketOffsetMode") ?? "LogProb");
                parameter.MarketBlind = template.MarketBlind ?? configuration.GetValue<bool?>("Training:MarketBlind") ?? false;
                parameter.NormalizationMode = "PerRaceSoftmax";
                parameter.FeatureBlocks = FeatureBlockNames.Format(trainer.EnabledFeatureBlocks);
                parameter.WinRateAlpha ??= configuration.GetValue<double?>("WinRateAlpha") ?? 1.0;
                parameter.WinRateBeta ??= configuration.GetValue<double?>("WinRateBeta") ?? 9.0;

                var result = trainer.Train(
                    parameter,
                    0,
                    1,
                    devView,
                    persistWeights: false,
                    earlyStopOnValidation: true);

                var candidateReport = new CandidateReport
                {
                    Name = candidate.Name,
                    Seed = seed,
                    Units = candidate.Units,
                    Layers = candidate.Layers,
                    Dropout = candidate.Dropout,
                    LearningRate = candidate.LearningRate,
                    L2WeightDecay = candidate.L2WeightDecay,
                    RaceBatchSize = candidate.RaceBatchSize,
                    RecencyHalfLifeDays = candidate.RecencyHalfLifeDays,
                    EarlyStoppingPatience = candidate.EarlyStoppingPatience,
                    MaxEpochs = candidate.MaxEpochs,
                    BestEpoch = result.BestEpoch,
                    Temperature = result.ValidationTemperature,
                    DevRaceLogLoss = result.ValidationRaceLogLoss,
                    DevTop1Accuracy = result.ValidationAccuracy,
                    DevTop3Accuracy = result.ValidationTop3Accuracy,
                    DevRunnerLogLoss = result.ValidationLoss,
                    DevBrier = result.ValidationBrier,
                    TrainRaceLogLoss = result.TrainRaceLogLoss,
                    RaceCount = devView.ValidationRaces.Count,
                    RunnerCount = result.ValidationExamples.Count
                };
                report.Candidates.Add(candidateReport);
                log(
                    $"[reg-sweep] {candidate.Name}: bestEpoch={candidateReport.BestEpoch}, " +
                    $"T={candidateReport.Temperature:F3}, raceLL={candidateReport.DevRaceLogLoss:F6}, " +
                    $"top1={candidateReport.DevTop1Accuracy:P2}, top3={candidateReport.DevTop3Accuracy:P2}, " +
                    $"runnerLL={candidateReport.DevRunnerLogLoss:F6}, brier={candidateReport.DevBrier:F6}, " +
                    $"trainRaceLL={candidateReport.TrainRaceLogLoss:F6}");
            }

            return report;
        }

        public static void WriteJson(string path, Report report)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
            File.WriteAllText(
                path,
                JsonSerializer.Serialize(report, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNameCaseInsensitive = true
                }));
        }
    }
}
