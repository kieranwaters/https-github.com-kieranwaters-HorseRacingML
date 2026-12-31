using System.Diagnostics;
using Dapper;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Reduced-scale A/B on the normal TensorFlow/RaceSoftmax MLP pipeline.
    /// The baseline trains on modern races only; the treatment adds dated
    /// pre-1988 clean races with a parsed winner and resolved horse identities
    /// to the training split only. Dated pre-1988 rows are temporarily
    /// materialised in Race/RunnerResult/Horse/Course with a marker and always
    /// cleaned up; they never participate in dev/test and never persist as a
    /// model artifact.
    /// </summary>
    public static class Pre1988MlpAbBenchmark
    {
        public sealed class Report
        {
            public string Scope { get; set; } = "reduced-sample-normal-mlp";
            public DateTime GeneratedUtc { get; set; }
            public DateTime MinimumModernDate { get; set; }
            public int MaxModernRaces { get; set; }
            public int Epochs { get; set; }
            public int Seed { get; set; }
            public string? FeatureBlocks { get; set; }
            public int FeatureCount { get; set; }
            public int ModernTargetRaces { get; set; }
            public int ModernTrainRaces { get; set; }
            public int ModernDevRaces { get; set; }
            public int ModernTestRaces { get; set; }
            public int Pre1988ImportedRaces { get; set; }
            public int Pre1988TrainingRaces { get; set; }
            public int Pre1988ImportedRunners { get; set; }
            public int Pre1988ImportedHorses { get; set; }
            public Metrics Baseline { get; set; } = new();
            public Metrics WithPre1988 { get; set; } = new();
            public Metrics Delta { get; set; } = new();
            public double TestRaceLogLossDeltaStdError { get; set; }
            public double TestRaceLogLossDeltaCiLow { get; set; }
            public double TestRaceLogLossDeltaCiHigh { get; set; }
        }

        public sealed class Metrics
        {
            public int TrainRaces { get; set; }
            public int TrainRows { get; set; }
            public int DevRaces { get; set; }
            public int TestRaces { get; set; }
            public double DevRunnerLogLoss { get; set; }
            public double DevRaceLogLoss { get; set; }
            public double DevBrier { get; set; }
            public double DevTop1Accuracy { get; set; }
            public double DevTop3Accuracy { get; set; }
            public double TestRunnerLogLoss { get; set; }
            public double TestRaceLogLoss { get; set; }
            public double TestBrier { get; set; }
            public double TestTop1Accuracy { get; set; }
            public double TestTop3Accuracy { get; set; }
            public double? TestMarketRaceLogLoss { get; set; }
            public int? BestDevEpoch { get; set; }
            public double ValidationTemperature { get; set; }
        }

        private sealed class ArmResult
        {
            public Metrics Metrics { get; set; } = new();
            public int FeatureCount { get; set; }
            public List<int> TestRaceIds { get; set; } = new();
            public List<float> TestLabels { get; set; } = new();
            public List<float> TestPredictions { get; set; } = new();
        }

        private static long WorkingSetMb()
            => Process.GetCurrentProcess().WorkingSet64 / (1024L * 1024L);

        private static void ReleaseMemory(Action<string> log, string phase)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            log($"[pre1988-mlp-ab] {phase} memory: workingSet={WorkingSetMb()} MB, managed={GC.GetTotalMemory(false) / (1024L * 1024L)} MB");
        }

        public static Report Run(
            IConfiguration configuration,
            string connectionString,
            int maxModernRaces = 5000,
            int epochs = 4,
            int seed = 42,
            DateTime? minimumModernDate = null,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ArgumentException("A SQL Server connection string is required.", nameof(connectionString));
            }

            log ??= Console.WriteLine;
            DateTime minDate = (minimumModernDate ?? new DateTime(2017, 1, 1)).Date;
            maxModernRaces = Math.Max(1000, maxModernRaces);
            epochs = Math.Clamp(epochs, 1, 30);

            var repository = new RacingRepository(connectionString);
            var reference = repository.GetActiveMLParameter()
                ?? repository.GetBestMLParameter()
                ?? throw new InvalidOperationException("No MLParameters row is available as the reference model.");
            if (!string.IsNullOrWhiteSpace(reference.FeatureBlocks))
            {
                configuration["Training:FeatureBlocks"] = reference.FeatureBlocks;
            }

            log(
                $"[pre1988-mlp-ab] reference parameter {reference.Id}, blocks={reference.FeatureBlocks ?? "(default)"}, " +
                $"epochs override={epochs}, seed={seed}");

            var targetRaceIds = LoadTargetRaceIds(connectionString, minDate, maxModernRaces);
            if (targetRaceIds.Count < 100)
            {
                throw new InvalidOperationException(
                    $"Not enough modern priced races from {minDate:yyyy-MM-dd} for the MLP A/B benchmark.");
            }

            int testCount = Math.Max(1, (int)Math.Round(targetRaceIds.Count * 0.10));
            int devCount = Math.Max(1, (int)Math.Round(targetRaceIds.Count * 0.10));
            if (testCount + devCount >= targetRaceIds.Count)
            {
                throw new InvalidOperationException("Unable to create modern train/dev/test splits.");
            }

            int testStart = targetRaceIds.Count - testCount;
            int devStart = testStart - devCount;
            var trainIds = targetRaceIds.Take(devStart).ToHashSet();
            var devIds = targetRaceIds.Skip(devStart).Take(devCount).ToHashSet();
            var testIds = targetRaceIds.Skip(testStart).ToHashSet();
            var trainDevIds = new HashSet<int>(trainIds);
            trainDevIds.UnionWith(devIds);
            var allTargetIds = targetRaceIds.ToHashSet();
            log(
                $"[pre1988-mlp-ab] modern target={targetRaceIds.Count}: train={trainIds.Count}, dev={devIds.Count}, test={testIds.Count}");

            log($"[pre1988-mlp-ab] starting baseline arm; memory={WorkingSetMb()} MB");
            var baseline = RunBaselineArm(
                configuration,
                connectionString,
                reference,
                minDate,
                allTargetIds,
                trainIds,
                devIds,
                testIds,
                trainDevIds,
                epochs,
                seed,
                log);
            int baselineFeatureCount = baseline.FeatureCount;
            ReleaseMemory(log, "after baseline");

            var importer = new Pre1988MlpExperimentImporter(connectionString);
            var imported = importer.Import();
            ArmResult treatment;
            int treatmentFeatureCount;
            bool treatmentRowsCleaned = false;
            try
            {
                log(
                    $"[pre1988-mlp-ab] temporarily materialised pre-1988 state history: {imported.RaceIds.Count} dated races " +
                    $"({imported.TrainingRaceIds.Count} with winner usable for training), " +
                    $"{imported.RunnerRows} runners, {imported.HorseRows} horses, {imported.CourseRows} courses");
                var oldTrainingIds = imported.TrainingRaceIds.ToHashSet();
                var treatmentAllIds = new HashSet<int>(allTargetIds);
                treatmentAllIds.UnionWith(oldTrainingIds);
                var treatmentTrainIds = new HashSet<int>(trainIds);
                treatmentTrainIds.UnionWith(oldTrainingIds);
                var treatmentTrainDevIds = new HashSet<int>(trainDevIds);
                treatmentTrainDevIds.UnionWith(oldTrainingIds);

                var treatmentTrainer = new HyperparameterTrainer(configuration);
                var treatmentFull = treatmentTrainer.LoadEncodedTrainingDataset(
                    includeRaceIds: treatmentAllIds,
                    includeIdentifiers: false,
                    minimumRaceDate: minDate,
                    requireMarketPrice: false,
                    metadataRaceIds: trainIds,
                    marketBlind: reference.MarketBlind ?? false);
                treatmentFeatureCount = treatmentFull.FeatureCount;
                if (treatmentFeatureCount != baselineFeatureCount)
                {
                    throw new InvalidOperationException(
                        $"Feature schema mismatch: baseline={baselineFeatureCount}, treatment={treatmentFeatureCount}.");
                }

                var treatmentDevView = HyperparameterTrainer.SplitDataset(treatmentFull, treatmentTrainIds, devIds);
                var treatmentTestView = HyperparameterTrainer.SplitDataset(treatmentFull, treatmentTrainDevIds, testIds);
                log(
                    $"[pre1988-mlp-ab] treatment rows: train={treatmentDevView.TrainingRaces.Sum(race => race.Runners.Count)}, " +
                    $"dev={treatmentDevView.ValidationRaces.Sum(race => race.Runners.Count)}, " +
                    $"test={treatmentTestView.ValidationRaces.Sum(race => race.Runners.Count)}");

                // Clean up immediately after the in-memory dataset has been encoded.
                importer.Cleanup();
                treatmentRowsCleaned = true;
                log($"[pre1988-mlp-ab] treatment encoded; temporary database rows cleaned; memory={WorkingSetMb()} MB");
                treatment = TrainAndEvaluateArm(
                    treatmentTrainer,
                    configuration,
                    reference,
                    treatmentDevView,
                    treatmentTestView,
                    epochs,
                    seed,
                    log,
                    "with-pre1988");
            }
            finally
            {
                if (!treatmentRowsCleaned)
                {
                    try
                    {
                        importer.Cleanup();
                    }
                    catch (Exception cleanupEx)
                    {
                        log($"[pre1988-mlp-ab] cleanup warning: {cleanupEx.Message}");
                    }
                }
            }

            var report = new Report
            {
                GeneratedUtc = DateTime.UtcNow,
                MinimumModernDate = minDate,
                MaxModernRaces = maxModernRaces,
                Epochs = epochs,
                Seed = seed,
                FeatureBlocks = reference.FeatureBlocks,
                FeatureCount = baselineFeatureCount,
                ModernTargetRaces = targetRaceIds.Count,
                ModernTrainRaces = trainIds.Count,
                ModernDevRaces = devIds.Count,
                ModernTestRaces = testIds.Count,
                Pre1988ImportedRaces = imported.RaceIds.Count,
                Pre1988TrainingRaces = imported.TrainingRaceIds.Count,
                Pre1988ImportedRunners = imported.RunnerRows,
                Pre1988ImportedHorses = imported.HorseRows,
                Baseline = baseline.Metrics,
                WithPre1988 = treatment.Metrics,
                Delta = Subtract(treatment.Metrics, baseline.Metrics)
            };

            var baselineLosses = PerRaceWinnerLogLoss(baseline.TestRaceIds, baseline.TestLabels, baseline.TestPredictions);
            var treatmentLosses = PerRaceWinnerLogLoss(treatment.TestRaceIds, treatment.TestLabels, treatment.TestPredictions);
            var (se, low, high) = PairedBootstrap(treatmentLosses, baselineLosses, seed);
            report.TestRaceLogLossDeltaStdError = se;
            report.TestRaceLogLossDeltaCiLow = low;
            report.TestRaceLogLossDeltaCiHigh = high;

            log(
                $"[pre1988-mlp-ab] baseline test race LL {report.Baseline.TestRaceLogLoss:F5} / Brier {report.Baseline.TestBrier:F5} / " +
                $"top1 {report.Baseline.TestTop1Accuracy:P2}");
            log(
                $"[pre1988-mlp-ab] with-pre1988 test race LL {report.WithPre1988.TestRaceLogLoss:F5} / Brier {report.WithPre1988.TestBrier:F5} / " +
                $"top1 {report.WithPre1988.TestTop1Accuracy:P2}");
            log(
                $"[pre1988-mlp-ab] delta test race LL {report.Delta.TestRaceLogLoss:+0.00000;-0.00000;0.00000} " +
                $"(95% CI {report.TestRaceLogLossDeltaCiLow:+0.00000;-0.00000;0.00000} .. " +
                $"{report.TestRaceLogLossDeltaCiHigh:+0.00000;-0.00000;0.00000}), " +
                $"Brier {report.Delta.TestBrier:+0.00000;-0.00000;0.00000}, top1 {report.Delta.TestTop1Accuracy:+0.00%;-0.00%;0.00%}");
            return report;
        }

        private static ArmResult RunBaselineArm(
            IConfiguration configuration,
            string connectionString,
            MLParameter reference,
            DateTime minDate,
            HashSet<int> allTargetIds,
            HashSet<int> trainIds,
            HashSet<int> devIds,
            HashSet<int> testIds,
            HashSet<int> trainDevIds,
            int epochs,
            int seed,
            Action<string> log)
        {
            var trainer = new HyperparameterTrainer(configuration);
            var full = trainer.LoadEncodedTrainingDataset(
                includeRaceIds: allTargetIds,
                includeIdentifiers: false,
                minimumRaceDate: minDate,
                requireMarketPrice: false,
                metadataRaceIds: trainIds,
                marketBlind: reference.MarketBlind ?? false);
            log($"[pre1988-mlp-ab] baseline encoded features={full.FeatureCount}; memory={WorkingSetMb()} MB");
            var devView = HyperparameterTrainer.SplitDataset(full, trainIds, devIds);
            var testView = HyperparameterTrainer.SplitDataset(full, trainDevIds, testIds);
            var baseline = TrainAndEvaluateArm(
                trainer,
                configuration,
                reference,
                devView,
                testView,
                epochs,
                seed,
                log,
                "baseline");
            baseline.FeatureCount = full.FeatureCount;
            return baseline;
        }

        private static ArmResult TrainAndEvaluateArm(
            HyperparameterTrainer trainer,
            IConfiguration configuration,
            MLParameter reference,
            HyperparameterTrainer.TrainingDataset devView,
            HyperparameterTrainer.TrainingDataset testView,
            int epochs,
            int seed,
            Action<string> log,
            string label)
        {
            var model = PaceFeatureBenchmark.Clone(reference, seed);
            model.RunDate = DateTime.UtcNow;
            model.Folds = 1;
            model.Fold = null;
            model.Objective ??= configuration.GetValue<string>("Training:Objective") ?? "RaceSoftmax";
            model.MarketOffsetMode ??= HyperparameterTrainer.NormalizeOffsetMode(
                configuration.GetValue<string>("Training:MarketOffsetMode") ?? "LogProb");
            model.MarketBlind ??= configuration.GetValue<bool?>("Training:MarketBlind") ?? false;
            model.RaceBatchSize ??= Math.Max(1, configuration.GetValue<int?>("Training:RaceBatchSize") ?? 64);
            model.WinRateAlpha ??= configuration.GetValue<double?>("Training:WinRateAlpha") ?? 1.0;
            model.WinRateBeta ??= configuration.GetValue<double?>("Training:WinRateBeta") ?? 9.0;
            model.NormalizationMode ??= string.Equals(model.Objective, "Binary", StringComparison.OrdinalIgnoreCase)
                ? "PerRaceNormalized"
                : "PerRaceSoftmax";
            model.Epochs = epochs;

            int trainRows = devView.TrainingRaces.Sum(race => race.Runners.Count);
            int devRows = devView.ValidationRaces.Sum(race => race.Runners.Count);
            int testRows = testView.ValidationRaces.Sum(race => race.Runners.Count);
            log(
                $"[pre1988-mlp-ab] {label}: train={devView.TrainingRaces.Count} races/{trainRows} rows, " +
                $"dev={devView.ValidationRaces.Count}/{devRows}, test={testView.ValidationRaces.Count}/{testRows}; " +
                $"training dev model ({model.Units} units, {model.Layers} layers, {model.Epochs} epochs)");

            var devResult = trainer.Train(
                model,
                0,
                1,
                devView,
                persistWeights: false,
                earlyStopOnValidation: true);
            var devMetrics = RaceMetrics.Compute(
                devResult.ValidationRaceIds,
                devResult.ValidationPredictions,
                devResult.ValidationLabels);
            log(
                $"[pre1988-mlp-ab] {label} dev: race LL {devMetrics.RaceLogLoss:F5}, Brier {devMetrics.Brier:F5}, " +
                $"top1 {devMetrics.Top1Accuracy:P2}, bestEpoch={devResult.BestEpoch?.ToString() ?? "none"}");

            int chosenEpochs = devResult.BestEpoch.HasValue
                ? Math.Max(1, devResult.BestEpoch.Value + 1)
                : model.Epochs;
            var finalModel = PaceFeatureBenchmark.Clone(model, devResult.Seed);
            finalModel.Epochs = chosenEpochs;
            log($"[pre1988-mlp-ab] {label}: retraining on train+dev with {chosenEpochs} epochs");
            var testResult = trainer.Train(
                finalModel,
                0,
                1,
                testView,
                persistWeights: false,
                temperatureOverride: (float)devResult.ValidationTemperature,
                earlyStopOnValidation: false);
            var testMetrics = RaceMetrics.Compute(
                testResult.ValidationRaceIds,
                testResult.ValidationPredictions,
                testResult.ValidationLabels);
            log(
                $"[pre1988-mlp-ab] {label} test: race LL {testMetrics.RaceLogLoss:F5}, Brier {testMetrics.Brier:F5}, " +
                $"top1 {testMetrics.Top1Accuracy:P2}, top3 {testMetrics.Top3Accuracy:P2}");

            return new ArmResult
            {
                FeatureCount = devView.FeatureCount,
                Metrics = new Metrics
                {
                    TrainRaces = devView.TrainingRaces.Count,
                    TrainRows = trainRows,
                    DevRaces = devView.ValidationRaces.Count,
                    TestRaces = testView.ValidationRaces.Count,
                    DevRunnerLogLoss = devMetrics.RunnerLogLoss,
                    DevRaceLogLoss = devMetrics.RaceLogLoss,
                    DevBrier = devMetrics.Brier,
                    DevTop1Accuracy = devMetrics.Top1Accuracy,
                    DevTop3Accuracy = devMetrics.Top3Accuracy,
                    TestRunnerLogLoss = testMetrics.RunnerLogLoss,
                    TestRaceLogLoss = testMetrics.RaceLogLoss,
                    TestBrier = testMetrics.Brier,
                    TestTop1Accuracy = testMetrics.Top1Accuracy,
                    TestTop3Accuracy = testMetrics.Top3Accuracy,
                    BestDevEpoch = devResult.BestEpoch,
                    ValidationTemperature = devResult.ValidationTemperature
                },
                TestRaceIds = testResult.ValidationRaceIds.ToList(),
                TestLabels = testResult.ValidationLabels.ToList(),
                TestPredictions = testResult.ValidationPredictions.ToList()
            };
        }

        private static Metrics Subtract(Metrics treatment, Metrics baseline)
            => new()
            {
                TrainRaces = treatment.TrainRaces - baseline.TrainRaces,
                TrainRows = treatment.TrainRows - baseline.TrainRows,
                DevRaces = treatment.DevRaces - baseline.DevRaces,
                TestRaces = treatment.TestRaces - baseline.TestRaces,
                DevRunnerLogLoss = treatment.DevRunnerLogLoss - baseline.DevRunnerLogLoss,
                DevRaceLogLoss = treatment.DevRaceLogLoss - baseline.DevRaceLogLoss,
                DevBrier = treatment.DevBrier - baseline.DevBrier,
                DevTop1Accuracy = treatment.DevTop1Accuracy - baseline.DevTop1Accuracy,
                DevTop3Accuracy = treatment.DevTop3Accuracy - baseline.DevTop3Accuracy,
                TestRunnerLogLoss = treatment.TestRunnerLogLoss - baseline.TestRunnerLogLoss,
                TestRaceLogLoss = treatment.TestRaceLogLoss - baseline.TestRaceLogLoss,
                TestBrier = treatment.TestBrier - baseline.TestBrier,
                TestTop1Accuracy = treatment.TestTop1Accuracy - baseline.TestTop1Accuracy,
                TestTop3Accuracy = treatment.TestTop3Accuracy - baseline.TestTop3Accuracy
            };

        private static List<int> LoadTargetRaceIds(string connectionString, DateTime minDate, int maxRaces)
        {
            using var connection = new SqlConnection(connectionString);
            connection.Open();
            var ids = connection.Query<int>(@"
SELECT r.RaceId
FROM dbo.Race r
WHERE r.RaceDate >= @MinDate
  AND r.RaceDate <= @MaxDate
  AND EXISTS (
      SELECT 1 FROM dbo.RunnerResult rr
      WHERE rr.RaceId = r.RaceId
        AND (
            (rr.OpeningFraction IS NOT NULL AND LTRIM(RTRIM(rr.OpeningFraction)) <> '')
            OR (rr.MarketAnchorPrice IS NOT NULL AND rr.MarketAnchorPrice > 1)
        )
  )
ORDER BY r.RaceDate,
         CASE WHEN r.ScheduledOff IS NULL THEN 1 ELSE 0 END,
         r.ScheduledOff,
         r.RaceId;",
                new { MinDate = minDate, MaxDate = DateTime.Today }).ToList();
            if (ids.Count > maxRaces)
            {
                ids = ids.Skip(ids.Count - maxRaces).ToList();
            }

            return ids;
        }

        private static Dictionary<int, double> PerRaceWinnerLogLoss(
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> labels,
            IReadOnlyList<float> probabilities)
        {
            var losses = new Dictionary<int, double>();
            int count = Math.Min(raceIds.Count, Math.Min(labels.Count, probabilities.Count));
            int i = 0;
            while (i < count)
            {
                int raceId = raceIds[i];
                int end = i;
                double winnerLoss = 0;
                while (end < count && raceIds[end] == raceId)
                {
                    if (labels[end] > 0.5f)
                    {
                        double p = Math.Clamp(probabilities[end], 1e-9f, 1f);
                        winnerLoss = -Math.Log(p);
                        break;
                    }

                    end++;
                }

                losses[raceId] = winnerLoss;
                while (end < count && raceIds[end] == raceId)
                {
                    end++;
                }

                i = end;
            }

            return losses;
        }

        private static (double StdError, double Low, double High) PairedBootstrap(
            Dictionary<int, double> treatment,
            Dictionary<int, double> baseline,
            int seed)
        {
            var common = treatment.Keys.Where(baseline.ContainsKey).ToList();
            if (common.Count == 0)
            {
                return (0, 0, 0);
            }

            double mean = common.Average(id => treatment[id] - baseline[id]);
            double variance = common.Count > 1
                ? common.Sum(id => Math.Pow((treatment[id] - baseline[id]) - mean, 2)) / (common.Count - 1)
                : 0;
            double se = Math.Sqrt(variance / common.Count);
            var random = new Random(seed);
            var deltas = common.Select(id => treatment[id] - baseline[id]).ToArray();
            var bootstrapMeans = new double[500];
            for (int b = 0; b < bootstrapMeans.Length; b++)
            {
                double sum = 0;
                for (int j = 0; j < deltas.Length; j++)
                {
                    sum += deltas[random.Next(deltas.Length)];
                }

                bootstrapMeans[b] = sum / deltas.Length;
            }

            Array.Sort(bootstrapMeans);
            return (se,
                bootstrapMeans[(int)(bootstrapMeans.Length * 0.025)],
                bootstrapMeans[(int)(bootstrapMeans.Length * 0.975)]);
        }
    }
}
