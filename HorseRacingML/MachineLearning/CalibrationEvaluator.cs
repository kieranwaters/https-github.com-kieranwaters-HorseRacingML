using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Deployable calibration comparison for one persisted ensemble.
    ///
    /// All calibration parameters are fitted on the dev window and frozen for
    /// test. Variants:
    ///   baseline (no calibration),
    ///   global Platt scaling,
    ///   Platt scaling by market-rank bucket,
    ///   Platt scaling by field-size bucket.
    /// </summary>
    public static class CalibrationEvaluator
    {
        public sealed class Report
        {
            public string ModelFile { get; set; } = string.Empty;
            public int? FreshSeed { get; set; }
            public int? TemplateParameterId { get; set; }
            public DateTime DevStart { get; set; }
            public DateTime DevEnd { get; set; }
            public DateTime TestStart { get; set; }
            public DateTime TestEnd { get; set; }
            public int DevRaces { get; set; }
            public int TestRaces { get; set; }
            public RaceEvaluationMetrics? BaselineDev { get; set; }
            public RaceEvaluationMetrics? BaselineTest { get; set; }
            public RaceEvaluationMetrics? GlobalPlattDev { get; set; }
            public RaceEvaluationMetrics? GlobalPlattTest { get; set; }
            public RaceEvaluationMetrics? RankBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? RankBucketPlattTest { get; set; }
            public RaceEvaluationMetrics? FieldBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? FieldBucketPlattTest { get; set; }
            public List<PlattParameters> GlobalParameters { get; set; } = new();
            public List<PlattParameters> RankBucketParameters { get; set; } = new();
            public List<PlattParameters> FieldBucketParameters { get; set; } = new();
        }

        public sealed class PlattParameters
        {
            public string Bucket { get; set; } = string.Empty;
            public int Runners { get; set; }
            public double Intercept { get; set; }
            public double Slope { get; set; }
        }

        public sealed class BlendCandidateMetrics
        {
            public double ModelWeight { get; init; }
            public double MarketWeight { get; init; }
            public RaceEvaluationMetrics Metrics { get; init; } = RaceEvaluationMetrics.Empty;
        }

        public sealed class ErrorBucket
        {
            public string Bucket { get; init; } = string.Empty;
            public int RaceCount { get; init; }
            public double ModelTop1Accuracy { get; init; }
            public double MarketTop1Accuracy { get; init; }
            public int WinnerInTop3NotTop1 { get; init; }
        }

        public sealed class ErrorAnalysisReport
        {
            public int RaceCount { get; init; }
            public double ModelTop1Accuracy { get; init; }
            public double ModelTop3Accuracy { get; init; }
            public double MarketTop1Accuracy { get; init; }
            public double MarketTop3Accuracy { get; init; }
            public double Top1GivenTop3 { get; init; }
            public int Top1Wrong { get; init; }
            public int WinnerInTop3NotTop1 { get; init; }
            public int WinnerOutsideTop3 { get; init; }
            public int DisagreementRaces { get; init; }
            public double ModelCorrectWhenDisagree { get; init; }
            public double MarketCorrectWhenDisagree { get; init; }
            public int ModelOnlyCorrect { get; init; }
            public int MarketOnlyCorrect { get; init; }
            public List<ErrorBucket> ByTopGap { get; init; } = new();
            public List<ErrorBucket> ByWinnerMarketRank { get; init; } = new();
            public List<ErrorBucket> ByFieldSize { get; init; } = new();
        }

        public sealed class RerankerVariantReport
        {
            public int CandidateCount { get; init; }
            public int TrainRaces { get; init; }
            public int ConfirmRaces { get; init; }
            public double BaselineConfirmTop1Accuracy { get; init; }
            public double RerankerConfirmTop1Accuracy { get; init; }
            public double DeltaConfirmTop1 { get; init; }
            public int BaselineConfirmCorrect { get; init; }
            public int RerankerConfirmCorrect { get; init; }
            public List<double> Weights { get; init; } = new();
        }

        public sealed class MarketBlendBenchmarkReport
        {
            public string ModelFile { get; init; } = string.Empty;
            public int TemplateParameterId { get; init; }
            public DateTime TestStart { get; init; }
            public DateTime TestEnd { get; init; }
            public int FitRaces { get; init; }
            public int ConfirmRaces { get; init; }
            public BlendCandidateMetrics? BaselineFit { get; init; }
            public BlendCandidateMetrics? BaselineConfirm { get; init; }
            public BlendCandidateMetrics? BestRaceLogLossFit { get; init; }
            public BlendCandidateMetrics? BestRaceLogLossConfirm { get; init; }
            public BlendCandidateMetrics? ConstrainedFit { get; init; }
            public BlendCandidateMetrics? ConstrainedConfirm { get; init; }
            public ErrorAnalysisReport? ErrorAnalysisFullTest { get; init; }
            public List<RerankerVariantReport> Rerankers { get; init; } = new();
        }

        private sealed class Observation
        {
            public int RaceId { get; init; }
            public DateTime RaceDate { get; init; }
            public double[] ModelProbabilities { get; init; } = Array.Empty<double>();
            public double[] MarketProbabilities { get; init; } = Array.Empty<double>();
            public double[] Labels { get; init; } = Array.Empty<double>();
            public int[] MarketRanks { get; init; } = Array.Empty<int>();
            public int FieldSize => ModelProbabilities.Length;
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            string modelPath,
            DateTime devStart,
            DateTime devEnd,
            DateTime testStart,
            DateTime testEnd,
            Action<string>? log = null,
            DateTime? trainedThrough = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            log ??= Console.WriteLine;

            var model = JsonSerializer.Deserialize<TrainedModel>(File.ReadAllText(modelPath))
                ?? throw new InvalidOperationException("Could not deserialize the model.");
            var modelDirectory = Path.GetDirectoryName(modelPath);
            var memberModels = model.Members is { Count: > 0 }
                ? model.Members
                : new List<TrainedModel> { model };
            var members = new List<TrainedModelRuntime>();
            foreach (var member in memberModels)
            {
                var runtime = TrainedModelRuntime.FromModel(member, modelDirectory, out var status);
                if (runtime is null)
                {
                    throw new InvalidOperationException($"Could not load ensemble member: {status}");
                }

                members.Add(runtime);
            }

            log($"[calibration] {Path.GetFileName(modelPath)}: {members.Count} member(s)");

            var devIds = new HashSet<int>(repository.GetRaceIdsBetweenDates(devStart, devEnd));
            var testIds = new HashSet<int>(repository.GetRaceIdsBetweenDates(testStart, testEnd));
            var included = new HashSet<int>(devIds);
            included.UnionWith(testIds);
            log($"[calibration] preparing {devIds.Count} dev and {testIds.Count} test races; full history replay");
            var prepared = trainer.PrepareDataset(
                includeRaceIds: included,
                stateRaceWhitelist: null,
                includeIdentifiers: false,
                minimumRaceDate: null);

            var dev = new List<Observation>();
            var test = new List<Observation>();
            int skipped = 0;
            foreach (var race in prepared.Races)
            {
                var observation = BuildObservation(race, members, model.EnsembleCombination);
                if (observation is null)
                {
                    skipped++;
                    continue;
                }

                if (devIds.Contains(race.RaceId))
                {
                    dev.Add(observation);
                }
                else if (testIds.Contains(race.RaceId))
                {
                    test.Add(observation);
                }
            }

            // The persisted final artifact is retrained on train+dev, so its
            // recorded dev window is in-sample for it. Calibration must be
            // fitted only on races strictly after the artifact's training
            // cutoff; when no such dev races remain, split the untouched
            // test window chronologically (first 70% fit, rest confirm).
            if (trainedThrough.HasValue && devStart <= trainedThrough.Value)
            {
                var outOfSampleDev = dev
                    .Where(observation => observation.RaceDate.Date > trainedThrough.Value.Date)
                    .ToList();
                if (outOfSampleDev.Count > 0)
                {
                    log($"[calibration] fit window restricted to {outOfSampleDev.Count} dev races after training cutoff {trainedThrough.Value:yyyy-MM-dd}");
                    dev = outOfSampleDev;
                }
                else if (test.Count >= 2)
                {
                    int fitCount = Math.Max(1, (int)Math.Ceiling(test.Count * 0.7));
                    if (fitCount >= test.Count)
                    {
                        fitCount = test.Count - 1;
                    }

                    log($"[calibration] dev window is in-sample for this artifact; fitting on first {fitCount} test races and confirming on the remaining {test.Count - fitCount}");
                    dev = test.Take(fitCount).ToList();
                    test = test.Skip(fitCount).ToList();
                }
            }

            log($"[calibration] observations: dev {dev.Count}, test {test.Count}, skipped {skipped}");
            if (dev.Count == 0 || test.Count == 0)
            {
                throw new InvalidOperationException("Calibration evaluation produced an empty dev or test set.");
            }

            var report = new Report
            {
                ModelFile = Path.GetFileName(modelPath),
                DevStart = devStart,
                DevEnd = devEnd,
                TestStart = testStart,
                TestEnd = testEnd,
                DevRaces = dev.Count,
                TestRaces = test.Count,
                BaselineDev = Evaluate(dev),
                BaselineTest = Evaluate(test)
            };

            var global = FitPlatt(dev, (_, _) => true, "all");
            report.GlobalParameters.Add(global);
            report.GlobalPlattDev = EvaluateWithCalibration(dev, _ => new[] { global });
            report.GlobalPlattTest = EvaluateWithCalibration(test, _ => new[] { global });

            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, runnerIndex) =>
                        RankBucketForRank(observation.MarketRanks[runnerIndex]) == bucket,
                    $"rank-{bucket}",
                    fallback: global);
                report.RankBucketParameters.Add(parameters);
            }

            report.RankBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));
            report.RankBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));

            foreach (int bucket in new[] { 0, 1, 2 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, _) => FieldBucket(observation.FieldSize) == bucket,
                    $"field-{bucket}",
                    fallback: global);
                report.FieldBucketParameters.Add(parameters);
            }

            report.FieldBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));
            report.FieldBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));

            log($"[calibration] baseline dev LL {report.BaselineDev.RunnerLogLoss:F6}, Brier {report.BaselineDev.Brier:F6}, race {report.BaselineDev.RaceLogLoss:F6}, top1 {report.BaselineDev.Top1Accuracy:P2}");
            log($"[calibration] global dev LL {report.GlobalPlattDev.RunnerLogLoss:F6}, Brier {report.GlobalPlattDev.Brier:F6}, test LL {report.GlobalPlattTest.RunnerLogLoss:F6}, Brier {report.GlobalPlattTest.Brier:F6}");
            log($"[calibration] rank-bucket dev LL {report.RankBucketPlattDev.RunnerLogLoss:F6}, Brier {report.RankBucketPlattDev.Brier:F6}, test LL {report.RankBucketPlattTest.RunnerLogLoss:F6}, Brier {report.RankBucketPlattTest.Brier:F6}");
            log($"[calibration] field-bucket dev LL {report.FieldBucketPlattDev.RunnerLogLoss:F6}, Brier {report.FieldBucketPlattDev.Brier:F6}, test LL {report.FieldBucketPlattTest.RunnerLogLoss:F6}, Brier {report.FieldBucketPlattTest.Brier:F6}");

            return report;
        }

        /// <summary>
        /// Trains one fresh seed from a saved parameter template on the same
        /// train+dev window as the final artifact, then evaluates calibration
        /// on the test window using the same chronological 70/30 fit/confirm
        /// split as <see cref="Run"/>. Nothing is persisted or activated.
        /// </summary>
        public static Report RunFreshSeed(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            int seed,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var trainingStart = template.TrainingStartDate
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
                ?? new DateTime(2017, 1, 1);
            var dataEnd = template.TestEndDate ?? DateTime.Today;
            var allRaceIds = repository.GetRaceIdsWithOpeningPrice(trainingStart, dataEnd);
            if (allRaceIds.Count < 4)
            {
                throw new InvalidOperationException("Not enough eligible races for a fresh-seed calibration run.");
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
                throw new InvalidOperationException("Fresh-seed split has no training races.");
            }

            var trainingRaceIds = new HashSet<int>(allRaceIds.Take(devStartIndex));
            var devRaceIds = new HashSet<int>(allRaceIds.Skip(devStartIndex).Take(Math.Max(0, testStartIndex - devStartIndex)));
            var trainDevRaceIds = new HashSet<int>(trainingRaceIds);
            trainDevRaceIds.UnionWith(devRaceIds);
            var testRaceIds = new HashSet<int>(allRaceIds.Skip(testStartIndex));
            var allIncluded = new HashSet<int>(allRaceIds);

            log(
                $"[seed-cal] template row {template.Id}, seed {seed}: {allRaceIds.Count} eligible races " +
                $"(train {trainingRaceIds.Count}, dev {devRaceIds.Count}, train+dev {trainDevRaceIds.Count}, test {testRaceIds.Count})");

            var seedConfigBuilder = new ConfigurationBuilder().AddConfiguration(configuration);
            if (!string.IsNullOrWhiteSpace(template.FeatureBlocks))
            {
                seedConfigBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = template.FeatureBlocks
                });
            }

            var seedConfig = seedConfigBuilder.Build();
            var trainer = new HyperparameterTrainer(seedConfig);
            bool keepUnpriced = configuration.GetValue<bool?>("Training:KeepUnpricedRunners") ?? false;
            var full = trainer.LoadEncodedTrainingDataset(
                includeRaceIds: allIncluded,
                includeIdentifiers: false,
                minimumRaceDate: null,
                requireMarketPrice: !keepUnpriced,
                metadataRaceIds: trainingRaceIds,
                marketBlind: template.MarketBlind ?? false);
            var finalView = HyperparameterTrainer.SplitDataset(full, trainDevRaceIds, testRaceIds);
            log(
                $"[seed-cal] encoded features {full.FeatureCount}; rows train+dev {finalView.TrainingRowCount}, test {finalView.ValidationRowCount}");

            var parameter = new MLParameter
            {
                RunDate = DateTime.UtcNow,
                Units = template.Units,
                Layers = template.Layers,
                Dropout = template.Dropout,
                LearningRate = template.LearningRate,
                Epochs = Math.Max(1, template.Epochs),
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
                $"[seed-cal] training fresh seed {seed}: layers {parameter.Layers}, units {parameter.Units}, " +
                $"dropout {parameter.Dropout}, lr {parameter.LearningRate}, epochs {parameter.Epochs}");
            var started = DateTime.UtcNow;
            var training = trainer.Train(
                parameter,
                0,
                1,
                finalView,
                persistWeights: false,
                temperatureOverride: (float)(template.DevTemperature ?? template.TestTemperature ?? 1.0),
                earlyStopOnValidation: false);
            log($"[seed-cal] training finished in {(DateTime.UtcNow - started).TotalMinutes:F1} min; temperature {training.ValidationTemperature:F4}, offset {training.MarketOffsetScale:F4}");
            if (training.Model is null)
            {
                throw new InvalidOperationException("Fresh-seed training did not produce an in-memory model.");
            }

            var runtime = TrainedModelRuntime.FromModel(training.Model, out var status)
                ?? throw new InvalidOperationException($"Fresh-seed model could not be loaded for scoring: {status}");
            log($"[seed-cal] {status}");

            var observations = new List<Observation>();
            int skipped = 0;
            foreach (var race in finalView.ValidationRaces)
            {
                var observation = BuildObservationFromEncodedRace(race, runtime);
                if (observation is null)
                {
                    skipped++;
                    continue;
                }

                observations.Add(observation);
            }

            if (observations.Count < 2)
            {
                throw new InvalidOperationException("Fresh-seed calibration produced an empty test set.");
            }

            int fitCount = Math.Max(1, (int)Math.Ceiling(observations.Count * 0.7));
            if (fitCount >= observations.Count)
            {
                fitCount = observations.Count - 1;
            }

            var dev = observations.Take(fitCount).ToList();
            var test = observations.Skip(fitCount).ToList();
            log(
                $"[seed-cal] observations: test total {observations.Count}, fit {dev.Count}, confirm {test.Count}, skipped {skipped}");

            var report = new Report
            {
                ModelFile = $"fresh-seed-{seed}",
                FreshSeed = seed,
                TemplateParameterId = template.Id,
                DevStart = template.DevStartDate ?? trainingStart,
                DevEnd = template.DevEndDate ?? dataEnd,
                TestStart = template.TestStartDate ?? dataEnd,
                TestEnd = dataEnd,
                DevRaces = dev.Count,
                TestRaces = test.Count,
                BaselineDev = Evaluate(dev),
                BaselineTest = Evaluate(test)
            };

            var global = FitPlatt(dev, (_, _) => true, "all");
            report.GlobalParameters.Add(global);
            report.GlobalPlattDev = EvaluateWithCalibration(dev, _ => new[] { global });
            report.GlobalPlattTest = EvaluateWithCalibration(test, _ => new[] { global });

            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, runnerIndex) =>
                        RankBucketForRank(observation.MarketRanks[runnerIndex]) == bucket,
                    $"rank-{bucket}",
                    fallback: global);
                report.RankBucketParameters.Add(parameters);
            }

            report.RankBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));
            report.RankBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));

            foreach (int bucket in new[] { 0, 1, 2 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, _) => FieldBucket(observation.FieldSize) == bucket,
                    $"field-{bucket}",
                    fallback: global);
                report.FieldBucketParameters.Add(parameters);
            }

            report.FieldBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));
            report.FieldBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));

            log($"[seed-cal] baseline fit raceLL {report.BaselineDev.RaceLogLoss:F6}, top1 {report.BaselineDev.Top1Accuracy:P2}, confirm raceLL {report.BaselineTest.RaceLogLoss:F6}, top1 {report.BaselineTest.Top1Accuracy:P2}");
            log($"[seed-cal] global confirm raceLL {report.GlobalPlattTest.RaceLogLoss:F6}, top1 {report.GlobalPlattTest.Top1Accuracy:P2}");
            log($"[seed-cal] field-bucket confirm raceLL {report.FieldBucketPlattTest.RaceLogLoss:F6}, top1 {report.FieldBucketPlattTest.Top1Accuracy:P2}");
            log($"[seed-cal] rank-bucket confirm raceLL {report.RankBucketPlattTest.RaceLogLoss:F6}, top1 {report.RankBucketPlattTest.Top1Accuracy:P2}");
            return report;
        }

        private static Observation? BuildObservationFromEncodedRace(
            HyperparameterTrainer.RaceExample race,
            TrainedModelRuntime runtime)
        {
            var runners = race.Runners;
            if (runners.Count < 2)
            {
                return null;
            }

            if (!runtime.TryPredictEncodedRace(runners, out var probabilities) ||
                probabilities.Length != runners.Count)
            {
                return null;
            }

            var indices = new List<int>(runners.Count);
            var market = new List<double>(runners.Count);
            for (int i = 0; i < runners.Count; i++)
            {
                var runner = runners[i];
                if (!runner.HasMarketPrice || runner.MarketProbability <= 1e-6)
                {
                    continue;
                }

                indices.Add(i);
                market.Add(runner.MarketProbability);
            }

            if (indices.Count < 2)
            {
                return null;
            }

            bool hasWinner = indices.Any(index => runners[index].FinishPosition == 1);
            if (!hasWinner)
            {
                return null;
            }

            double modelSum = indices.Sum(index => Math.Max(0d, probabilities[index]));
            double marketSum = market.Sum();
            if (modelSum <= 0d || marketSum <= 0d || !double.IsFinite(modelSum) || !double.IsFinite(marketSum))
            {
                return null;
            }

            var modelProbabilities = new double[indices.Count];
            var marketProbabilities = new double[indices.Count];
            var labels = new double[indices.Count];
            for (int k = 0; k < indices.Count; k++)
            {
                int index = indices[k];
                modelProbabilities[k] = Math.Max(0d, probabilities[index]) / modelSum;
                marketProbabilities[k] = market[k] / marketSum;
                labels[k] = runners[index].FinishPosition == 1 ? 1d : 0d;
            }

            var ranks = Enumerable.Range(0, marketProbabilities.Length)
                .OrderByDescending(i => marketProbabilities[i])
                .Select((index, rank) => (index, rank))
                .ToArray();
            var marketRanks = new int[marketProbabilities.Length];
            foreach (var (index, rank) in ranks)
            {
                marketRanks[index] = rank + 1;
            }

            return new Observation
            {
                RaceId = race.RaceId,
                RaceDate = race.RaceDate,
                ModelProbabilities = modelProbabilities,
                MarketProbabilities = marketProbabilities,
                Labels = labels,
                MarketRanks = marketRanks
            };
        }

        public static MarketBlendBenchmarkReport RunMarketBlendAndErrorAnalysis(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            MLParameter template,
            string modelPath,
            DateTime testStart,
            DateTime testEnd,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var model = JsonSerializer.Deserialize<TrainedModel>(File.ReadAllText(modelPath))
                ?? throw new InvalidOperationException("Could not deserialize the model.");
            var modelDirectory = Path.GetDirectoryName(modelPath);
            var memberModels = model.Members is { Count: > 0 }
                ? model.Members
                : new List<TrainedModel> { model };
            var members = new List<TrainedModelRuntime>();
            foreach (var member in memberModels)
            {
                var runtime = TrainedModelRuntime.FromModel(member, modelDirectory, out var status);
                if (runtime is null)
                {
                    throw new InvalidOperationException($"Could not load ensemble member: {status}");
                }

                members.Add(runtime);
            }

            var testIds = new HashSet<int>(repository.GetRaceIdsBetweenDates(testStart, testEnd));
            log($"[market-test] {Path.GetFileName(modelPath)}: {members.Count} member(s), {testIds.Count} test races; full history replay");
            var prepared = trainer.PrepareDataset(
                includeRaceIds: testIds,
                stateRaceWhitelist: null,
                includeIdentifiers: false,
                minimumRaceDate: null);

            var observations = new List<Observation>();
            int skipped = 0;
            foreach (var race in prepared.Races)
            {
                var observation = BuildObservation(race, members, model.EnsembleCombination);
                if (observation is null)
                {
                    skipped++;
                    continue;
                }

                observations.Add(observation);
            }

            if (observations.Count < 4)
            {
                throw new InvalidOperationException("Market blend/error analysis produced too few observations.");
            }

            int fitCount = Math.Max(1, (int)Math.Ceiling(observations.Count * 0.7d));
            if (fitCount >= observations.Count)
            {
                fitCount = observations.Count - 1;
            }

            var fit = observations.Take(fitCount).ToList();
            var confirm = observations.Skip(fitCount).ToList();
            log($"[market-test] observations: full {observations.Count}, fit {fit.Count}, confirm {confirm.Count}, skipped {skipped}");

            var baselineFit = EvaluateBlendMetrics(fit, 1d, 0d);
            var baselineConfirm = EvaluateBlendMetrics(confirm, 1d, 0d);
            var candidates = new List<(double A, double C)>();
            for (double a = 0; a <= 150; a += 10)
            {
                for (double c = 0; c <= 150; c += 10)
                {
                    if (a == 0 && c == 0)
                    {
                        continue;
                    }

                    candidates.Add((a / 100d, c / 100d));
                }
            }

            var bestRaceLoss = (A: 1d, C: 0d, Metrics: baselineFit);
            foreach (var candidate in candidates)
            {
                var metrics = EvaluateBlendMetrics(fit, candidate.A, candidate.C);
                if (metrics.RaceLogLoss < bestRaceLoss.Metrics.RaceLogLoss)
                {
                    bestRaceLoss = (candidate.A, candidate.C, metrics);
                }
            }

            for (double da = -0.08; da <= 0.081; da += 0.02)
            {
                for (double dc = -0.08; dc <= 0.081; dc += 0.02)
                {
                    double a = Math.Max(0d, bestRaceLoss.A + da);
                    double c = Math.Max(0d, bestRaceLoss.C + dc);
                    if (a <= 0 && c <= 0)
                    {
                        continue;
                    }

                    var metrics = EvaluateBlendMetrics(fit, a, c);
                    if (metrics.RaceLogLoss < bestRaceLoss.Metrics.RaceLogLoss)
                    {
                        bestRaceLoss = (a, c, metrics);
                    }
                }
            }

            var constrainedFit = (A: 1d, C: 0d, Metrics: baselineFit);
            foreach (var candidate in candidates)
            {
                var metrics = EvaluateBlendMetrics(fit, candidate.A, candidate.C);
                if (metrics.RaceLogLoss > baselineFit.RaceLogLoss + 1e-9 ||
                    metrics.RunnerLogLoss > baselineFit.RunnerLogLoss + 1e-9)
                {
                    continue;
                }

                if (metrics.Top1Accuracy > constrainedFit.Metrics.Top1Accuracy + 1e-9 ||
                    (Math.Abs(metrics.Top1Accuracy - constrainedFit.Metrics.Top1Accuracy) <= 1e-9 &&
                     metrics.RaceLogLoss < constrainedFit.Metrics.RaceLogLoss))
                {
                    constrainedFit = (candidate.A, candidate.C, metrics);
                }
            }

            var bestRaceConfirm = EvaluateBlendMetrics(confirm, bestRaceLoss.A, bestRaceLoss.C);
            var constrainedConfirm = EvaluateBlendMetrics(confirm, constrainedFit.A, constrainedFit.C);
            log($"[market-test] fit baseline race LL {baselineFit.RaceLogLoss:F6}, top1 {baselineFit.Top1Accuracy:P2}");
            log($"[market-test] best LL blend (a={bestRaceLoss.A:F2}, market={bestRaceLoss.C:F2}) confirm race LL {bestRaceConfirm.RaceLogLoss:F6}, top1 {bestRaceConfirm.Top1Accuracy:P2}, runner LL {bestRaceConfirm.RunnerLogLoss:F6}");
            log($"[market-test] constrained top1 blend (a={constrainedFit.A:F2}, market={constrainedFit.C:F2}) confirm race LL {constrainedConfirm.RaceLogLoss:F6}, top1 {constrainedConfirm.Top1Accuracy:P2}, runner LL {constrainedConfirm.RunnerLogLoss:F6}, confirm raw top1 {baselineConfirm.Top1Accuracy:P2}");

            var errorAnalysis = BuildErrorAnalysis(observations);
            log($"[market-test] full test top1 {errorAnalysis.ModelTop1Accuracy:P2} vs market {errorAnalysis.MarketTop1Accuracy:P2}, top3 {errorAnalysis.ModelTop3Accuracy:P2} vs {errorAnalysis.MarketTop3Accuracy:P2}; winner in top3 not top1 {errorAnalysis.WinnerInTop3NotTop1}; disagree {errorAnalysis.DisagreementRaces}, model correct {errorAnalysis.ModelCorrectWhenDisagree:P2} vs market {errorAnalysis.MarketCorrectWhenDisagree:P2}");

            var rerankers = new List<RerankerVariantReport>();
            foreach (int k in new[] { 3, 5 })
            {
                var reranker = EvaluateTopKReranker(fit, confirm, k);
                rerankers.Add(reranker);
                log($"[market-test] reranker top{k}: confirm top1 {reranker.RerankerConfirmTop1Accuracy:P2} vs baseline {reranker.BaselineConfirmTop1Accuracy:P2} (delta {reranker.DeltaConfirmTop1:+0.00%;-0.00%;0.00%}) over {reranker.ConfirmRaces} races; train races {reranker.TrainRaces}");
            }

            return new MarketBlendBenchmarkReport
            {
                ModelFile = Path.GetFileName(modelPath),
                TemplateParameterId = template.Id,
                TestStart = testStart,
                TestEnd = testEnd,
                FitRaces = fit.Count,
                ConfirmRaces = confirm.Count,
                BaselineFit = ToBlendCandidate(1d, 0d, baselineFit),
                BaselineConfirm = ToBlendCandidate(1d, 0d, baselineConfirm),
                BestRaceLogLossFit = ToBlendCandidate(bestRaceLoss.A, bestRaceLoss.C, bestRaceLoss.Metrics),
                BestRaceLogLossConfirm = ToBlendCandidate(bestRaceLoss.A, bestRaceLoss.C, bestRaceConfirm),
                ConstrainedFit = ToBlendCandidate(constrainedFit.A, constrainedFit.C, constrainedFit.Metrics),
                ConstrainedConfirm = ToBlendCandidate(constrainedFit.A, constrainedFit.C, constrainedConfirm),
                ErrorAnalysisFullTest = errorAnalysis,
                Rerankers = rerankers
            };
        }

        private static BlendCandidateMetrics ToBlendCandidate(
            double a,
            double c,
            RaceEvaluationMetrics metrics)
        {
            return new BlendCandidateMetrics
            {
                ModelWeight = a,
                MarketWeight = c,
                Metrics = metrics
            };
        }

        private static RerankerVariantReport EvaluateTopKReranker(
            IReadOnlyList<Observation> fit,
            IReadOnlyList<Observation> confirm,
            int k)
        {
            const int featureCount = 7;
            var weights = new double[featureCount];
            int trainRaces = 0;
            for (int epoch = 0; epoch < 120; epoch++)
            {
                foreach (var observation in fit)
                {
                    var candidates = GetTopCandidates(observation, k);
                    int winnerPos = -1;
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        if (observation.Labels[candidates[i]] >= 0.5)
                        {
                            winnerPos = i;
                            break;
                        }
                    }

                    if (winnerPos < 0)
                    {
                        continue;
                    }

                    if (epoch == 0)
                    {
                        trainRaces++;
                    }

                    var features = candidates.Select(index => BuildRerankerFeatures(observation, index, k)).ToList();
                    var scores = features.Select(vector => Dot(weights, vector)).ToArray();
                    double max = scores.Max();
                    double sum = scores.Sum(score => Math.Exp(score - max));
                    for (int i = 0; i < features.Count; i++)
                    {
                        double gradient = Math.Exp(scores[i] - max) / sum - (i == winnerPos ? 1d : 0d);
                        for (int f = 0; f < featureCount; f++)
                        {
                            weights[f] -= 0.05 * (gradient * features[i][f] + (f == 0 ? 0d : 0.001 * weights[f]));
                        }
                    }
                }
            }

            int baselineCorrect = 0;
            int rerankerCorrect = 0;
            foreach (var observation in confirm)
            {
                int baselineTop = Enumerable.Range(0, observation.Labels.Length)
                    .OrderByDescending(index => observation.ModelProbabilities[index])
                    .First();
                if (observation.Labels[baselineTop] >= 0.5)
                {
                    baselineCorrect++;
                }

                var candidates = GetTopCandidates(observation, k);
                int chosen = candidates
                    .OrderByDescending(index => Dot(weights, BuildRerankerFeatures(observation, index, k)))
                    .First();
                if (observation.Labels[chosen] >= 0.5)
                {
                    rerankerCorrect++;
                }
            }

            double baseline = confirm.Count == 0 ? 0d : (double)baselineCorrect / confirm.Count;
            double reranker = confirm.Count == 0 ? 0d : (double)rerankerCorrect / confirm.Count;
            return new RerankerVariantReport
            {
                CandidateCount = k,
                TrainRaces = trainRaces,
                ConfirmRaces = confirm.Count,
                BaselineConfirmTop1Accuracy = baseline,
                RerankerConfirmTop1Accuracy = reranker,
                DeltaConfirmTop1 = reranker - baseline,
                BaselineConfirmCorrect = baselineCorrect,
                RerankerConfirmCorrect = rerankerCorrect,
                Weights = weights.ToList()
            };
        }

        private static List<int> GetTopCandidates(Observation observation, int k)
        {
            return Enumerable.Range(0, observation.Labels.Length)
                .OrderByDescending(index => observation.ModelProbabilities[index])
                .Take(Math.Min(k, observation.Labels.Length))
                .ToList();
        }

        private static double[] BuildRerankerFeatures(Observation observation, int candidateIndex, int k)
        {
            var ranked = Enumerable.Range(0, observation.Labels.Length)
                .OrderByDescending(index => observation.ModelProbabilities[index])
                .ToList();
            int modelRank = ranked.IndexOf(candidateIndex) + 1;
            int marketRank = observation.MarketRanks[candidateIndex];
            double modelProbability = Math.Max(observation.ModelProbabilities[candidateIndex], 1e-12);
            double marketProbability = Math.Max(observation.MarketProbabilities[candidateIndex], 1e-12);
            return new[]
            {
                1d,
                Math.Log(modelProbability),
                Math.Log(marketProbability),
                modelRank == 1 ? 1d : 0d,
                marketRank == 1 ? 1d : 0d,
                modelProbability,
                marketProbability
            };
        }

        private static double Dot(double[] left, double[] right)
        {
            double sum = 0d;
            for (int i = 0; i < left.Length && i < right.Length; i++)
            {
                sum += left[i] * right[i];
            }

            return sum;
        }

        private static RaceEvaluationMetrics EvaluateBlendMetrics(
            IReadOnlyList<Observation> observations,
            double modelWeight,
            double marketWeight)
        {
            var raceIds = new List<int>();
            var predictions = new List<float>();
            var labels = new List<float>();
            foreach (var observation in observations)
            {
                int count = observation.Labels.Length;
                var logs = new double[count];
                double max = double.NegativeInfinity;
                for (int i = 0; i < count; i++)
                {
                    double value = modelWeight * Math.Log(Math.Max(observation.ModelProbabilities[i], 1e-12)) +
                                   marketWeight * Math.Log(Math.Max(observation.MarketProbabilities[i], 1e-12));
                    logs[i] = value;
                    if (value > max)
                    {
                        max = value;
                    }
                }

                double sum = 0;
                for (int i = 0; i < count; i++)
                {
                    logs[i] = Math.Exp(logs[i] - max);
                    sum += logs[i];
                }

                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    continue;
                }

                for (int i = 0; i < count; i++)
                {
                    raceIds.Add(observation.RaceId);
                    predictions.Add((float)(logs[i] / sum));
                    labels.Add((float)observation.Labels[i]);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static ErrorAnalysisReport BuildErrorAnalysis(IReadOnlyList<Observation> observations)
        {
            int top1 = 0;
            int top3 = 0;
            int marketTop1 = 0;
            int marketTop3 = 0;
            int winnerInTop3NotTop1 = 0;
            int winnerOutsideTop3 = 0;
            int disagreement = 0;
            int modelCorrectDisagree = 0;
            int marketCorrectDisagree = 0;
            int modelOnly = 0;
            int marketOnly = 0;
            var topGapBuckets = new Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)>
            {
                ["<0.02"] = default,
                ["0.02-0.05"] = default,
                ["0.05-0.10"] = default,
                [">=0.10"] = default
            };
            var rankBuckets = new Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)>
            {
                ["1"] = default,
                ["2"] = default,
                ["3"] = default,
                ["4-6"] = default,
                ["7+"] = default
            };
            var fieldBuckets = new Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)>
            {
                ["<=8"] = default,
                ["9-12"] = default,
                ["13+"] = default
            };

            static void Increment(Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)> dict,
                string key, bool modelCorrect, bool marketCorrect, bool inTop3NotTop1)
            {
                var current = dict[key];
                dict[key] = (
                    current.Races + 1,
                    current.Model + (modelCorrect ? 1 : 0),
                    current.Market + (marketCorrect ? 1 : 0),
                    current.Top3NotTop1 + (inTop3NotTop1 ? 1 : 0));
            }

            foreach (var observation in observations)
            {
                int count = observation.Labels.Length;
                var ranked = Enumerable.Range(0, count)
                    .OrderByDescending(i => observation.ModelProbabilities[i])
                    .ToList();
                var marketRanked = Enumerable.Range(0, count)
                    .OrderByDescending(i => observation.MarketProbabilities[i])
                    .ToList();
                int winner = -1;
                for (int i = 0; i < count; i++)
                {
                    if (observation.Labels[i] >= 0.5)
                    {
                        winner = i;
                        break;
                    }
                }

                if (winner < 0)
                {
                    continue;
                }

                bool modelCorrect = ranked[0] == winner;
                bool modelTop3 = ranked.Take(Math.Min(3, count)).Contains(winner);
                bool marketCorrect = marketRanked[0] == winner;
                bool marketInTop3 = marketRanked.Take(Math.Min(3, count)).Contains(winner);
                bool inTop3NotTop1 = modelTop3 && !modelCorrect;
                if (modelCorrect) top1++;
                if (modelTop3) top3++;
                if (marketCorrect) marketTop1++;
                if (marketInTop3) marketTop3++;
                if (inTop3NotTop1) winnerInTop3NotTop1++;
                if (!modelTop3) winnerOutsideTop3++;
                bool disagree = ranked[0] != marketRanked[0];
                if (disagree)
                {
                    disagreement++;
                    if (modelCorrect) modelCorrectDisagree++;
                    if (marketCorrect) marketCorrectDisagree++;
                }

                if (modelCorrect && !marketCorrect) modelOnly++;
                if (!modelCorrect && marketCorrect) marketOnly++;

                double p1 = observation.ModelProbabilities[ranked[0]];
                double p2 = count > 1 ? observation.ModelProbabilities[ranked[1]] : 0d;
                double gap = p1 - p2;
                string gapKey = gap < 0.02 ? "<0.02" : gap < 0.05 ? "0.02-0.05" : gap < 0.10 ? "0.05-0.10" : ">=0.10";
                string rankKey = observation.MarketRanks[winner] switch
                {
                    1 => "1",
                    2 => "2",
                    3 => "3",
                    <= 6 => "4-6",
                    _ => "7+"
                };
                string fieldKey = count <= 8 ? "<=8" : count <= 12 ? "9-12" : "13+";
                Increment(topGapBuckets, gapKey, modelCorrect, marketCorrect, inTop3NotTop1);
                Increment(rankBuckets, rankKey, modelCorrect, marketCorrect, inTop3NotTop1);
                Increment(fieldBuckets, fieldKey, modelCorrect, marketCorrect, inTop3NotTop1);
            }

            static List<ErrorBucket> BuildBuckets(Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)> source)
            {
                return source.Select(pair => new ErrorBucket
                {
                    Bucket = pair.Key,
                    RaceCount = pair.Value.Races,
                    ModelTop1Accuracy = pair.Value.Races == 0 ? 0 : (double)pair.Value.Model / pair.Value.Races,
                    MarketTop1Accuracy = pair.Value.Races == 0 ? 0 : (double)pair.Value.Market / pair.Value.Races,
                    WinnerInTop3NotTop1 = pair.Value.Top3NotTop1
                }).ToList();
            }

            return new ErrorAnalysisReport
            {
                RaceCount = observations.Count,
                ModelTop1Accuracy = observations.Count == 0 ? 0 : (double)top1 / observations.Count,
                ModelTop3Accuracy = observations.Count == 0 ? 0 : (double)top3 / observations.Count,
                MarketTop1Accuracy = observations.Count == 0 ? 0 : (double)marketTop1 / observations.Count,
                MarketTop3Accuracy = observations.Count == 0 ? 0 : (double)marketTop3 / observations.Count,
                Top1GivenTop3 = top3 == 0 ? 0 : (double)top1 / top3,
                Top1Wrong = observations.Count - top1,
                WinnerInTop3NotTop1 = winnerInTop3NotTop1,
                WinnerOutsideTop3 = winnerOutsideTop3,
                DisagreementRaces = disagreement,
                ModelCorrectWhenDisagree = disagreement == 0 ? 0 : (double)modelCorrectDisagree / disagreement,
                MarketCorrectWhenDisagree = disagreement == 0 ? 0 : (double)marketCorrectDisagree / disagreement,
                ModelOnlyCorrect = modelOnly,
                MarketOnlyCorrect = marketOnly,
                ByTopGap = BuildBuckets(topGapBuckets),
                ByWinnerMarketRank = BuildBuckets(rankBuckets),
                ByFieldSize = BuildBuckets(fieldBuckets)
            };
        }

        private static Observation? BuildObservation(
            HyperparameterTrainer.TrainingDataset.PreparedDataset.PreparedRace race,
            IReadOnlyList<TrainedModelRuntime> members,
            string? ensembleCombination)
        {
            var rows = race.Rows;
            if (rows.Count < 2 || members.Count == 0)
            {
                return null;
            }

            var rowDicts = rows
                .Select(row => (IDictionary<string, object?>)row)
                .ToList();
            var memberProbabilities = new List<double[]>(members.Count);
            foreach (var member in members)
            {
                if (!member.TryPredictRace(rowDicts, out var probabilities) ||
                    probabilities.Length != rows.Count)
                {
                    return null;
                }

                memberProbabilities.Add(probabilities);
            }

            var indices = new List<int>(rows.Count);
            var market = new List<double>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].TryGetValue("MarketProbMissing", out var missing) &&
                    missing is bool isMissing && isMissing)
                {
                    continue;
                }

                if (!TryGetDouble(rows[i], "MarketImpliedProb", out var probability) ||
                    probability <= 1e-6)
                {
                    continue;
                }

                indices.Add(i);
                market.Add(probability);
            }

            if (indices.Count < 2)
            {
                return null;
            }

            bool hasWinner = indices.Any(index =>
                rows[index].TryGetValue("FinishPos", out var finish) &&
                finish is not null &&
                HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(
                    finish,
                    out var position) &&
                position == 1);
            if (!hasWinner)
            {
                return null;
            }

            // Match live inference: combine member probabilities with the
            // artifact's configured rule (arithmetic or geometric), after each
            // member is first renormalised over the priced subset.
            var normalizedMembers = new List<double[]>(memberProbabilities.Count);
            foreach (var member in memberProbabilities)
            {
                double memberSum = 0;
                foreach (int index in indices)
                {
                    memberSum += Math.Max(0, member[index]);
                }

                if (memberSum <= 0)
                {
                    return null;
                }

                var normalized = new double[indices.Count];
                for (int k = 0; k < indices.Count; k++)
                {
                    normalized[k] = Math.Max(0, member[indices[k]]) / memberSum;
                }

                normalizedMembers.Add(normalized);
            }

            bool arithmetic = string.Equals(
                ensembleCombination,
                TrainedModel.ArithmeticEnsembleCombination,
                StringComparison.OrdinalIgnoreCase);
            var modelProbabilities = new double[indices.Count];
            double maxLog = double.NegativeInfinity;
            for (int k = 0; k < indices.Count; k++)
            {
                if (arithmetic)
                {
                    double sum = 0;
                    foreach (var member in normalizedMembers)
                    {
                        sum += member[k];
                    }

                    modelProbabilities[k] = sum / normalizedMembers.Count;
                }
                else
                {
                    double logSum = 0;
                    foreach (var member in normalizedMembers)
                    {
                        logSum += Math.Log(Math.Max(member[k], 1e-12));
                    }

                    modelProbabilities[k] = logSum / normalizedMembers.Count;
                    if (modelProbabilities[k] > maxLog)
                    {
                        maxLog = modelProbabilities[k];
                    }
                }
            }

            double modelSum = 0;
            if (arithmetic)
            {
                for (int k = 0; k < modelProbabilities.Length; k++)
                {
                    modelSum += modelProbabilities[k];
                }
            }
            else
            {
                for (int k = 0; k < modelProbabilities.Length; k++)
                {
                    modelProbabilities[k] = Math.Exp(modelProbabilities[k] - maxLog);
                    modelSum += modelProbabilities[k];
                }
            }

            if (modelSum <= 0 || !double.IsFinite(modelSum))
            {
                return null;
            }

            for (int k = 0; k < modelProbabilities.Length; k++)
            {
                modelProbabilities[k] /= modelSum;
            }

            double marketSum = market.Sum();
            if (marketSum <= 0)
            {
                return null;
            }

            var marketProbabilities = market.Select(value => value / marketSum).ToArray();
            var ranks = Enumerable.Range(0, marketProbabilities.Length)
                .OrderByDescending(i => marketProbabilities[i])
                .Select((index, rank) => (index, rank))
                .ToArray();
            var marketRanks = new int[marketProbabilities.Length];
            foreach (var (index, rank) in ranks)
            {
                marketRanks[index] = rank + 1;
            }

            var labels = new double[indices.Count];
            for (int k = 0; k < indices.Count; k++)
            {
                int index = indices[k];
                labels[k] = rows[index].TryGetValue("FinishPos", out var finish) &&
                            finish is not null &&
                            HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(
                                finish,
                                out var position) &&
                            position == 1
                    ? 1d
                    : 0d;
            }

            DateTime raceDate = rows[0].TryGetValue("RaceDate", out var raceDateValue) &&
                                raceDateValue is DateTime parsedRaceDate
                ? parsedRaceDate
                : default;
            return new Observation
            {
                RaceId = race.RaceId,
                RaceDate = raceDate,
                ModelProbabilities = modelProbabilities,
                MarketProbabilities = marketProbabilities,
                Labels = labels,
                MarketRanks = marketRanks
            };
        }

        private static RaceEvaluationMetrics Evaluate(IReadOnlyList<Observation> observations)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var observation in observations)
            {
                double sum = observation.ModelProbabilities.Sum();
                if (sum <= 0)
                {
                    continue;
                }

                for (int i = 0; i < observation.ModelProbabilities.Length; i++)
                {
                    predictions.Add((float)(observation.ModelProbabilities[i] / sum));
                    labels.Add((float)observation.Labels[i]);
                    raceIds.Add(observation.RaceId);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static RaceEvaluationMetrics EvaluateWithCalibration(
            IReadOnlyList<Observation> observations,
            Func<Observation, IReadOnlyList<PlattParameters>> parametersFor)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var observation in observations)
            {
                var parameters = parametersFor(observation);
                var calibrated = new double[observation.ModelProbabilities.Length];
                double sum = 0;
                for (int i = 0; i < calibrated.Length; i++)
                {
                    var bucket = parameters[Math.Min(i, parameters.Count - 1)];
                    double p = Math.Clamp(observation.ModelProbabilities[i], 1e-6, 1 - 1e-6);
                    double logit = Math.Log(p / (1 - p));
                    double calibratedLogit = bucket.Intercept + bucket.Slope * logit;
                    double calibratedProbability = 1.0 / (1.0 + Math.Exp(-calibratedLogit));
                    calibrated[i] = Math.Clamp(calibratedProbability, 1e-9, 1 - 1e-9);
                    sum += calibrated[i];
                }

                if (sum <= 0)
                {
                    continue;
                }

                for (int i = 0; i < calibrated.Length; i++)
                {
                    predictions.Add((float)(calibrated[i] / sum));
                    labels.Add((float)observation.Labels[i]);
                    raceIds.Add(observation.RaceId);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static IReadOnlyList<PlattParameters> RankBucketParametersFor(
            Observation observation,
            IReadOnlyList<PlattParameters> parameters)
        {
            var output = new PlattParameters[observation.FieldSize];
            for (int i = 0; i < output.Length; i++)
            {
                int bucket = RankBucketForRank(observation.MarketRanks[i]);
                output[i] = parameters[Math.Clamp(bucket, 0, parameters.Count - 1)];
            }

            return output;
        }

        private static IReadOnlyList<PlattParameters> FieldBucketParametersFor(
            Observation observation,
            IReadOnlyList<PlattParameters> parameters)
        {
            int bucket = FieldBucket(observation.FieldSize);
            var output = new PlattParameters[observation.FieldSize];
            for (int i = 0; i < output.Length; i++)
            {
                output[i] = parameters[Math.Clamp(bucket, 0, parameters.Count - 1)];
            }

            return output;
        }

        private static PlattParameters FitPlatt(
            IReadOnlyList<Observation> observations,
            Func<Observation, int, bool> bucketPredicate,
            string bucketName,
            PlattParameters? fallback = null)
        {
            var rows = new List<(double Logit, double Label)>();
            foreach (var observation in observations)
            {
                for (int i = 0; i < observation.ModelProbabilities.Length; i++)
                {
                    if (!bucketPredicate(observation, i))
                    {
                        continue;
                    }

                    double p = Math.Clamp(observation.ModelProbabilities[i], 1e-6, 1 - 1e-6);
                    rows.Add((Math.Log(p / (1 - p)), observation.Labels[i]));
                }
            }

            if (rows.Count < 200)
            {
                return fallback ?? new PlattParameters
                {
                    Bucket = bucketName,
                    Runners = rows.Count,
                    Intercept = 0,
                    Slope = 1
                };
            }

            double bestLoss = double.MaxValue;
            double bestA = 0;
            double bestB = 1;
            for (double a = -0.8; a <= 0.8001; a += 0.05)
            {
                for (double b = 0.5; b <= 1.5001; b += 0.05)
                {
                    double loss = 0;
                    foreach (var (logit, label) in rows)
                    {
                        double z = a + b * logit;
                        double p = 1.0 / (1.0 + Math.Exp(-z));
                        p = Math.Clamp(p, 1e-7, 1 - 1e-7);
                        loss -= label * Math.Log(p) + (1 - label) * Math.Log(1 - p);
                    }

                    if (loss < bestLoss)
                    {
                        bestLoss = loss;
                        bestA = a;
                        bestB = b;
                    }
                }
            }

            return new PlattParameters
            {
                Bucket = bucketName,
                Runners = rows.Count,
                Intercept = Math.Round(bestA, 4),
                Slope = Math.Round(bestB, 4)
            };
        }

        private static int RankBucketForRank(int rank)
        {
            return rank switch
            {
                1 => 0,
                2 => 1,
                3 => 2,
                <= 6 => 3,
                _ => 4
            };
        }

        private static int FieldBucket(int fieldSize)
        {
            return fieldSize <= 8 ? 0 : fieldSize <= 12 ? 1 : 2;
        }

        private static bool TryGetDouble(
            IReadOnlyDictionary<string, object?> row,
            string key,
            out double value)
        {
            value = 0;
            if (!row.TryGetValue(key, out var raw) || raw is null)
            {
                return false;
            }

            try
            {
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                return double.IsFinite(value);
            }
            catch
            {
                return false;
            }
        }
    }
}
