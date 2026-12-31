using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Dev-only A/B screen for MLP training/architecture changes
    /// (cosine learning-rate decay, LayerNorm + residual connections, longer
    /// epoch budget). Test is untouched in screen mode; --confirm trains one
    /// named candidate and reports test once, using the same split. Nothing is
    /// persisted or activated.
    /// </summary>
    public static class ModelArchitectureBenchmark
    {
        public sealed class MetricsDto
        {
            public double RaceLogLoss { get; init; }
            public double RunnerLogLoss { get; init; }
            public double Brier { get; init; }
            public double Top1Accuracy { get; init; }
            public double Top3Accuracy { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
        }

        public sealed class CandidateReport
        {
            public string Name { get; init; } = string.Empty;
            public int Units { get; init; }
            public int Layers { get; init; }
            public double Dropout { get; init; }
            public double LearningRate { get; init; }
            public double L2WeightDecay { get; init; }
            public bool LayerNormalization { get; init; }
            public bool ResidualConnections { get; init; }
            public string LearningRateSchedule { get; init; } = "constant";
            public int Epochs { get; init; }
            public int? BestEpoch { get; init; }
            public double Temperature { get; init; }
            public double MarketOffsetScale { get; init; }
            public double TrainRaceLogLoss { get; init; }
            public MetricsDto? Dev { get; init; }
            public MetricsDto? Test { get; init; }
            public Dictionary<string, MetricsDto> DevByRaceType { get; init; } = new();
            public Dictionary<string, MetricsDto> DevBySurface { get; init; } = new();
            public double ElapsedMinutes { get; init; }
        }

        public sealed class Report
        {
            public int TemplateParameterId { get; init; }
            public int Seed { get; init; }
            public string Mode { get; init; } = "screen";
            public DateTime TrainingStart { get; init; }
            public DateTime DevStart { get; init; }
            public DateTime DevEnd { get; init; }
            public DateTime TestStart { get; init; }
            public DateTime TestEnd { get; init; }
            public int FeatureCount { get; init; }
            public string FeatureBlocks { get; init; } = string.Empty;
            public int TrainRaces { get; init; }
            public int DevRaces { get; init; }
            public int TestRaces { get; init; }
            public MetricsDto? DevFairMarket { get; init; }
            public MetricsDto? DevSp { get; init; }
            public MetricsDto? TestFairMarket { get; init; }
            public MetricsDto? TestSp { get; init; }
            public List<CandidateReport> Candidates { get; init; } = new();
        }

        private sealed class CandidateSpec
        {
            public string Name { get; init; } = string.Empty;
            public bool LayerNormalization { get; init; }
            public bool ResidualConnections { get; init; }
            public string LearningRateSchedule { get; init; } = "constant";
            public int MaxEpochs { get; init; } = 14;
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            int? epochsOverride,
            string? confirmCandidate,
            IReadOnlyList<string>? candidateFilter,
            int seed,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var trainingStart = template.TrainingStartDate?.Date
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")?.Date
                ?? new DateTime(2017, 1, 1);
            DateTime devStart;
            DateTime devEnd;
            DateTime testStart;
            DateTime testEnd;
            HashSet<int> trainIds;
            HashSet<int> devIds;
            HashSet<int> testIds;
            if (template.DevStartDate.HasValue &&
                template.DevEndDate.HasValue &&
                template.TestStartDate.HasValue &&
                template.TestEndDate.HasValue)
            {
                devStart = template.DevStartDate.Value.Date;
                devEnd = template.DevEndDate.Value.Date;
                testStart = template.TestStartDate.Value.Date;
                testEnd = template.TestEndDate.Value.Date;
                trainIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(
                    trainingStart,
                    devStart.AddDays(-1)));
                devIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(devStart, devEnd));
                testIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(testStart, testEnd));
            }
            else
            {
                var all = repository.GetRaceIdsWithOpeningPrice(trainingStart, DateTime.Today);
                double testFraction = configuration.GetValue<double?>("Training:TestFraction") ?? 0.10;
                double devFraction = configuration.GetValue<double?>("Training:DevFraction") ?? 0.10;
                int testCount = Math.Max(1, (int)Math.Round(all.Count * testFraction));
                int devCount = Math.Max(1, (int)Math.Round(all.Count * devFraction));
                int testStartIndex = all.Count - testCount;
                int devStartIndex = testStartIndex - devCount;
                trainIds = new HashSet<int>(all.Take(devStartIndex));
                devIds = new HashSet<int>(all.Skip(devStartIndex).Take(devCount));
                testIds = new HashSet<int>(all.Skip(testStartIndex));
                devStart = repository.GetRaceDate(all[devStartIndex])?.Date ?? trainingStart;
                devEnd = repository.GetRaceDate(all[testStartIndex - 1])?.Date ?? devStart;
                testStart = repository.GetRaceDate(all[testStartIndex])?.Date ?? devEnd;
                testEnd = repository.GetRaceDate(all[^1])?.Date ?? testStart;
            }

            if (trainIds.Count == 0 || devIds.Count == 0 || testIds.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Architecture split is empty: train={trainIds.Count}, dev={devIds.Count}, test={testIds.Count}.");
            }

            bool requirePreOffPrice = configuration.GetValue<bool?>("Training:RequirePreOffPrice") ?? true;
            bool keepUnpriced = configuration.GetValue<bool?>("Training:KeepUnpricedRunners") ?? false;
            int maxEpochs = Math.Max(
                6,
                epochsOverride ?? configuration.GetValue<int?>("Training:ArchitectureScreenEpochs") ?? 14);
            var baseConfigBuilder = new ConfigurationBuilder().AddConfiguration(configuration);
            if (!string.IsNullOrWhiteSpace(template.FeatureBlocks))
            {
                baseConfigBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = template.FeatureBlocks
                });
            }
            var baseConfig = baseConfigBuilder.Build();
            var baseTrainer = new HyperparameterTrainer(baseConfig);
            var blocks = baseTrainer.EnabledFeatureBlocks;
            var allIds = new HashSet<int>(trainIds);
            allIds.UnionWith(devIds);
            allIds.UnionWith(testIds);

            log(
                $"[arch] template {template.Id}, train {trainIds.Count}, dev {devIds.Count}, test {testIds.Count}, " +
                $"epoch cap {maxEpochs}, seed {seed}");
            var full = baseTrainer.LoadEncodedTrainingDataset(
                includeRaceIds: allIds,
                includeIdentifiers: true,
                minimumRaceDate: null,
                requireMarketPrice: requirePreOffPrice && !keepUnpriced,
                metadataRaceIds: trainIds,
                marketBlind: false);
            var devView = HyperparameterTrainer.SplitDataset(full, trainIds, devIds);
            var allRaces = full.Races.OrderBy(race => race.RaceDate).ThenBy(race => race.RaceId).ToList();
            var devRaces = allRaces.Where(race => devIds.Contains(race.RaceId)).ToList();
            var testRaces = allRaces.Where(race => testIds.Contains(race.RaceId)).ToList();
            log($"[arch] encoded {full.FeatureCount} dimensions; train rows {devView.TrainingRaces.Sum(r => r.Runners.Count)}");

            var fairDev = EvaluateMarketBaseline(devRaces, useStartingPrice: false);
            var spDev = EvaluateMarketBaseline(devRaces, useStartingPrice: true);
            var fairTest = EvaluateMarketBaseline(testRaces, useStartingPrice: false);
            var spTest = EvaluateMarketBaseline(testRaces, useStartingPrice: true);

            var specs = new List<CandidateSpec>
            {
                new() { Name = "Baseline", MaxEpochs = maxEpochs },
                new() { Name = "Cosine", LearningRateSchedule = "cosine", MaxEpochs = maxEpochs },
                new()
                {
                    Name = "ResidualNorm",
                    LayerNormalization = true,
                    ResidualConnections = true,
                    MaxEpochs = maxEpochs
                },
                new()
                {
                    Name = "ResidualNormCosine",
                    LayerNormalization = true,
                    ResidualConnections = true,
                    LearningRateSchedule = "cosine",
                    MaxEpochs = maxEpochs
                }
            };
            if (candidateFilter is { Count: > 0 })
            {
                var wanted = new HashSet<string>(candidateFilter, StringComparer.OrdinalIgnoreCase);
                specs = specs.Where(spec => wanted.Contains(spec.Name)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(confirmCandidate))
            {
                specs = specs
                    .Where(spec => string.Equals(spec.Name, confirmCandidate.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (specs.Count == 0)
                {
                    // A confirm run for a filtered-out candidate should still
                    // work: rebuild the full list and match by name.
                    specs = AllSpecs(maxEpochs)
                        .Where(spec => string.Equals(spec.Name, confirmCandidate.Trim(), StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }
                if (specs.Count == 0)
                {
                    throw new InvalidOperationException($"Unknown candidate '{confirmCandidate}'.");
                }
            }

            var report = new Report
            {
                TemplateParameterId = template.Id,
                Seed = seed,
                Mode = string.IsNullOrWhiteSpace(confirmCandidate) ? "screen" : "confirm",
                TrainingStart = trainingStart,
                DevStart = devStart,
                DevEnd = devEnd,
                TestStart = testStart,
                TestEnd = testEnd,
                FeatureCount = full.FeatureCount,
                FeatureBlocks = FeatureBlockNames.Format(blocks),
                TrainRaces = trainIds.Count,
                DevRaces = devIds.Count,
                TestRaces = testIds.Count,
                DevFairMarket = ToDto(fairDev),
                DevSp = ToDto(spDev),
                TestFairMarket = string.IsNullOrWhiteSpace(confirmCandidate) ? null : ToDto(fairTest),
                TestSp = string.IsNullOrWhiteSpace(confirmCandidate) ? null : ToDto(spTest)
            };

            foreach (var spec in specs)
            {
                var started = DateTime.UtcNow;
                var overrides = new Dictionary<string, string?>
                {
                    ["Training:LayerNormalization"] = spec.LayerNormalization ? "true" : "false",
                    ["Training:ResidualConnections"] = spec.ResidualConnections ? "true" : "false",
                    ["Training:LearningRateSchedule"] = spec.LearningRateSchedule
                };
                var config = new ConfigurationBuilder()
                    .AddConfiguration(baseConfig)
                    .AddInMemoryCollection(overrides)
                    .Build();
                var trainer = new HyperparameterTrainer(config);
                var parameter = MLParameterCloner.CloneParameter(template, seed);
                parameter.Id = 0;
                parameter.RunDate = DateTime.UtcNow;
                parameter.Units = template.Units > 0 ? template.Units : 128;
                parameter.Layers = template.Layers > 0 ? template.Layers : 2;
                parameter.Dropout = template.Dropout;
                parameter.LearningRate = template.LearningRate;
                parameter.Epochs = spec.MaxEpochs;
                parameter.RaceBatchSize = template.RaceBatchSize ?? 128;
                parameter.Folds = 1;
                parameter.Fold = null;
                parameter.Objective = "RaceSoftmax";
                parameter.NormalizationMode = "PerRaceSoftmax";
                parameter.FeatureBlocks = FeatureBlockNames.Format(trainer.EnabledFeatureBlocks);
                parameter.MarketBlind = false;

                log(
                    $"[arch] {spec.Name}: lr={parameter.LearningRate}, schedule={spec.LearningRateSchedule}, " +
                    $"layernorm={spec.LayerNormalization}, residual={spec.ResidualConnections}, maxEpochs={spec.MaxEpochs}");
                var result = trainer.Train(
                    parameter,
                    0,
                    1,
                    devView,
                    persistWeights: false,
                    earlyStopOnValidation: true);
                var devMetrics = RaceMetrics.Compute(
                    result.ValidationRaceIds,
                    result.ValidationPredictions,
                    result.ValidationLabels);
                var candidateReport = new CandidateReport
                {
                    Name = spec.Name,
                    Units = parameter.Units,
                    Layers = parameter.Layers,
                    Dropout = parameter.Dropout,
                    LearningRate = parameter.LearningRate,
                    L2WeightDecay = config.GetValue<double?>("Training:L2WeightDecay") ?? 0d,
                    LayerNormalization = spec.LayerNormalization,
                    ResidualConnections = spec.ResidualConnections,
                    LearningRateSchedule = spec.LearningRateSchedule,
                    Epochs = spec.MaxEpochs,
                    BestEpoch = result.BestEpoch,
                    Temperature = result.ValidationTemperature,
                    MarketOffsetScale = result.MarketOffsetScale,
                    TrainRaceLogLoss = result.TrainRaceLogLoss,
                    Dev = ToDto(devMetrics),
                    DevByRaceType = SegmentMetrics(result, devRaces, race => string.IsNullOrWhiteSpace(race.RaceType) ? "Unknown" : race.RaceType!),
                    DevBySurface = SegmentMetrics(result, devRaces, race => string.IsNullOrWhiteSpace(race.Surface) ? "Unknown" : race.Surface!),
                    ElapsedMinutes = (DateTime.UtcNow - started).TotalMinutes
                };

                if (!string.IsNullOrWhiteSpace(confirmCandidate))
                {
                    if (result.Model is null)
                    {
                        throw new InvalidOperationException($"{spec.Name} produced no model.");
                    }
                    result.Model.ProbabilityExponent = 1f;
                    var runtime = TrainedModelRuntime.FromModel(result.Model, out var status)
                        ?? throw new InvalidOperationException($"{spec.Name} runtime invalid: {status}");
                    var testPredictions = new List<float>();
                    var testLabels = new List<float>();
                    var testRaceIds = new List<int>();
                    foreach (var race in testRaces)
                    {
                        if (!runtime.TryPredictEncodedRace(race.Runners, out var probabilities) ||
                            probabilities.Length != race.Runners.Count)
                        {
                            throw new InvalidOperationException(
                                $"Could not score test race {race.RaceId} with {spec.Name}.");
                        }
                        foreach (var runner in race.Runners)
                        {
                            testRaceIds.Add(race.RaceId);
                            testLabels.Add(runner.Label);
                        }
                        testPredictions.AddRange(probabilities.Select(value => (float)value));
                    }
                    var testMetrics = RaceMetrics.Compute(testRaceIds, testPredictions, testLabels);
                    candidateReport = new CandidateReport
                    {
                        Name = candidateReport.Name,
                        Units = candidateReport.Units,
                        Layers = candidateReport.Layers,
                        Dropout = candidateReport.Dropout,
                        LearningRate = candidateReport.LearningRate,
                        L2WeightDecay = candidateReport.L2WeightDecay,
                        LayerNormalization = candidateReport.LayerNormalization,
                        ResidualConnections = candidateReport.ResidualConnections,
                        LearningRateSchedule = candidateReport.LearningRateSchedule,
                        Epochs = candidateReport.Epochs,
                        BestEpoch = candidateReport.BestEpoch,
                        Temperature = candidateReport.Temperature,
                        MarketOffsetScale = candidateReport.MarketOffsetScale,
                        TrainRaceLogLoss = candidateReport.TrainRaceLogLoss,
                        Dev = candidateReport.Dev,
                        Test = ToDto(testMetrics),
                        DevByRaceType = candidateReport.DevByRaceType,
                        DevBySurface = candidateReport.DevBySurface,
                        ElapsedMinutes = candidateReport.ElapsedMinutes
                    };
                }

                report.Candidates.Add(candidateReport);
                log(
                    $"[arch] {spec.Name}: dev race LL {candidateReport.Dev?.RaceLogLoss:F5}, " +
                    $"top1 {candidateReport.Dev?.Top1Accuracy:P2}, top3 {candidateReport.Dev?.Top3Accuracy:P2}, " +
                    $"runner LL {candidateReport.Dev?.RunnerLogLoss:F5}, best epoch {candidateReport.BestEpoch}, " +
                    $"temp {candidateReport.Temperature:F3}, {candidateReport.ElapsedMinutes:F1} min" +
                    (candidateReport.Test is null
                        ? string.Empty
                        : $", test race LL {candidateReport.Test.RaceLogLoss:F5}"));
            }

            return report;
        }

        private static List<CandidateSpec> AllSpecs(int maxEpochs) => new()
        {
            new() { Name = "Baseline", MaxEpochs = maxEpochs },
            new() { Name = "Cosine", LearningRateSchedule = "cosine", MaxEpochs = maxEpochs },
            new()
            {
                Name = "ResidualNorm",
                LayerNormalization = true,
                ResidualConnections = true,
                MaxEpochs = maxEpochs
            },
            new()
            {
                Name = "ResidualNormCosine",
                LayerNormalization = true,
                ResidualConnections = true,
                LearningRateSchedule = "cosine",
                MaxEpochs = maxEpochs
            }
        };

        private static MetricsDto ToDto(RaceEvaluationMetrics metrics) => new()
        {
            RaceLogLoss = metrics.RaceLogLoss,
            RunnerLogLoss = metrics.RunnerLogLoss,
            Brier = metrics.Brier,
            Top1Accuracy = metrics.Top1Accuracy,
            Top3Accuracy = metrics.Top3Accuracy,
            RaceCount = metrics.RaceCount,
            RunnerCount = metrics.RunnerCount
        };

        private static RaceEvaluationMetrics EvaluateMarketBaseline(
            IReadOnlyList<HyperparameterTrainer.RaceExample> races,
            bool useStartingPrice)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var race in races)
            {
                if (race.Runners.Count == 0) continue;
                if (useStartingPrice)
                {
                    var prices = race.Runners.Select(runner => runner.StartingPriceDecimal).ToArray();
                    var probabilities = MarketBookProbabilities.FromDecimalPrices(prices);
                    double sum = probabilities.Sum();
                    for (int i = 0; i < race.Runners.Count; i++)
                    {
                        raceIds.Add(race.RaceId);
                        labels.Add(race.Runners[i].Label);
                        predictions.Add((float)(sum > double.Epsilon
                            ? probabilities[i] / sum
                            : 1d / race.Runners.Count));
                    }
                }
                else
                {
                    double sum = race.Runners.Sum(runner => Math.Max(0d, (double)runner.MarketProbability));
                    for (int i = 0; i < race.Runners.Count; i++)
                    {
                        raceIds.Add(race.RaceId);
                        labels.Add(race.Runners[i].Label);
                        predictions.Add((float)(sum > double.Epsilon
                            ? Math.Max(0d, (double)race.Runners[i].MarketProbability) / sum
                            : 1d / race.Runners.Count));
                    }
                }
            }
            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static Dictionary<string, MetricsDto> SegmentMetrics(
            HyperparameterTrainer.TrainingResult result,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races,
            Func<HyperparameterTrainer.RaceExample, string> keySelector)
        {
            var raceKeys = races.ToDictionary(
                race => race.RaceId,
                keySelector);
            var grouped = new Dictionary<string, (List<int> RaceIds, List<float> Predictions, List<float> Labels)>();
            int count = Math.Min(
                result.ValidationRaceIds.Count,
                Math.Min(result.ValidationPredictions.Count, result.ValidationLabels.Count));
            for (int i = 0; i < count; i++)
            {
                if (!raceKeys.TryGetValue(result.ValidationRaceIds[i], out var key))
                {
                    continue;
                }
                if (!grouped.TryGetValue(key, out var bundle))
                {
                    bundle = (new List<int>(), new List<float>(), new List<float>());
                    grouped[key] = bundle;
                }
                bundle.RaceIds.Add(result.ValidationRaceIds[i]);
                bundle.Predictions.Add(result.ValidationPredictions[i]);
                bundle.Labels.Add(result.ValidationLabels[i]);
            }

            var output = new Dictionary<string, MetricsDto>();
            foreach (var pair in grouped)
            {
                output[pair.Key] = ToDto(RaceMetrics.Compute(
                    pair.Value.RaceIds,
                    pair.Value.Predictions,
                    pair.Value.Labels));
            }
            return output;
        }
    }
}
