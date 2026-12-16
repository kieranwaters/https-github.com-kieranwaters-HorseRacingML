using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Two-stage multi-seed ensemble benchmark.
    ///
    /// Stage 1 trains candidate seeds on the train window only, scores the
    /// chronological dev window, enumerates every equal-geometric-mean subset,
    /// and selects an ensemble with a Pareto gate (top-1 at least as good as
    /// the best singleton while race and runner log loss do not get worse).
    ///
    /// Stage 2 retrains the selected seeds on train+dev (reusing the existing
    /// persisted artifact when it is the template seed and has a matching
    /// schema), then reports the frozen ensemble once on the untouched test
    /// window. Nothing is persisted, activated, or written to MLParameters.
    /// </summary>
    public static class MultiSeedEnsembleBenchmark
    {
        public sealed class SeedConfig
        {
            public int Seed { get; set; }
            public int Epochs { get; set; }
            public double Temperature { get; set; } = 1.0;
        }

        public sealed class MetricsDto
        {
            public double RaceLogLoss { get; init; }
            public double Top1Accuracy { get; init; }
            public double Top3Accuracy { get; init; }
            public double RunnerLogLoss { get; init; }
            public double Brier { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
        }

        public sealed class MemberReport
        {
            public int Seed { get; init; }
            public int Epochs { get; init; }
            public double Temperature { get; init; }
            public bool ReusedExistingArtifact { get; init; }
            public MetricsDto? Dev { get; init; }
            public MetricsDto? Test { get; init; }
        }

        public sealed class EnsembleReport
        {
            public List<int> Seeds { get; init; } = new();
            public string SeedList => string.Join(",", Seeds);
            public int MemberCount => Seeds.Count;
            public MetricsDto? Dev { get; init; }
            public MetricsDto? Test { get; init; }
            public bool Selected { get; set; }
        }

        public sealed class Report
        {
            public int TemplateParameterId { get; init; }
            public int FeatureCount { get; init; }
            public DateTime TrainingStart { get; init; }
            public DateTime DevStart { get; init; }
            public DateTime DevEnd { get; init; }
            public DateTime TestStart { get; init; }
            public DateTime TestEnd { get; init; }
            public int TrainRaces { get; init; }
            public int DevRaces { get; init; }
            public int TrainDevRaces { get; init; }
            public int TestRaces { get; init; }
            public List<SeedConfig> CandidateSeeds { get; init; } = new();
            public List<MemberReport> Members { get; init; } = new();
            public List<EnsembleReport> Subsets { get; init; } = new();
            public List<int> SelectedSeeds { get; init; } = new();
            public EnsembleReport? SelectedDev { get; set; }
            public EnsembleReport? SelectedTest { get; set; }
        }

        private sealed class RacePrediction
        {
            public int RaceId { get; init; }
            public double[] Probabilities { get; init; } = Array.Empty<double>();
            public double[] Labels { get; init; } = Array.Empty<double>();
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            IReadOnlyList<SeedConfig> seedConfigs,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;
            if (seedConfigs is null || seedConfigs.Count == 0)
            {
                throw new ArgumentException("At least one seed configuration is required.", nameof(seedConfigs));
            }

            var trainingStart = template.TrainingStartDate
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
                ?? new DateTime(2017, 1, 1);
            var dataEnd = template.TestEndDate ?? DateTime.Today;
            var allRaceIds = repository.GetRaceIdsWithOpeningPrice(trainingStart, dataEnd);
            if (allRaceIds.Count < 8)
            {
                throw new InvalidOperationException("Not enough eligible races for a multi-seed ensemble benchmark.");
            }

            int testCount = template.TestRaceCount is > 0
                ? template.TestRaceCount.Value
                : Math.Max(1, (int)Math.Round(allRaceIds.Count * configuration.GetValue<double>("Training:TestFraction", 0.10)));
            int devCount = template.DevRaceCount is > 0
                ? template.DevRaceCount.Value
                : Math.Max(1, (int)Math.Round(allRaceIds.Count * configuration.GetValue<double>("Training:DevFraction", 0.10)));
            if (testCount + devCount >= allRaceIds.Count)
            {
                devCount = Math.Max(1, (allRaceIds.Count - testCount) / 2);
            }

            int testStartIndex = allRaceIds.Count - testCount;
            int devStartIndex = testStartIndex - devCount;
            if (devStartIndex <= 0)
            {
                throw new InvalidOperationException("Multi-seed split has no training races.");
            }

            var trainIds = new HashSet<int>(allRaceIds.Take(devStartIndex));
            var devIds = new HashSet<int>(allRaceIds.Skip(devStartIndex).Take(testStartIndex - devStartIndex));
            var trainDevIds = new HashSet<int>(trainIds);
            trainDevIds.UnionWith(devIds);
            var testIds = new HashSet<int>(allRaceIds.Skip(testStartIndex));
            var allIncluded = new HashSet<int>(allRaceIds);

            log(
                $"[multi] template row {template.Id}: eligible {allRaceIds.Count} races " +
                $"(train {trainIds.Count}, dev {devIds.Count}, train+dev {trainDevIds.Count}, test {testIds.Count})");

            var seedConfigBuilder = new ConfigurationBuilder().AddConfiguration(configuration);
            if (!string.IsNullOrWhiteSpace(template.FeatureBlocks))
            {
                seedConfigBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = template.FeatureBlocks
                });
            }

            var seedConfig = seedConfigBuilder.Build();
            bool arithmeticCombination = !string.Equals(
                configuration.GetValue<string>("Training:EnsembleCombination")?.Trim(),
                TrainedModel.GeometricEnsembleCombination,
                StringComparison.OrdinalIgnoreCase);
            var trainer = new HyperparameterTrainer(seedConfig);
            bool keepUnpriced = configuration.GetValue<bool?>("Training:KeepUnpricedRunners") ?? false;
            var full = trainer.LoadEncodedTrainingDataset(
                includeRaceIds: allIncluded,
                includeIdentifiers: false,
                minimumRaceDate: null,
                requireMarketPrice: !keepUnpriced,
                metadataRaceIds: trainIds,
                marketBlind: template.MarketBlind ?? false);
            log($"[multi] encoded features {full.FeatureCount}; rows train {full.Races.Count(r => trainIds.Contains(r.RaceId))}, " +
                $"dev {full.Races.Count(r => devIds.Contains(r.RaceId))}, test {full.Races.Count(r => testIds.Contains(r.RaceId))}");

            var trainRaces = full.Races.Where(race => trainIds.Contains(race.RaceId)).ToList();
            var devRaces = full.Races.Where(race => devIds.Contains(race.RaceId)).ToList();
            var trainDevRaces = full.Races.Where(race => trainDevIds.Contains(race.RaceId)).ToList();
            var testRaces = full.Races.Where(race => testIds.Contains(race.RaceId)).ToList();

            var report = new Report
            {
                TemplateParameterId = template.Id,
                FeatureCount = full.FeatureCount,
                TrainingStart = trainingStart,
                DevStart = template.DevStartDate ?? trainingStart,
                DevEnd = template.DevEndDate ?? dataEnd,
                TestStart = template.TestStartDate ?? dataEnd,
                TestEnd = dataEnd,
                TrainRaces = trainIds.Count,
                DevRaces = devIds.Count,
                TrainDevRaces = trainDevIds.Count,
                TestRaces = testIds.Count,
                CandidateSeeds = seedConfigs.Select(cfg => new SeedConfig
                {
                    Seed = cfg.Seed,
                    Epochs = cfg.Epochs,
                    Temperature = cfg.Temperature
                }).ToList()
            };

            // Stage 1: train each candidate on train only and score dev.
            var stage1Predictions = new Dictionary<int, List<RacePrediction>>();
            var stage1Models = new Dictionary<int, TrainedModel>();
            var stage1Metrics = new Dictionary<int, RaceEvaluationMetrics>();
            foreach (var cfg in seedConfigs)
            {
                log(
                    $"[multi] stage1 seed {cfg.Seed}: training on train (epochs {cfg.Epochs}, temp {cfg.Temperature:F2})");
                var parameter = BuildParameter(template, cfg);
                var started = DateTime.UtcNow;
                var result = trainer.Train(
                    parameter,
                    0,
                    1,
                    BuildTrainingOnly(full, trainRaces),
                    persistWeights: false,
                    temperatureOverride: (float)cfg.Temperature,
                    earlyStopOnValidation: false);
                if (result.Model is null)
                {
                    throw new InvalidOperationException($"Stage1 training for seed {cfg.Seed} produced no model.");
                }

                var runtime = TrainedModelRuntime.FromModel(result.Model, out var status)
                    ?? throw new InvalidOperationException($"Stage1 seed {cfg.Seed} runtime invalid: {status}");
                var predictions = ScoreRaces(runtime, devRaces);
                var metrics = EvaluatePredictions(new[] { predictions }, arithmeticCombination);
                stage1Predictions[cfg.Seed] = predictions;
                stage1Models[cfg.Seed] = result.Model;
                stage1Metrics[cfg.Seed] = metrics;
                log(
                    $"[multi] stage1 seed {cfg.Seed}: dev race LL {metrics.RaceLogLoss:F6}, top1 {metrics.Top1Accuracy:P2}, " +
                    $"top3 {metrics.Top3Accuracy:P2}, runner LL {metrics.RunnerLogLoss:F6}, Brier {metrics.Brier:F6}, " +
                    $"offset {result.MarketOffsetScale:F4}, trained {(DateTime.UtcNow - started).TotalMinutes:F1} min");
            }

            log(
                $"[multi] template stored dev baseline: race LL {template.DevRaceLogLoss:F6}, " +
                $"top1 {(template.DevAccuracy ?? 0):P2}, runner LL {template.DevLoss:F6}");

            // Enumerate every non-empty subset; an ensemble is the equal
            // geometric mean (average log probability, renormalised per race).
            var allSubsets = new List<EnsembleReport>();
            int n = seedConfigs.Count;
            for (int mask = 1; mask < (1 << n); mask++)
            {
                var members = seedConfigs
                    .Where((_, index) => (mask & (1 << index)) != 0)
                    .Select(cfg => cfg.Seed)
                    .ToList();
                if (members.Any(seed => !stage1Predictions.ContainsKey(seed)))
                {
                    continue;
                }

                var runs = members.Select(seed => stage1Predictions[seed]).ToList();
                var metrics = EvaluatePredictions(runs, arithmeticCombination);
                allSubsets.Add(new EnsembleReport
                {
                    Seeds = members,
                    Dev = ToDto(metrics)
                });
            }

            var bestSingleton = allSubsets
                .Where(subset => subset.MemberCount == 1)
                .OrderBy(subset => subset.Dev!.RaceLogLoss)
                .ThenBy(subset => subset.Dev!.RunnerLogLoss)
                .First();
            log(
                $"[multi] best stage1 singleton: seeds [{bestSingleton.SeedList}], race LL {bestSingleton.Dev!.RaceLogLoss:F6}, " +
                $"top1 {bestSingleton.Dev.Top1Accuracy:P2}, runner LL {bestSingleton.Dev.RunnerLogLoss:F6}");

            var eligible = allSubsets
                .Where(subset => subset.MemberCount > 1 &&
                                 subset.Dev!.RaceLogLoss <= bestSingleton.Dev!.RaceLogLoss + 1e-9 &&
                                 subset.Dev.RunnerLogLoss <= bestSingleton.Dev.RunnerLogLoss + 1e-9 &&
                                 subset.Dev.Top1Accuracy >= bestSingleton.Dev.Top1Accuracy - 1e-9)
                .OrderByDescending(subset => subset.Dev!.Top1Accuracy)
                .ThenBy(subset => subset.Dev!.RaceLogLoss)
                .ThenBy(subset => subset.Dev!.RunnerLogLoss)
                .ToList();

            EnsembleReport selected;
            if (eligible.Count > 0)
            {
                selected = eligible[0];
            }
            else
            {
                // No subset passed the strict Pareto gate; report the best
                // multi-member log-loss candidate without pretending it passed.
                selected = allSubsets
                    .Where(subset => subset.MemberCount > 1)
                    .OrderBy(subset => subset.Dev!.RaceLogLoss)
                    .ThenBy(subset => subset.Dev!.RunnerLogLoss)
                    .FirstOrDefault() ?? bestSingleton;
                log("[multi] no multi-seed subset passed the strict dev Pareto gate; falling back to best dev race LL subset");
            }

            selected.Selected = true;
            log(
                $"[multi] selected dev ensemble seeds [{selected.SeedList}]: race LL {selected.Dev!.RaceLogLoss:F6}, " +
                $"top1 {selected.Dev.Top1Accuracy:P2}, top3 {selected.Dev.Top3Accuracy:P2}, runner LL {selected.Dev.RunnerLogLoss:F6}");

            // Stage 2: retrain selected members on train+dev, reusing the
            // existing template artifact for its seed when the schema matches.
            var finalRuns = new Dictionary<int, List<RacePrediction>>();
            var finalMetrics = new Dictionary<int, RaceEvaluationMetrics>();
            foreach (var seed in selected.Seeds)
            {
                var cfg = seedConfigs.First(item => item.Seed == seed);
                TrainedModelRuntime? runtime = null;
                bool reused = false;
                if (seed == template.Seed &&
                    !string.IsNullOrWhiteSpace(template.ModelArtifact))
                {
                    var modelDirectory = configuration.GetValue<string>("Training:ModelDirectory");
                    var artifactPath = ModelArtifactStore.ResolveArtifactPath(modelDirectory, template.ModelArtifact);
                    if (File.Exists(artifactPath))
                    {
                        var existing = TrainedModelRuntime.TryLoad(artifactPath, out var loadStatus);
                        if (existing is not null &&
                            existing.MatchesFeatureSchema(full.FeatureKeys, full.FeatureDimensions))
                        {
                            runtime = existing;
                            reused = true;
                            log($"[multi] stage2 seed {seed}: reusing persisted template artifact {Path.GetFileName(artifactPath)}");
                        }
                        else
                        {
                            log($"[multi] stage2 seed {seed}: persisted artifact not reusable ({loadStatus}); retraining");
                        }
                    }
                }

                if (runtime is null)
                {
                    log($"[multi] stage2 seed {seed}: retraining on train+dev (epochs {cfg.Epochs}, temp {cfg.Temperature:F2})");
                    var parameter = BuildParameter(template, cfg);
                    var started = DateTime.UtcNow;
                    var result = trainer.Train(
                        parameter,
                        0,
                        1,
                        BuildTrainingOnly(full, trainDevRaces),
                        persistWeights: false,
                        temperatureOverride: (float)cfg.Temperature,
                        earlyStopOnValidation: false);
                    if (result.Model is null)
                    {
                        throw new InvalidOperationException($"Stage2 training for seed {seed} produced no model.");
                    }

                    runtime = TrainedModelRuntime.FromModel(result.Model, out var status)
                        ?? throw new InvalidOperationException($"Stage2 seed {seed} runtime invalid: {status}");
                    log($"[multi] stage2 seed {seed}: trained in {(DateTime.UtcNow - started).TotalMinutes:F1} min");
                }

                var predictions = ScoreRaces(runtime, testRaces);
                var metrics = EvaluatePredictions(new[] { predictions }, arithmeticCombination);
                finalRuns[seed] = predictions;
                finalMetrics[seed] = metrics;
                report.Members.Add(new MemberReport
                {
                    Seed = seed,
                    Epochs = cfg.Epochs,
                    Temperature = cfg.Temperature,
                    ReusedExistingArtifact = reused,
                    Dev = ToDto(stage1Metrics[seed]),
                    Test = ToDto(metrics)
                });
                log(
                    $"[multi] stage2 seed {seed}: test race LL {metrics.RaceLogLoss:F6}, top1 {metrics.Top1Accuracy:P2}, " +
                    $"top3 {metrics.Top3Accuracy:P2}, runner LL {metrics.RunnerLogLoss:F6}, Brier {metrics.Brier:F6}");
            }

            // Keep all subset dev rows for the report and attach selected test.
            foreach (var subset in allSubsets)
            {
                if (subset.Seeds.SequenceEqual(selected.Seeds))
                {
                    subset.Selected = true;
                }

                report.Subsets.Add(subset);
            }

            var combinedTest = EvaluatePredictions(
                selected.Seeds.Select(seed => finalRuns[seed]).ToList(),
                arithmeticCombination);
            report.SelectedSeeds.AddRange(selected.Seeds);
            report.SelectedDev = new EnsembleReport
            {
                Seeds = selected.Seeds.ToList(),
                Dev = selected.Dev,
                Selected = true
            };
            report.SelectedTest = new EnsembleReport
            {
                Seeds = selected.Seeds.ToList(),
                Test = ToDto(combinedTest),
                Selected = true
            };

            log(
                $"[multi] FINAL selected ensemble seeds [{string.Join(",", selected.Seeds)}]: " +
                $"test race LL {combinedTest.RaceLogLoss:F6}, top1 {combinedTest.Top1Accuracy:P2}, " +
                $"top3 {combinedTest.Top3Accuracy:P2}, runner LL {combinedTest.RunnerLogLoss:F6}, Brier {combinedTest.Brier:F6}");
            return report;
        }

        private static MLParameter BuildParameter(MLParameter template, SeedConfig cfg)
        {
            return new MLParameter
            {
                RunDate = DateTime.UtcNow,
                Units = template.Units,
                Layers = template.Layers,
                Dropout = template.Dropout,
                LearningRate = template.LearningRate,
                Epochs = Math.Max(1, cfg.Epochs),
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
                Seed = cfg.Seed
            };
        }

        private static HyperparameterTrainer.TrainingDataset BuildTrainingOnly(
            HyperparameterTrainer.TrainingDataset source,
            List<HyperparameterTrainer.RaceExample> races)
        {
            return new HyperparameterTrainer.TrainingDataset(
                races,
                new List<HyperparameterTrainer.RaceExample>(),
                source.FeatureKeys,
                source.FeatureDimensions,
                source.StringMaps,
                source.Normalization,
                source.FeatureIndices);
        }

        private static List<RacePrediction> ScoreRaces(
            TrainedModelRuntime runtime,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var output = new List<RacePrediction>(races.Count);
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

                var raceProbabilities = new double[indices.Count];
                var labels = new double[indices.Count];
                for (int k = 0; k < indices.Count; k++)
                {
                    raceProbabilities[k] = Math.Max(0d, probabilities[indices[k]]) / sum;
                    labels[k] = runners[indices[k]].FinishPosition == 1 ? 1d : 0d;
                }

                output.Add(new RacePrediction
                {
                    RaceId = race.RaceId,
                    Probabilities = raceProbabilities,
                    Labels = labels
                });
            }

            return output;
        }

        private static RaceEvaluationMetrics EvaluatePredictions(
            IReadOnlyList<IReadOnlyList<RacePrediction>> memberRuns,
            bool arithmeticCombination)
        {
            if (memberRuns.Count == 0)
            {
                return RaceEvaluationMetrics.Empty;
            }

            int raceCount = memberRuns[0].Count;
            var raceIds = new List<int>();
            var predictions = new List<float>();
            var labels = new List<float>();
            for (int raceIndex = 0; raceIndex < raceCount; raceIndex++)
            {
                var reference = memberRuns[0][raceIndex];
                int runnerCount = reference.Probabilities.Length;
                int memberCount = memberRuns.Count;
                var combined = new double[runnerCount];
                if (arithmeticCombination)
                {
                    foreach (var run in memberRuns)
                    {
                        if (raceIndex >= run.Count)
                        {
                            continue;
                        }

                        var race = run[raceIndex];
                        int count = Math.Min(runnerCount, race.Probabilities.Length);
                        for (int k = 0; k < count; k++)
                        {
                            combined[k] += Math.Max(0d, race.Probabilities[k]);
                        }
                    }

                    for (int k = 0; k < runnerCount; k++)
                    {
                        combined[k] /= Math.Max(1, memberCount);
                    }
                }
                else
                {
                    var combinedLogs = new double[runnerCount];
                    foreach (var run in memberRuns)
                    {
                        if (raceIndex >= run.Count)
                        {
                            continue;
                        }

                        var race = run[raceIndex];
                        int count = Math.Min(runnerCount, race.Probabilities.Length);
                        for (int k = 0; k < count; k++)
                        {
                            combinedLogs[k] += Math.Log(Math.Max(race.Probabilities[k], 1e-12));
                        }
                    }

                    double max = double.NegativeInfinity;
                    var logs = new double[runnerCount];
                    for (int k = 0; k < runnerCount; k++)
                    {
                        logs[k] = combinedLogs[k] / Math.Max(1, memberCount);
                        if (logs[k] > max)
                        {
                            max = logs[k];
                        }
                    }

                    for (int k = 0; k < runnerCount; k++)
                    {
                        combined[k] = Math.Exp(logs[k] - max);
                    }
                }

                double sum = 0;
                for (int k = 0; k < runnerCount; k++)
                {
                    sum += combined[k];
                }

                if (sum <= 0 || !double.IsFinite(sum))
                {
                    continue;
                }

                for (int k = 0; k < runnerCount; k++)
                {
                    raceIds.Add(reference.RaceId);
                    predictions.Add((float)(combined[k] / sum));
                    labels.Add((float)(k < reference.Labels.Length ? reference.Labels[k] : 0d));
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static MetricsDto ToDto(RaceEvaluationMetrics metrics)
        {
            return new MetricsDto
            {
                RaceLogLoss = metrics.RaceLogLoss,
                Top1Accuracy = metrics.Top1Accuracy,
                Top3Accuracy = metrics.Top3Accuracy,
                RunnerLogLoss = metrics.RunnerLogLoss,
                Brier = metrics.Brier,
                RaceCount = metrics.RaceCount,
                RunnerCount = metrics.RunnerCount
            };
        }
    }
}
