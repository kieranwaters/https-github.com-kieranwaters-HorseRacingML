using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.ML;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Chronological out-of-fold stacker benchmark. Rolling-origin folds train
    /// an MLP and a LightGBM ranker on earlier races and score a later fold,
    /// producing out-of-fold predictions. A small race-conditional logistic
    /// meta-model then combines the two base models, the no-vig market
    /// probability and pre-race context features (field size, market entropy,
    /// race type, surface and class). The final base models are trained on the
    /// full train window and the frozen stacker is evaluated once on dev and
    /// test. Nothing is persisted or activated.
    /// </summary>
    public static class OofStackerBenchmark
    {
        public sealed class MetricsDto
        {
            public double RaceLogLoss { get; init; }
            public double RunnerLogLoss { get; init; }
            public double Top1Accuracy { get; init; }
            public double Top3Accuracy { get; init; }
            public double Brier { get; init; }
            public double PseudoR2 { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
        }

        public sealed class Report
        {
            public int TemplateParameterId { get; init; }
            public int Folds { get; init; }
            public int Epochs { get; init; }
            public int Seed { get; init; }
            public int FeatureCount { get; init; }
            public int TrainRaces { get; init; }
            public int DevRaces { get; init; }
            public int TestRaces { get; init; }
            public int OofRaces { get; init; }
            public int OofRunners { get; init; }
            public double LgbTemperature { get; init; }
            public double LgbMarketWeight { get; init; }
            public List<double> MetaWeights { get; init; } = new();
            public MetricsDto? OofMlp { get; init; }
            public MetricsDto? OofLgb { get; init; }
            public MetricsDto? OofMarket { get; init; }
            public MetricsDto? OofSp { get; init; }
            public MetricsDto? DevMlp { get; init; }
            public MetricsDto? DevLgb { get; init; }
            public MetricsDto? DevMarket { get; init; }
            public MetricsDto? DevSp { get; init; }
            public MetricsDto? DevStacker { get; init; }
            public MetricsDto? TestMlp { get; init; }
            public MetricsDto? TestLgb { get; init; }
            public MetricsDto? TestMarket { get; init; }
            public MetricsDto? TestSp { get; init; }
            public MetricsDto? TestStacker { get; init; }
        }

        private sealed class RacePrediction
        {
            public int RaceId { get; init; }
            public DateTime RaceDate { get; init; }
            public string RaceType { get; init; } = "unknown";
            public string Surface { get; init; } = "unknown";
            public int RaceClass { get; init; }
            public double Entropy { get; init; }
            public double[] Ml { get; init; } = Array.Empty<double>();
            public double[] Lgb { get; init; } = Array.Empty<double>();
            public double[] Market { get; init; } = Array.Empty<double>();
            public double[] Sp { get; init; } = Array.Empty<double>();
            public double[] Labels { get; init; } = Array.Empty<double>();
            public int FieldSize => Labels.Length;
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            MLParameter template,
            int folds,
            int? epochsOverride,
            int seed,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;
            folds = Math.Clamp(folds, 3, 8);

            var trainingStart = template.TrainingStartDate
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
                ?? new DateTime(2017, 1, 1);
            var stackerStartOverride = configuration.GetValue<DateTime?>("Training:StackerMinimumRaceDate");
            if (stackerStartOverride.HasValue)
            {
                trainingStart = stackerStartOverride.Value.Date;
            }
            var devStart = template.DevStartDate ?? trainingStart.AddYears(8);
            var devEnd = template.DevEndDate ?? devStart.AddYears(1);
            var testStart = template.TestStartDate ?? devEnd.AddDays(1);
            var testEnd = template.TestEndDate ?? testStart.AddYears(1);

            bool requirePreOffPrice = configuration.GetValue<bool?>("Training:RequirePreOffPrice") ?? true;
            bool keepUnpriced = configuration.GetValue<bool?>("Training:KeepUnpricedRunners") ?? false;
            var trainIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(trainingStart, devStart.AddDays(-1)));
            var devIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(devStart, devEnd));
            var testIds = new HashSet<int>(repository.GetRaceIdsWithOpeningPrice(testStart, testEnd));
            var allIds = new HashSet<int>(trainIds);
            allIds.UnionWith(devIds);
            allIds.UnionWith(testIds);
            if (trainIds.Count < folds * 10 || devIds.Count == 0 || testIds.Count == 0)
            {
                throw new InvalidOperationException("Not enough train/dev/test races for the out-of-fold stacker benchmark.");
            }

            var stackerConfig = new ConfigurationBuilder().AddConfiguration(configuration);
            if (!string.IsNullOrWhiteSpace(template.FeatureBlocks))
            {
                stackerConfig.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = template.FeatureBlocks
                });
            }
            var stackerTrainer = new HyperparameterTrainer(stackerConfig.Build());
            var full = stackerTrainer.LoadEncodedTrainingDataset(
                includeRaceIds: allIds,
                includeIdentifiers: true,
                minimumRaceDate: stackerStartOverride.HasValue ? trainingStart : null,
                requireMarketPrice: !keepUnpriced,
                metadataRaceIds: trainIds,
                marketBlind: template.MarketBlind ?? false);

            var allRaces = full.Races.OrderBy(race => race.RaceDate).ThenBy(race => race.RaceId).ToList();
            var trainRaces = allRaces.Where(race => trainIds.Contains(race.RaceId)).ToList();
            int maxTrainRaces = configuration.GetValue<int?>("Training:StackerMaxTrainRaces") ?? 0;
            if (maxTrainRaces > 0 && trainRaces.Count > maxTrainRaces)
            {
                trainRaces = trainRaces.Skip(trainRaces.Count - maxTrainRaces).ToList();
                log($"[stacker] limiting training to the most recent {trainRaces.Count} races (StackerMaxTrainRaces={maxTrainRaces})");
            }
            var devRaces = allRaces.Where(race => devIds.Contains(race.RaceId)).ToList();
            var testRaces = allRaces.Where(race => testIds.Contains(race.RaceId)).ToList();

            int epochs = epochsOverride ?? Math.Max(4, (template.BestEpoch ?? 8));
            int lgbIterations = Math.Clamp(configuration.GetValue<int?>("Training:LightGbmIterations") ?? 200, 20, 2000);
            var ml = new MLContext(seed: seed);
            var parameter = BuildParameter(template, epochs, seed);
            log($"[stacker] {trainRaces.Count} train / {devRaces.Count} dev / {testRaces.Count} test races, {full.FeatureCount} features, folds {folds}, epochs {epochs}");

            // Chronological expanding-window folds. Chunk 0 is the initial
            // training seed; every later chunk gets an out-of-fold prediction
            // from models trained only on earlier chunks.
            int chunkSize = Math.Max(1, trainRaces.Count / folds);
            var chunks = new List<List<HyperparameterTrainer.RaceExample>>();
            for (int i = 0; i < folds; i++)
            {
                int start = i * chunkSize;
                int count = i == folds - 1 ? trainRaces.Count - start : chunkSize;
                chunks.Add(trainRaces.Skip(start).Take(Math.Max(0, count)).ToList());
            }

            var oof = new Dictionary<int, RacePrediction>();
            for (int fold = 1; fold < folds; fold++)
            {
                var foldTrain = chunks.Take(fold).SelectMany(list => list).ToList();
                var foldValid = chunks[fold];
                if (foldTrain.Count == 0 || foldValid.Count == 0)
                {
                    continue;
                }
                var trainSet = new HashSet<int>(foldTrain.Select(race => race.RaceId));
                var validSet = new HashSet<int>(foldValid.Select(race => race.RaceId));
                var view = HyperparameterTrainer.SplitDataset(full, trainSet, validSet);
                var viewTrainOnly = BuildTrainingOnly(full, view.TrainingRaces);

                log($"[stacker] OOF fold {fold}/{folds - 1}: train {foldTrain.Count}, valid {foldValid.Count}");
                var mlpResult = stackerTrainer.Train(
                    parameter,
                    0,
                    1,
                    viewTrainOnly,
                    persistWeights: false,
                    temperatureOverride: 1f,
                    earlyStopOnValidation: false);
                if (mlpResult.Model is not null)
                {
                    mlpResult.Model.ProbabilityExponent = 1f;
                }
                var mlpRuntime = mlpResult.Model is null
                    ? null
                    : TrainedModelRuntime.FromModel(mlpResult.Model, out _);
                var trainedLgb = TrainCalibratedLightGbm(
                    ml,
                    view.TrainingRaces,
                    full.FeatureCount,
                    lgbIterations,
                    log,
                    $"oof-fold-{fold}");
                var mlpPreds = ScoreMlp(mlpRuntime, view.ValidationRaces);
                var lgbPreds = ScoreLgb(ml, trainedLgb, view.ValidationRaces);
                foreach (var race in view.ValidationRaces)
                {
                    if (!mlpPreds.TryGetValue(race.RaceId, out var mlp) ||
                        !lgbPreds.TryGetValue(race.RaceId, out var lgb))
                    {
                        continue;
                    }
                    oof[race.RaceId] = BuildPrediction(race, mlp, lgb);
                }
            }

            if (oof.Count == 0)
            {
                throw new InvalidOperationException("The OOF stacker produced no out-of-fold races.");
            }

            var oofList = oof.Values.OrderBy(race => race.RaceDate).ThenBy(race => race.RaceId).ToList();
            var meta = FitMetaModel(oofList, log);
            log($"[stacker] meta-model trained on {oofList.Count} OOF races ({oofList.Sum(r => r.FieldSize)} runners); weights {string.Join(",", meta.Weights.Select(w => w.ToString("F3")))}");

            // Final base models trained on the full train window and scored
            // once on dev and test.
            var fullTrainOnly = BuildTrainingOnly(full, trainRaces);
            var finalMlp = stackerTrainer.Train(
                parameter,
                0,
                1,
                fullTrainOnly,
                persistWeights: false,
                temperatureOverride: 1f,
                earlyStopOnValidation: false);
            if (finalMlp.Model is not null)
            {
                finalMlp.Model.ProbabilityExponent = 1f;
            }
            var finalRuntime = finalMlp.Model is null
                ? null
                : TrainedModelRuntime.FromModel(finalMlp.Model, out _);
            var finalLgb = TrainCalibratedLightGbm(
                ml,
                trainRaces,
                full.FeatureCount,
                lgbIterations,
                log,
                "final");

            var devPred = BuildPredictions(devRaces, finalRuntime, ml, finalLgb);
            var testPred = BuildPredictions(testRaces, finalRuntime, ml, finalLgb);
            var report = new Report
            {
                TemplateParameterId = template.Id,
                Folds = folds,
                Epochs = epochs,
                Seed = seed,
                FeatureCount = full.FeatureCount,
                TrainRaces = trainRaces.Count,
                DevRaces = devRaces.Count,
                TestRaces = testRaces.Count,
                OofRaces = oofList.Count,
                OofRunners = oofList.Sum(race => race.FieldSize),
                LgbTemperature = finalLgb.Calibration.Temperature,
                LgbMarketWeight = finalLgb.Calibration.MarketWeight,
                MetaWeights = meta.Weights.ToList(),
                OofMlp = Evaluate(oofList, race => race.Ml),
                OofLgb = Evaluate(oofList, race => race.Lgb),
                OofMarket = Evaluate(oofList, race => race.Market),
                OofSp = Evaluate(oofList, race => race.Sp),
                DevMlp = Evaluate(devPred.Values.ToList(), race => race.Ml),
                DevLgb = Evaluate(devPred.Values.ToList(), race => race.Lgb),
                DevMarket = Evaluate(devPred.Values.ToList(), race => race.Market),
                DevSp = Evaluate(devPred.Values.ToList(), race => race.Sp),
                DevStacker = Evaluate(devPred.Values.ToList(), race => meta.Predict(race)),
                TestMlp = Evaluate(testPred.Values.ToList(), race => race.Ml),
                TestLgb = Evaluate(testPred.Values.ToList(), race => race.Lgb),
                TestMarket = Evaluate(testPred.Values.ToList(), race => race.Market),
                TestSp = Evaluate(testPred.Values.ToList(), race => race.Sp),
                TestStacker = Evaluate(testPred.Values.ToList(), race => meta.Predict(race))
            };
            log($"[stacker] OOF race LL MLP {report.OofMlp?.RaceLogLoss:F5}, LGB {report.OofLgb?.RaceLogLoss:F5}, " +
                $"market {report.OofMarket?.RaceLogLoss:F5}, SP {report.OofSp?.RaceLogLoss:F5}; " +
                $"test stacker {report.TestStacker?.RaceLogLoss:F5} vs MLP {report.TestMlp?.RaceLogLoss:F5}, " +
                $"market {report.TestMarket?.RaceLogLoss:F5}, SP {report.TestSp?.RaceLogLoss:F5}");
            return report;
        }

        private sealed class MetaModel
        {
            public double[] Mean { get; init; } = Array.Empty<double>();
            public double[] Std { get; init; } = Array.Empty<double>();
            public double[] Weights { get; init; } = Array.Empty<double>();

            public double[] Predict(RacePrediction race)
            {
                int n = race.FieldSize;
                var logits = new double[n];
                double max = double.NegativeInfinity;
                for (int i = 0; i < n; i++)
                {
                    var x = BuildFeatures(race, i);
                    double z = 0d;
                    for (int f = 0; f < Weights.Length; f++)
                    {
                        z += Weights[f] * (x[f] - Mean[f]) / Std[f];
                    }
                    logits[i] = z;
                    max = Math.Max(max, z);
                }
                double sum = 0d;
                var probs = new double[n];
                for (int i = 0; i < n; i++)
                {
                    probs[i] = Math.Exp(logits[i] - max);
                    sum += probs[i];
                }
                for (int i = 0; i < n; i++)
                {
                    probs[i] = sum > 0 ? probs[i] / sum : 1.0 / n;
                }
                return probs;
            }

            public static double[] BuildFeatures(RacePrediction race, int i)
            {
                double pMlp = Math.Clamp(race.Ml[i], 1e-9, 1d);
                double pLgb = Math.Clamp(race.Lgb[i], 1e-9, 1d);
                double pMarket = Math.Clamp(race.Market[i], 1e-9, 1d);
                double field = Math.Clamp(race.FieldSize / 20d, 0d, 2d);
                string type = race.RaceType?.ToLowerInvariant() ?? "unknown";
                return new[]
                {
                    Math.Log(pMlp),
                    Math.Log(pLgb),
                    Math.Log(pMarket),
                    field,
                    race.Entropy,
                    type == "flat" ? 1d : 0d,
                    type == "hurdle" ? 1d : 0d,
                    type == "chase" ? 1d : 0d,
                    race.Surface == "turf" ? 1d : 0d,
                    Math.Clamp(race.RaceClass, 0, 7) / 7d,
                    Math.Log(pMlp) * field,
                    Math.Log(pMarket) * race.Entropy
                };
            }
        }

        private static MetaModel FitMetaModel(IReadOnlyList<RacePrediction> races, Action<string> log)
        {
            int dim = 12;
            var mean = new double[dim];
            var std = new double[dim];
            int count = 0;
            foreach (var race in races)
            {
                for (int i = 0; i < race.FieldSize; i++)
                {
                    var x = MetaModel.BuildFeatures(race, i);
                    for (int f = 0; f < dim; f++) mean[f] += x[f];
                    count++;
                }
            }
            if (count == 0)
            {
                return new MetaModel { Mean = mean, Std = Enumerable.Repeat(1d, dim).ToArray(), Weights = new double[dim] };
            }
            for (int f = 0; f < dim; f++) mean[f] /= count;
            foreach (var race in races)
            {
                for (int i = 0; i < race.FieldSize; i++)
                {
                    var x = MetaModel.BuildFeatures(race, i);
                    for (int f = 0; f < dim; f++)
                    {
                        double d = x[f] - mean[f];
                        std[f] += d * d;
                    }
                }
            }
            for (int f = 0; f < dim; f++) std[f] = Math.Sqrt(Math.Max(1e-12, std[f] / count));
            if (std[3] < 1e-6) std[3] = 1d;

            var weights = new double[dim];
            weights[0] = 0.5;
            weights[1] = 0.3;
            weights[2] = 0.3;
            const double learningRate = 0.15;
            const double l2 = 0.002;
            const int epochs = 40;
            for (int epoch = 0; epoch < epochs; epoch++)
            {
                var grad = new double[dim];
                foreach (var race in races)
                {
                    int n = race.FieldSize;
                    if (n < 2) continue;
                    var x = new double[n][];
                    var logits = new double[n];
                    double max = double.NegativeInfinity;
                    for (int i = 0; i < n; i++)
                    {
                        x[i] = new double[dim];
                        var raw = MetaModel.BuildFeatures(race, i);
                        double z = 0d;
                        for (int f = 0; f < dim; f++)
                        {
                            x[i][f] = (raw[f] - mean[f]) / std[f];
                            z += weights[f] * x[i][f];
                        }
                        logits[i] = z;
                        max = Math.Max(max, z);
                    }
                    double sum = 0d;
                    var probs = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        probs[i] = Math.Exp(logits[i] - max);
                        sum += probs[i];
                    }
                    for (int i = 0; i < n; i++)
                    {
                        probs[i] = sum > 0 ? probs[i] / sum : 1.0 / n;
                        double diff = probs[i] - race.Labels[i];
                        for (int f = 0; f < dim; f++)
                        {
                            grad[f] += diff * x[i][f];
                        }
                    }
                }
                double scale = learningRate / Math.Max(1, races.Count);
                for (int f = 0; f < dim; f++)
                {
                    weights[f] -= scale * grad[f] + learningRate * l2 * weights[f];
                }
            }
            return new MetaModel { Mean = mean, Std = std, Weights = weights };
        }

        private static Dictionary<int, RacePrediction> BuildPredictions(
            IReadOnlyList<HyperparameterTrainer.RaceExample> races,
            TrainedModelRuntime? mlpRuntime,
            MLContext ml,
            TrainedLgb trainedLgb)
        {
            var mlp = ScoreMlp(mlpRuntime, races);
            var lgb = ScoreLgb(ml, trainedLgb, races);
            var result = new Dictionary<int, RacePrediction>();
            foreach (var race in races)
            {
                if (mlp.TryGetValue(race.RaceId, out var m) && lgb.TryGetValue(race.RaceId, out var l))
                {
                    result[race.RaceId] = BuildPrediction(race, m, l);
                }
            }
            return result;
        }

        private static RacePrediction BuildPrediction(
            HyperparameterTrainer.RaceExample race,
            double[] mlp,
            double[] lgb)
        {
            int n = race.Runners.Count;
            var market = new double[n];
            var labels = new double[n];
            var startingPrices = new decimal?[n];
            double marketSum = 0d;
            for (int i = 0; i < n; i++)
            {
                var runner = race.Runners[i];
                market[i] = runner.HasMarketPrice && runner.MarketProbability > 1e-9f
                    ? runner.MarketProbability
                    : 0d;
                marketSum += market[i];
                labels[i] = runner.Label >= 0.5f ? 1d : 0d;
                startingPrices[i] = runner.StartingPriceDecimal is decimal sp && sp > 1m
                    ? sp
                    : null;
            }
            var startingPriceProbabilities = MarketBookProbabilities.FromDecimalPrices(startingPrices);
            if (marketSum <= 0d)
            {
                for (int i = 0; i < n; i++) market[i] = 1d / Math.Max(1, n);
            }
            else
            {
                for (int i = 0; i < n; i++) market[i] /= marketSum;
            }
            double entropy = 0d;
            if (n > 1)
            {
                double maxEntropy = Math.Log(n);
                foreach (var p in market)
                {
                    if (p > 0d) entropy -= p * Math.Log(p);
                }
                entropy = maxEntropy > 0 ? Math.Clamp(entropy / maxEntropy, 0d, 1d) : 0d;
            }
            string surfaceRaw = race.Surface ?? "unknown";
            string normalizedSurface = surfaceRaw.ToLowerInvariant().Contains("all")
                || surfaceRaw.ToLowerInvariant().Contains("standard")
                || surfaceRaw.ToLowerInvariant().Contains("dirt")
                ? "allweather"
                : surfaceRaw.ToLowerInvariant().Contains("turf") ? "turf" : "unknown";
            string raceType = string.IsNullOrWhiteSpace(race.RaceType) ? "unknown" : race.RaceType!.ToLowerInvariant();
            return new RacePrediction
            {
                RaceId = race.RaceId,
                RaceDate = race.RaceDate,
                RaceType = raceType,
                Surface = normalizedSurface,
                RaceClass = race.RaceClass,
                Entropy = entropy,
                Ml = mlp,
                Lgb = lgb,
                Market = market,
                Sp = startingPriceProbabilities,
                Labels = labels
            };
        }

        private static Dictionary<int, double[]> ScoreMlp(
            TrainedModelRuntime? runtime,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var result = new Dictionary<int, double[]>();
            if (runtime is null)
            {
                return result;
            }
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

        private sealed class TrainedLgb
        {
            public ITransformer Model { get; init; } = null!;
            public LightGbmCalibration.Parameters Calibration { get; init; } = new();
        }

        private static TrainedLgb TrainCalibratedLightGbm(
            MLContext ml,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races,
            int featureCount,
            int iterations,
            Action<string> log,
            string label)
        {
            // Calibrate the ranker on a chronological tail of the training
            // window that is disjoint from the races used to fit the trees.
            // The calibration window is never future validation/test data.
            int calibrationCount = races.Count >= 50
                ? Math.Max(1, races.Count / 10)
                : 0;
            var lgbTrain = calibrationCount > 0
                ? races.Take(races.Count - calibrationCount).ToList()
                : races.ToList();
            var lgbCalibration = calibrationCount > 0
                ? races.Skip(races.Count - calibrationCount).ToList()
                : races.ToList();
            var model = LightGbmRankingModel.Train(
                ml,
                lgbTrain,
                featureCount,
                iterations: iterations);
            var rawScores = LightGbmRankingModel.PredictScores(ml, model, lgbCalibration);
            var raceIds = new List<int>();
            var labels = new List<float>();
            var examples = new List<HyperparameterTrainer.RunnerExample>();
            foreach (var race in lgbCalibration)
            {
                foreach (var runner in race.Runners)
                {
                    raceIds.Add(race.RaceId);
                    labels.Add(runner.Label);
                    examples.Add(runner);
                }
            }

            var calibration = LightGbmCalibration.Fit(
                rawScores,
                raceIds,
                labels,
                examples,
                fitMarketWeight: true);
            log(
                $"[stacker] {label} LightGBM calibration: T={calibration.Temperature:F4}, " +
                $"marketWeight={calibration.MarketWeight:F4}, calib races {lgbCalibration.Count}");
            return new TrainedLgb
            {
                Model = model,
                Calibration = calibration
            };
        }

        private static Dictionary<int, double[]> ScoreLgb(
            MLContext ml,
            TrainedLgb trained,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var result = new Dictionary<int, double[]>();
            if (races.Count == 0)
            {
                return result;
            }

            var rawScores = LightGbmRankingModel.PredictScores(ml, trained.Model, races);
            var raceIds = new List<int>();
            var examples = new List<HyperparameterTrainer.RunnerExample>();
            foreach (var race in races)
            {
                foreach (var runner in race.Runners)
                {
                    raceIds.Add(race.RaceId);
                    examples.Add(runner);
                }
            }

            var calibrated = LightGbmCalibration.Apply(rawScores, raceIds, examples, trained.Calibration);
            int offset = 0;
            foreach (var race in races)
            {
                int n = race.Runners.Count;
                if (offset + n <= calibrated.Length)
                {
                    var copy = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        copy[i] = calibrated[offset + i];
                    }
                    result[race.RaceId] = copy;
                }
                offset += n;
            }

            return result;
        }

        private static MetricsDto Evaluate(
            IReadOnlyList<RacePrediction> races,
            Func<RacePrediction, double[]> probabilitiesFor)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var race in races)
            {
                var probs = probabilitiesFor(race);
                double sum = 0d;
                foreach (double probability in probs)
                {
                    if (double.IsFinite(probability) && probability > 0d)
                    {
                        sum += probability;
                    }
                }

                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    // Skip races with no usable prediction for this variant
                    // (for example a missing starting-price book) instead of
                    // scoring them as a uniform distribution.
                    continue;
                }

                for (int i = 0; i < probs.Length; i++)
                {
                    double probability = double.IsFinite(probs[i]) && probs[i] > 0d
                        ? probs[i] / sum
                        : 0d;
                    predictions.Add((float)probability);
                    labels.Add((float)race.Labels[i]);
                    raceIds.Add(race.RaceId);
                }
            }
            var metrics = RaceMetrics.Compute(raceIds, predictions, labels);
            var information = RaceMetrics.ComputeInformationMetrics(raceIds, predictions, labels);
            return new MetricsDto
            {
                RaceLogLoss = metrics.RaceLogLoss,
                RunnerLogLoss = metrics.RunnerLogLoss,
                Top1Accuracy = metrics.Top1Accuracy,
                Top3Accuracy = metrics.Top3Accuracy,
                Brier = metrics.Brier,
                PseudoR2 = information.PseudoR2,
                RaceCount = metrics.RaceCount,
                RunnerCount = metrics.RunnerCount
            };
        }

        private static MLParameter BuildParameter(MLParameter template, int epochs, int seed)
        {
            return new MLParameter
            {
                RunDate = DateTime.UtcNow,
                Units = template.Units,
                Layers = template.Layers,
                Dropout = template.Dropout,
                LearningRate = template.LearningRate,
                Epochs = Math.Max(1, epochs),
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
        }

        private static HyperparameterTrainer.TrainingDataset BuildTrainingOnly(
            HyperparameterTrainer.TrainingDataset source,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            return new HyperparameterTrainer.TrainingDataset(
                races.ToList(),
                new List<HyperparameterTrainer.RaceExample>(),
                source.FeatureKeys,
                source.FeatureDimensions,
                source.StringMaps,
                source.Normalization,
                source.FeatureIndices);
        }
    }
}
