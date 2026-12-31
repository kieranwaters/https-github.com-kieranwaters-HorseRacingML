using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Chronological A/B benchmark for the two-stage (Benter-style) idea:
    /// compares a market-aware RaceSoftmax MLP, a market-blind fundamental
    /// MLP, the no-vig decision-time market and starting prices, then fits
    /// log-linear blends on dev and reports them once on test.
    ///
    /// Models train on the train window only. Dev is used for early stopping,
    /// temperature and blend weights; test is scored once and never used to
    /// choose a candidate. Nothing is persisted or activated.
    /// </summary>
    public static class BenterTwoStageBenchmark
    {
        public sealed class MetricsDto
        {
            public double RaceLogLoss { get; init; }
            public double RunnerLogLoss { get; init; }
            public double Brier { get; init; }
            public double Top1Accuracy { get; init; }
            public double Top3Accuracy { get; init; }
            public double PseudoR2 { get; init; }
            public double? DeltaR2VsMarket { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
        }

        public sealed class BlendWeights
        {
            public double AwareWeight { get; init; }
            public double BlindWeight { get; init; }
            public double MarketWeight { get; init; }
        }

        public sealed class Report
        {
            public int TemplateParameterId { get; init; }
            public int Seed { get; init; }
            public int Epochs { get; init; }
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
            public int TrainRows { get; init; }
            public int DevRows { get; init; }
            public int TestRows { get; init; }
            public int? AwareBestEpoch { get; init; }
            public int? BlindBestEpoch { get; init; }
            public double AwareTemperature { get; init; }
            public double BlindTemperature { get; init; }
            public double AwareMarketOffsetScale { get; init; }
            public string? TrainStartDate { get; init; }
            public MetricsDto? DevAware { get; init; }
            public MetricsDto? TestAware { get; init; }
            public MetricsDto? DevBlind { get; init; }
            public MetricsDto? TestBlind { get; init; }
            public MetricsDto? DevMarket { get; init; }
            public MetricsDto? TestMarket { get; init; }
            public MetricsDto? DevSp { get; init; }
            public MetricsDto? TestSp { get; init; }
            public MetricsDto? DevAwareMarketBlend { get; init; }
            public MetricsDto? TestAwareMarketBlend { get; init; }
            public MetricsDto? DevBlindMarketBlend { get; init; }
            public MetricsDto? TestBlindMarketBlend { get; init; }
            public MetricsDto? DevThreeWayBlend { get; init; }
            public MetricsDto? TestThreeWayBlend { get; init; }
            public BlendWeights AwareMarketWeights { get; init; } = new();
            public BlendWeights BlindMarketWeights { get; init; } = new();
            public BlendWeights ThreeWayWeights { get; init; } = new();
        }

        private sealed class ScoredVariant
        {
            public TrainedModelRuntime Runtime { get; init; } = null!;
            public int? BestEpoch { get; init; }
            public double Temperature { get; init; }
            public double MarketOffsetScale { get; init; }
            public Dictionary<int, double[]> DevPredictions { get; init; } = new();
            public Dictionary<int, double[]> TestPredictions { get; init; } = new();
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            MLParameter template,
            int? epochsOverride,
            int seed,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var trainingStart = template.TrainingStartDate?.Date
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")?.Date
                ?? new DateTime(2017, 1, 1);
            var allRaceIds = repository.GetRaceIdsWithOpeningPrice(trainingStart, DateTime.Today);
            if (allRaceIds.Count < 200)
            {
                throw new InvalidOperationException(
                    $"Not enough eligible races from {trainingStart:yyyy-MM-dd} for the Benter benchmark.");
            }

            DateTime devStartDate;
            DateTime devEndDate;
            DateTime testStartDate;
            DateTime testEndDate;
            var trainIds = new HashSet<int>();
            var devIds = new HashSet<int>();
            var testIds = new HashSet<int>();
            if (template.DevStartDate.HasValue &&
                template.DevEndDate.HasValue &&
                template.TestStartDate.HasValue &&
                template.TestEndDate.HasValue)
            {
                devStartDate = template.DevStartDate.Value.Date;
                devEndDate = template.DevEndDate.Value.Date;
                testStartDate = template.TestStartDate.Value.Date;
                testEndDate = template.TestEndDate.Value.Date;
                trainIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(
                    trainingStart,
                    devStartDate.AddDays(-1)));
                devIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(
                    devStartDate,
                    devEndDate));
                testIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(
                    testStartDate,
                    testEndDate));
            }
            else
            {
                double devFraction = Math.Clamp(
                    configuration.GetValue<double?>("Training:DevFraction") ?? 0.10,
                    0.01,
                    0.40);
                double testFraction = Math.Clamp(
                    configuration.GetValue<double?>("Training:TestFraction") ?? 0.10,
                    0.01,
                    0.40);
                int testCount = Math.Max(1, (int)Math.Round(allRaceIds.Count * testFraction));
                int devCount = Math.Max(1, (int)Math.Round(allRaceIds.Count * devFraction));
                if (testCount + devCount >= allRaceIds.Count)
                {
                    devCount = Math.Max(1, (allRaceIds.Count - testCount) / 2);
                }

                int testStartIndex = allRaceIds.Count - testCount;
                int devStartIndex = testStartIndex - devCount;
                foreach (int raceId in allRaceIds.Take(devStartIndex)) trainIds.Add(raceId);
                foreach (int raceId in allRaceIds.Skip(devStartIndex).Take(devCount)) devIds.Add(raceId);
                foreach (int raceId in allRaceIds.Skip(testStartIndex)) testIds.Add(raceId);
                devStartDate = repository.GetRaceDate(allRaceIds[devStartIndex])?.Date ?? trainingStart;
                devEndDate = repository.GetRaceDate(allRaceIds[testStartIndex - 1])?.Date ?? devStartDate;
                testStartDate = repository.GetRaceDate(allRaceIds[testStartIndex])?.Date ?? devEndDate;
                testEndDate = repository.GetRaceDate(allRaceIds[^1])?.Date ?? testStartDate;
            }

            if (trainIds.Count == 0 || devIds.Count == 0 || testIds.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Benter split is empty: train={trainIds.Count}, dev={devIds.Count}, test={testIds.Count}.");
            }

            bool requirePreOffPrice = configuration.GetValue<bool?>("Training:RequirePreOffPrice") ?? true;
            bool keepUnpriced = configuration.GetValue<bool?>("Training:KeepUnpricedRunners") ?? false;
            int epochs = Math.Max(
                1,
                epochsOverride ?? Math.Max(8, template.Epochs > 0 ? template.Epochs : 10));
            var activeBlocks = FeatureBlockNames.Parse(
                template.FeatureBlocks,
                trainer.EnabledFeatureBlocks);
            log(
                $"[benter] template {template.Id}, train {trainIds.Count} dev {devIds.Count} test {testIds.Count} races " +
                $"({devStartDate:yyyy-MM-dd}..{devEndDate:yyyy-MM-dd}, test {testStartDate:yyyy-MM-dd}..{testEndDate:yyyy-MM-dd}), " +
                $"epochs {epochs}, seed {seed}");

            var fullIds = new HashSet<int>(trainIds);
            fullIds.UnionWith(devIds);
            fullIds.UnionWith(testIds);
            var full = trainer.LoadEncodedTrainingDataset(
                includeRaceIds: fullIds,
                includeIdentifiers: true,
                minimumRaceDate: null,
                requireMarketPrice: requirePreOffPrice && !keepUnpriced,
                metadataRaceIds: trainIds,
                marketBlind: false);
            var devView = HyperparameterTrainer.SplitDataset(full, trainIds, devIds);
            var allRaces = full.Races.OrderBy(race => race.RaceDate).ThenBy(race => race.RaceId).ToList();
            var devRaces = allRaces.Where(race => devIds.Contains(race.RaceId)).ToList();
            var testRaces = allRaces.Where(race => testIds.Contains(race.RaceId)).ToList();
            int trainRows = devView.TrainingRaces.Sum(race => race.Runners.Count);
            int devRows = devRaces.Sum(race => race.Runners.Count);
            int testRows = testRaces.Sum(race => race.Runners.Count);
            log(
                $"[benter] encoded {full.FeatureCount} dimensions; rows train {trainRows}, dev {devRows}, test {testRows}");

            var aware = TrainVariant(
                configuration,
                trainer,
                template,
                devView,
                devRaces,
                testRaces,
                epochs,
                seed,
                marketBlind: false,
                log,
                "aware");
            var blind = TrainVariant(
                configuration,
                trainer,
                template,
                devView,
                devRaces,
                testRaces,
                epochs,
                seed,
                marketBlind: true,
                log,
                "blind");

            var devExamples = devRaces.SelectMany(race => race.Runners).ToList();
            var devRaceIds = FlattenRaceIds(devRaces);
            var devLabels = devExamples.Select(runner => runner.Label).ToList();
            var testExamples = testRaces.SelectMany(race => race.Runners).ToList();
            var testRaceIds = FlattenRaceIds(testRaces);
            var testLabels = testExamples.Select(runner => runner.Label).ToList();

            var awareDev = FlattenPredictions(aware.DevPredictions, devRaces);
            var awareTest = FlattenPredictions(aware.TestPredictions, testRaces);
            var blindDev = FlattenPredictions(blind.DevPredictions, devRaces);
            var blindTest = FlattenPredictions(blind.TestPredictions, testRaces);
            var marketDev = BuildMarketProbabilities(devRaces);
            var marketTest = BuildMarketProbabilities(testRaces);
            var spDev = BuildStartingPriceProbabilities(devRaces);
            var spTest = BuildStartingPriceProbabilities(testRaces);

            var awareWeights = MarketBlendCalibration.Fit(
                awareDev,
                devLabels,
                devRaceIds,
                devExamples);
            var awareDevBlend = MarketBlendCalibration.ApplyFullField(
                awareDev,
                devRaceIds,
                devExamples,
                awareWeights.ModelWeight,
                awareWeights.MarketWeight);
            var awareTestBlend = MarketBlendCalibration.ApplyFullField(
                awareTest,
                testRaceIds,
                testExamples,
                awareWeights.ModelWeight,
                awareWeights.MarketWeight);

            var blindWeights = MarketBlendCalibration.Fit(
                blindDev,
                devLabels,
                devRaceIds,
                devExamples);
            var blindDevBlend = MarketBlendCalibration.ApplyFullField(
                blindDev,
                devRaceIds,
                devExamples,
                blindWeights.ModelWeight,
                blindWeights.MarketWeight);
            var blindTestBlend = MarketBlendCalibration.ApplyFullField(
                blindTest,
                testRaceIds,
                testExamples,
                blindWeights.ModelWeight,
                blindWeights.MarketWeight);

            var threeWay = FitThreeWayBlend(
                awareDev,
                blindDev,
                devRaceIds,
                devLabels,
                devExamples);
            var threeWayDevProbs = ApplyThreeWayBlend(
                awareDev,
                blindDev,
                devRaceIds,
                devExamples,
                threeWay);
            var threeWayTestProbs = ApplyThreeWayBlend(
                awareTest,
                blindTest,
                testRaceIds,
                testExamples,
                threeWay);

            var report = new Report
            {
                TemplateParameterId = template.Id,
                Seed = seed,
                Epochs = epochs,
                TrainingStart = trainingStart,
                DevStart = devStartDate,
                DevEnd = devEndDate,
                TestStart = testStartDate,
                TestEnd = testEndDate,
                FeatureCount = full.FeatureCount,
                FeatureBlocks = FeatureBlockNames.Format(activeBlocks),
                TrainRaces = trainIds.Count,
                DevRaces = devIds.Count,
                TestRaces = testIds.Count,
                TrainRows = trainRows,
                DevRows = devRows,
                TestRows = testRows,
                AwareBestEpoch = aware.BestEpoch,
                BlindBestEpoch = blind.BestEpoch,
                AwareTemperature = aware.Temperature,
                BlindTemperature = blind.Temperature,
                AwareMarketOffsetScale = aware.MarketOffsetScale,
                DevAware = Metric(devRaceIds, awareDev, devLabels, marketDev),
                TestAware = Metric(testRaceIds, awareTest, testLabels, marketTest),
                DevBlind = Metric(devRaceIds, blindDev, devLabels, marketDev),
                TestBlind = Metric(testRaceIds, blindTest, testLabels, marketTest),
                DevMarket = Metric(devRaceIds, marketDev, devLabels, marketDev),
                TestMarket = Metric(testRaceIds, marketTest, testLabels, marketTest),
                DevSp = Metric(devRaceIds, spDev, devLabels, marketDev),
                TestSp = Metric(testRaceIds, spTest, testLabels, marketTest),
                DevAwareMarketBlend = Metric(devRaceIds, awareDevBlend, devLabels, marketDev),
                TestAwareMarketBlend = Metric(testRaceIds, awareTestBlend, testLabels, marketTest),
                DevBlindMarketBlend = Metric(devRaceIds, blindDevBlend, devLabels, marketDev),
                TestBlindMarketBlend = Metric(testRaceIds, blindTestBlend, testLabels, marketTest),
                DevThreeWayBlend = Metric(devRaceIds, threeWayDevProbs, devLabels, marketDev),
                TestThreeWayBlend = Metric(testRaceIds, threeWayTestProbs, testLabels, marketTest),
                AwareMarketWeights = new BlendWeights
                {
                    AwareWeight = awareWeights.ModelWeight,
                    MarketWeight = awareWeights.MarketWeight
                },
                BlindMarketWeights = new BlendWeights
                {
                    BlindWeight = blindWeights.ModelWeight,
                    MarketWeight = blindWeights.MarketWeight
                },
                ThreeWayWeights = threeWay
            };

            log(
                $"[benter] dev race LL: aware {report.DevAware?.RaceLogLoss:F5}, blind {report.DevBlind?.RaceLogLoss:F5}, " +
                $"fair market {report.DevMarket?.RaceLogLoss:F5}, SP {report.DevSp?.RaceLogLoss:F5}; " +
                $"aware+market {report.DevAwareMarketBlend?.RaceLogLoss:F5} (a={awareWeights.ModelWeight:F2}, b={awareWeights.MarketWeight:F2}), " +
                $"blind+market {report.DevBlindMarketBlend?.RaceLogLoss:F5} (a={blindWeights.ModelWeight:F2}, b={blindWeights.MarketWeight:F2}), " +
                $"3-way {report.DevThreeWayBlend?.RaceLogLoss:F5}");
            log(
                $"[benter] test race LL: aware {report.TestAware?.RaceLogLoss:F5}, blind {report.TestBlind?.RaceLogLoss:F5}, " +
                $"fair market {report.TestMarket?.RaceLogLoss:F5}, SP {report.TestSp?.RaceLogLoss:F5}; " +
                $"aware+market {report.TestAwareMarketBlend?.RaceLogLoss:F5}, blind+market {report.TestBlindMarketBlend?.RaceLogLoss:F5}, " +
                $"3-way {report.TestThreeWayBlend?.RaceLogLoss:F5}");
            log(
                $"[benter] test top1/top3: aware {report.TestAware?.Top1Accuracy:P2}/{report.TestAware?.Top3Accuracy:P2}, " +
                $"blind {report.TestBlind?.Top1Accuracy:P2}/{report.TestBlind?.Top3Accuracy:P2}, " +
                $"SP {report.TestSp?.Top1Accuracy:P2}/{report.TestSp?.Top3Accuracy:P2}, " +
                $"3-way {report.TestThreeWayBlend?.Top1Accuracy:P2}/{report.TestThreeWayBlend?.Top3Accuracy:P2}");
            log(
                $"[benter] 3-way weights: aware={threeWay.AwareWeight:F4}, blind={threeWay.BlindWeight:F4}, market={threeWay.MarketWeight:F4}");
            return report;
        }

        private static ScoredVariant TrainVariant(
            IConfiguration configuration,
            HyperparameterTrainer trainer,
            MLParameter template,
            HyperparameterTrainer.TrainingDataset trainDevView,
            IReadOnlyList<HyperparameterTrainer.RaceExample> devRaces,
            IReadOnlyList<HyperparameterTrainer.RaceExample> testRaces,
            int epochs,
            int seed,
            bool marketBlind,
            Action<string> log,
            string label)
        {
            var parameter = MLParameterCloner.CloneParameter(template, seed);
            parameter.Id = 0;
            parameter.RunDate = DateTime.UtcNow;
            parameter.Epochs = epochs;
            parameter.Folds = 1;
            parameter.Fold = null;
            parameter.Objective = "RaceSoftmax";
            parameter.NormalizationMode = "PerRaceSoftmax";
            parameter.MarketOffsetMode = template.MarketOffsetMode ?? "LogProb";
            parameter.MarketBlind = marketBlind;
            parameter.FeatureBlocks = FeatureBlockNames.Format(trainer.EnabledFeatureBlocks);
            parameter.BlendModelWeight = 1d;
            parameter.BlendMarketWeight = 0d;

            var started = DateTime.UtcNow;
            log($"[benter] training {label} model (seed {seed}, epochs {epochs}, marketBlind={marketBlind})...");
            var result = trainer.Train(
                parameter,
                0,
                1,
                trainDevView,
                persistWeights: false,
                earlyStopOnValidation: true);
            if (result.Model is null)
            {
                throw new InvalidOperationException($"Benter {label} training produced no model.");
            }

            // Benchmark scores should use the exact probabilities the trainer
            // evaluated on dev; the artifact-level 0.94 default exponent is a
            // deployed recommendation for calibrated artifacts, not an
            // automatic transform for a freshly screened model.
            result.Model.ProbabilityExponent = 1f;
            var runtime = TrainedModelRuntime.FromModel(result.Model, out var status)
                ?? throw new InvalidOperationException($"Benter {label} runtime invalid: {status}");
            var devPredictions = ScoreRaces(runtime, devRaces);
            var testPredictions = ScoreRaces(runtime, testRaces);
            log(
                $"[benter] {label}: dev race LL {result.ValidationRaceLogLoss:F5}, " +
                $"top1 {result.ValidationAccuracy:P2}, best epoch {result.BestEpoch}, temp {result.ValidationTemperature:F3}, " +
                $"offset {result.MarketOffsetScale:F4}, trained {(DateTime.UtcNow - started).TotalMinutes:F1} min");
            return new ScoredVariant
            {
                Runtime = runtime,
                BestEpoch = result.BestEpoch,
                Temperature = result.ValidationTemperature,
                MarketOffsetScale = result.MarketOffsetScale,
                DevPredictions = devPredictions,
                TestPredictions = testPredictions
            };
        }

        private static Dictionary<int, double[]> ScoreRaces(
            TrainedModelRuntime runtime,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var result = new Dictionary<int, double[]>();
            foreach (var race in races)
            {
                if (race.Runners.Count == 0)
                {
                    continue;
                }

                if (runtime.TryPredictEncodedRace(race.Runners, out var probabilities) &&
                    probabilities.Length == race.Runners.Count)
                {
                    result[race.RaceId] = probabilities;
                }
            }

            return result;
        }

        private static List<int> FlattenRaceIds(IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var ids = new List<int>();
            foreach (var race in races)
            {
                for (int i = 0; i < race.Runners.Count; i++)
                {
                    ids.Add(race.RaceId);
                }
            }
            return ids;
        }

        private static List<float> FlattenPredictions(
            Dictionary<int, double[]> predictions,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var values = new List<float>();
            foreach (var race in races)
            {
                if (!predictions.TryGetValue(race.RaceId, out var racePredictions) ||
                    racePredictions.Length != race.Runners.Count)
                {
                    throw new InvalidOperationException($"Missing predictions for race {race.RaceId}.");
                }

                for (int i = 0; i < racePredictions.Length; i++)
                {
                    values.Add((float)racePredictions[i]);
                }
            }
            return values;
        }

        private static List<float> BuildMarketProbabilities(
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var values = new List<float>();
            foreach (var race in races)
            {
                double sum = 0d;
                var raceValues = new double[race.Runners.Count];
                for (int i = 0; i < race.Runners.Count; i++)
                {
                    double probability = race.Runners[i].MarketProbability;
                    if (!double.IsFinite(probability) || probability <= 0d)
                    {
                        probability = 0d;
                    }
                    raceValues[i] = probability;
                    sum += probability;
                }

                for (int i = 0; i < raceValues.Length; i++)
                {
                    values.Add((float)(sum > double.Epsilon
                        ? raceValues[i] / sum
                        : 1d / Math.Max(1, raceValues.Length)));
                }
            }
            return values;
        }

        private static List<float> BuildStartingPriceProbabilities(
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var values = new List<float>();
            foreach (var race in races)
            {
                var prices = new decimal?[race.Runners.Count];
                for (int i = 0; i < race.Runners.Count; i++)
                {
                    prices[i] = race.Runners[i].StartingPriceDecimal;
                }

                var probabilities = MarketBookProbabilities.FromDecimalPrices(prices);
                double sum = probabilities.Sum();
                for (int i = 0; i < race.Runners.Count; i++)
                {
                    values.Add((float)(sum > double.Epsilon
                        ? probabilities[i] / sum
                        : 1d / Math.Max(1, race.Runners.Count)));
                }
            }
            return values;
        }

        private static MetricsDto Metric(
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> predictions,
            IReadOnlyList<float> labels,
            IReadOnlyList<float>? marketPredictions)
        {
            var metrics = RaceMetrics.Compute(raceIds, predictions, labels);
            var information = RaceMetrics.ComputeInformationMetrics(
                raceIds,
                predictions,
                labels,
                marketPredictions);
            return new MetricsDto
            {
                RaceLogLoss = metrics.RaceLogLoss,
                RunnerLogLoss = metrics.RunnerLogLoss,
                Brier = metrics.Brier,
                Top1Accuracy = metrics.Top1Accuracy,
                Top3Accuracy = metrics.Top3Accuracy,
                PseudoR2 = information.PseudoR2,
                DeltaR2VsMarket = information.DeltaR2,
                RaceCount = metrics.RaceCount,
                RunnerCount = metrics.RunnerCount
            };
        }

        private static BlendWeights FitThreeWayBlend(
            IReadOnlyList<float> awarePredictions,
            IReadOnlyList<float> blindPredictions,
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> labels,
            IReadOnlyList<HyperparameterTrainer.RunnerExample> examples)
        {
            int count = Math.Min(
                awarePredictions.Count,
                Math.Min(
                    blindPredictions.Count,
                    Math.Min(labels.Count, Math.Min(raceIds.Count, examples.Count))));
            if (count == 0)
            {
                return new BlendWeights { AwareWeight = 1d, MarketWeight = 0d };
            }

            var starts = new List<int>();
            var ends = new List<int>();
            int scan = 0;
            while (scan < count)
            {
                int end = scan + 1;
                while (end < count && raceIds[end] == raceIds[scan])
                {
                    end++;
                }
                starts.Add(scan);
                ends.Add(end);
                scan = end;
            }

            double awareWeight = 1d;
            double blindWeight = 0d;
            double marketWeight = 0d;
            const double beta1 = 0.9d;
            const double beta2 = 0.999d;
            const double eps = 1e-8d;
            const double learningRate = 0.05d;
            double mA = 0, vA = 0, mB = 0, vB = 0, mM = 0, vM = 0;
            for (int iteration = 0; iteration < 400; iteration++)
            {
                double gA = 0, gB = 0, gM = 0;
                int usable = 0;
                for (int r = 0; r < starts.Count; r++)
                {
                    int start = starts[r];
                    int end = ends[r];
                    int n = end - start;
                    if (n < 2)
                    {
                        continue;
                    }

                    var logA = new double[n];
                    var logB = new double[n];
                    var logM = new double[n];
                    var logits = new double[n];
                    double max = double.NegativeInfinity;
                    bool hasWinner = false;
                    for (int i = 0; i < n; i++)
                    {
                        int idx = start + i;
                        logA[i] = Math.Log(Math.Max(1e-12d, awarePredictions[idx]));
                        logB[i] = Math.Log(Math.Max(1e-12d, blindPredictions[idx]));
                        logM[i] = examples[idx].HasMarketPrice
                            ? examples[idx].MarketLogProbability
                            : 0d;
                        double z = awareWeight * logA[i] +
                                   blindWeight * logB[i] +
                                   marketWeight * logM[i];
                        logits[i] = z;
                        if (z > max) max = z;
                        if (labels[idx] >= 0.5f) hasWinner = true;
                    }
                    if (!hasWinner) continue;
                    double sum = 0d;
                    for (int i = 0; i < n; i++)
                    {
                        logits[i] = Math.Exp(logits[i] - max);
                        sum += logits[i];
                    }
                    if (sum <= double.Epsilon || !double.IsFinite(sum)) continue;
                    double raceGA = 0, raceGB = 0, raceGM = 0;
                    for (int i = 0; i < n; i++)
                    {
                        int idx = start + i;
                        double p = logits[i] / sum;
                        double diff = p - (labels[idx] >= 0.5f ? 1d : 0d);
                        raceGA += diff * logA[i];
                        raceGB += diff * logB[i];
                        raceGM += diff * logM[i];
                    }
                    gA += raceGA / n;
                    gB += raceGB / n;
                    gM += raceGM / n;
                    usable++;
                }
                if (usable == 0) break;
                gA = gA / usable;
                gB = gB / usable;
                gM = gM / usable;
                double clock = iteration + 1d;
                double c1 = 1d - Math.Pow(beta1, clock);
                double c2 = 1d - Math.Pow(beta2, clock);
                mA = beta1 * mA + (1 - beta1) * gA;
                vA = beta2 * vA + (1 - beta2) * gA * gA;
                mB = beta1 * mB + (1 - beta1) * gB;
                vB = beta2 * vB + (1 - beta2) * gB * gB;
                mM = beta1 * mM + (1 - beta1) * gM;
                vM = beta2 * vM + (1 - beta2) * gM * gM;
                awareWeight -= learningRate * (mA / c1) / (Math.Sqrt(vA / c2) + eps);
                blindWeight -= learningRate * (mB / c1) / (Math.Sqrt(vB / c2) + eps);
                marketWeight -= learningRate * (mM / c1) / (Math.Sqrt(vM / c2) + eps);
                awareWeight = Math.Clamp(awareWeight, 0d, 4d);
                blindWeight = Math.Clamp(blindWeight, 0d, 4d);
                marketWeight = Math.Clamp(marketWeight, 0d, 4d);
            }

            return new BlendWeights
            {
                AwareWeight = awareWeight,
                BlindWeight = blindWeight,
                MarketWeight = marketWeight
            };
        }

        private static List<float> ApplyThreeWayBlend(
            IReadOnlyList<float> awarePredictions,
            IReadOnlyList<float> blindPredictions,
            IReadOnlyList<int> raceIds,
            IReadOnlyList<HyperparameterTrainer.RunnerExample> examples,
            BlendWeights weights)
        {
            int count = Math.Min(
                awarePredictions.Count,
                Math.Min(blindPredictions.Count, Math.Min(raceIds.Count, examples.Count)));
            var result = new float[count];
            int start = 0;
            while (start < count)
            {
                int end = start + 1;
                while (end < count && raceIds[end] == raceIds[start]) end++;
                var logits = new double[end - start];
                double max = double.NegativeInfinity;
                for (int i = start; i < end; i++)
                {
                    double z = weights.AwareWeight * Math.Log(Math.Max(1e-12d, awarePredictions[i])) +
                               weights.BlindWeight * Math.Log(Math.Max(1e-12d, blindPredictions[i])) +
                               weights.MarketWeight * (examples[i].HasMarketPrice
                                   ? examples[i].MarketLogProbability
                                   : 0d);
                    logits[i - start] = z;
                    if (z > max) max = z;
                }
                double sum = 0d;
                for (int i = 0; i < logits.Length; i++)
                {
                    logits[i] = Math.Exp(logits[i] - max);
                    sum += logits[i];
                }
                for (int i = start; i < end; i++)
                {
                    result[i] = sum > double.Epsilon && double.IsFinite(sum)
                        ? (float)(logits[i - start] / sum)
                        : (float)(1d / Math.Max(1, end - start));
                }
                start = end;
            }
            return result.ToList();
        }
    }
}
