using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;
using Dapper;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Data.SqlClient;
using Microsoft.ML;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Fast screening A/B benchmark for the cleaned pre-1988 races. It uses
    /// resolved historical horse identities and a common no-market feature set
    /// that can be built for both pre-1988 OCR rows and modern rows. The
    /// baseline trains on modern races only; the treatment adds dated pre-1988
    /// races with a parsed winner to the training split. Dev/test races are
    /// identical modern priced races. This deliberately does not touch
    /// Race/RunnerResult or the persisted production model.
    /// </summary>
    public static class Pre1988AbBenchmark
    {
        public sealed class Report
        {
            public string Scope { get; set; } = "fast-no-market-proxy";
            public DateTime GeneratedUtc { get; set; }
            public DateTime MinimumModernDate { get; set; }
            public int MaxModernRaces { get; set; }
            public int ModernTargetRaces { get; set; }
            public int ModernTrainRaces { get; set; }
            public int ModernDevRaces { get; set; }
            public int ModernTestRaces { get; set; }
            public int Pre1988DatedRaces { get; set; }
            public int Pre1988TrainingRaces { get; set; }
            public int Pre1988TrainingRunners { get; set; }
            public int Pre1988HistoricalHorseIdentities { get; set; }
            public int FeatureCount { get; set; }
            public int Iterations { get; set; }
            public int Seed { get; set; }
            public Metrics Baseline { get; set; } = new();
            public Metrics WithPre1988 { get; set; } = new();
            public Metrics Delta { get; set; } = new();
            public double TestRaceLogLossDeltaStdError { get; set; }
            public double TestRaceLogLossDeltaCiLow { get; set; }
            public double TestRaceLogLossDeltaCiHigh { get; set; }
            public double BaselineCalibrationTemperature { get; set; }
            public double WithPre1988CalibrationTemperature { get; set; }
        }

        public sealed class Metrics
        {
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
            public int TrainRaces { get; set; }
            public int TrainRows { get; set; }
        }

        private const int TopCourseCount = 25;
        private const int BaseFeatureCount = 14 + TopCourseCount + 13 + 5;

        public static Report Run(
            string connectionString,
            int maxModernRaces = 30000,
            int iterations = 200,
            int seed = 42,
            DateTime? minimumModernDate = null,
            Action<string>? log = null)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new ArgumentException("A SQL Server connection string is required.", nameof(connectionString));
            }

            log ??= Console.WriteLine;
            DateTime minDate = (minimumModernDate ?? new DateTime(2017, 1, 1)).Date;
            maxModernRaces = Math.Max(1000, maxModernRaces);
            iterations = Math.Clamp(iterations, 20, 2000);

            using var connection = new SqlConnection(connectionString);
            connection.Open();
            var topCourses = LoadTopCourses(connection);
            var targetRaceIds = LoadTargetRaceIds(connection, minDate, maxModernRaces);

            log($"[pre1988-ab] modern target races={targetRaceIds.Count}, max={maxModernRaces}, minDate={minDate:yyyy-MM-dd}");
            var modernExamples = BuildModernExamples(
                connection,
                targetRaceIds,
                topCourses,
                log,
                out int modernTargetRaceCount);
            log($"[pre1988-ab] modern feature rows: {modernExamples.Count} race(s)");

            var old = BuildPre1988Examples(connection, topCourses, log);
            log($"[pre1988-ab] pre-1988 dated races processed={old.DatedRaces}, training races={old.TrainingExamples.Count}, " +
                $"training rows={old.TrainingExamples.Sum(r => r.Runners.Count)}, identities={old.IdentityCount}");

            if (modernExamples.Count < 50)
            {
                throw new InvalidOperationException("Not enough modern priced races for the pre-1988 A/B benchmark.");
            }

            int testCount = Math.Max(1, (int)Math.Round(modernExamples.Count * 0.10));
            int devCount = Math.Max(1, (int)Math.Round(modernExamples.Count * 0.10));
            if (testCount + devCount >= modernExamples.Count)
            {
                throw new InvalidOperationException("Unable to create dev/test splits for the pre-1988 A/B benchmark.");
            }

            int testStart = modernExamples.Count - testCount;
            int devStart = testStart - devCount;
            var modernTrain = modernExamples.Take(devStart).ToList();
            var dev = modernExamples.Skip(devStart).Take(devCount).ToList();
            var test = modernExamples.Skip(testStart).ToList();
            log($"[pre1988-ab] split modern: train={modernTrain.Count}, dev={dev.Count}, test={test.Count}");

            var baseline = TrainAndEvaluate(
                modernTrain,
                dev,
                test,
                iterations,
                seed,
                log,
                "baseline");
            var withOldTrain = old.TrainingExamples.Concat(modernTrain).ToList();
            var treatment = TrainAndEvaluate(
                withOldTrain,
                dev,
                test,
                iterations,
                seed,
                log,
                "with-pre1988");

            var report = new Report
            {
                GeneratedUtc = DateTime.UtcNow,
                MinimumModernDate = minDate,
                MaxModernRaces = maxModernRaces,
                ModernTargetRaces = modernTargetRaceCount,
                ModernTrainRaces = modernTrain.Count,
                ModernDevRaces = dev.Count,
                ModernTestRaces = test.Count,
                Pre1988DatedRaces = old.DatedRaces,
                Pre1988TrainingRaces = old.TrainingExamples.Count,
                Pre1988TrainingRunners = old.TrainingExamples.Sum(race => race.Runners.Count),
                Pre1988HistoricalHorseIdentities = old.IdentityCount,
                FeatureCount = BaseFeatureCount,
                Iterations = iterations,
                Seed = seed,
                Baseline = baseline.Metrics,
                WithPre1988 = treatment.Metrics,
                BaselineCalibrationTemperature = baseline.Temperature,
                WithPre1988CalibrationTemperature = treatment.Temperature,
                Delta = new Metrics
                {
                    TrainRaces = treatment.Metrics.TrainRaces - baseline.Metrics.TrainRaces,
                    TrainRows = treatment.Metrics.TrainRows - baseline.Metrics.TrainRows,
                    DevRunnerLogLoss = treatment.Metrics.DevRunnerLogLoss - baseline.Metrics.DevRunnerLogLoss,
                    DevRaceLogLoss = treatment.Metrics.DevRaceLogLoss - baseline.Metrics.DevRaceLogLoss,
                    DevBrier = treatment.Metrics.DevBrier - baseline.Metrics.DevBrier,
                    DevTop1Accuracy = treatment.Metrics.DevTop1Accuracy - baseline.Metrics.DevTop1Accuracy,
                    DevTop3Accuracy = treatment.Metrics.DevTop3Accuracy - baseline.Metrics.DevTop3Accuracy,
                    TestRunnerLogLoss = treatment.Metrics.TestRunnerLogLoss - baseline.Metrics.TestRunnerLogLoss,
                    TestRaceLogLoss = treatment.Metrics.TestRaceLogLoss - baseline.Metrics.TestRaceLogLoss,
                    TestBrier = treatment.Metrics.TestBrier - baseline.Metrics.TestBrier,
                    TestTop1Accuracy = treatment.Metrics.TestTop1Accuracy - baseline.Metrics.TestTop1Accuracy,
                    TestTop3Accuracy = treatment.Metrics.TestTop3Accuracy - baseline.Metrics.TestTop3Accuracy
                }
            };

            var baselineLosses = PerRaceWinnerLogLoss(baseline.TestRaceIds, baseline.TestLabels, baseline.TestProbabilities);
            var treatmentLosses = PerRaceWinnerLogLoss(treatment.TestRaceIds, treatment.TestLabels, treatment.TestProbabilities);
            var (se, low, high) = PairedBootstrap(treatmentLosses, baselineLosses, seed);
            report.TestRaceLogLossDeltaStdError = se;
            report.TestRaceLogLossDeltaCiLow = low;
            report.TestRaceLogLossDeltaCiHigh = high;

            log(
                $"[pre1988-ab] baseline test race LL {report.Baseline.TestRaceLogLoss:F5} / Brier {report.Baseline.TestBrier:F5} / " +
                $"top1 {report.Baseline.TestTop1Accuracy:P2}");
            log(
                $"[pre1988-ab] with-pre1988 test race LL {report.WithPre1988.TestRaceLogLoss:F5} / Brier {report.WithPre1988.TestBrier:F5} / " +
                $"top1 {report.WithPre1988.TestTop1Accuracy:P2}");
            log(
                $"[pre1988-ab] delta (treatment - baseline) test race LL {report.Delta.TestRaceLogLoss:+0.00000;-0.00000;0.00000} " +
                $"(95% CI {report.TestRaceLogLossDeltaCiLow:+0.00000;-0.00000;0.00000} .. " +
                $"{report.TestRaceLogLossDeltaCiHigh:+0.00000;-0.00000;0.00000}), " +
                $"Brier {report.Delta.TestBrier:+0.00000;-0.00000;0.00000}, top1 {report.Delta.TestTop1Accuracy:+0.00%;-0.00%;0.00%}");
            return report;
        }

        private static List<string> LoadTopCourses(SqlConnection connection)
        {
            return connection.Query<string>(@"
SELECT TOP (@Count) c.Name
FROM Race r
JOIN dbo.Course c ON c.CourseId = r.CourseId
WHERE r.RaceDate >= '1988-01-01'
GROUP BY c.Name
ORDER BY COUNT(*) DESC, c.Name;",
                new { Count = TopCourseCount }).ToList();
        }

        private static HashSet<int> LoadTargetRaceIds(SqlConnection connection, DateTime minDate, int maxRaces)
        {
            var ids = connection.Query<int>(@"
SELECT r.RaceId
FROM Race r
WHERE r.RaceDate >= @MinDate
  AND r.RaceDate <= @MaxDate
  AND EXISTS (
      SELECT 1 FROM RunnerResult rr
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

            return ids.ToHashSet();
        }

        private static List<HyperparameterTrainer.RaceExample> BuildModernExamples(
            SqlConnection connection,
            HashSet<int> targetRaceIds,
            IReadOnlyList<string> topCourses,
            Action<string> log,
            out int targetRaceCount)
        {
            var horseStates = new Dictionary<int, FormState>();
            var jockeyStates = new Dictionary<int, FormState>();
            var examples = new List<HyperparameterTrainer.RaceExample>();
            int processedRaces = 0;
            int targetValidRaces = 0;

            using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT r.RaceId, r.RaceDate, c.Name AS CourseName, r.RaceType, r.Surface,
       r.DistanceYards, r.RunnerCount, rr.HorseId, rr.JockeyId, rr.Age,
       rr.WeightLbs, rr.FinishPos
FROM Race r
JOIN RunnerResult rr ON rr.RaceId = r.RaceId
LEFT JOIN dbo.Course c ON c.CourseId = r.CourseId
WHERE r.RaceDate <= @MaxDate
ORDER BY r.RaceDate,
         CASE WHEN r.ScheduledOff IS NULL THEN 1 ELSE 0 END,
         r.ScheduledOff,
         r.RaceId,
         rr.RunnerResultId
OPTION (FORCE ORDER);";
            command.CommandTimeout = 300;
            command.Parameters.AddWithValue("@MaxDate", DateTime.Today);

            int currentRaceId = -1;
            var currentRows = new List<ModernRunnerRow>();
            string? courseName = null;
            string? raceType = null;
            string? surface = null;
            int? distanceYards = null;
            int declaredRunnerCount = 0;
            DateTime raceDate = default;

            void FlushRace()
            {
                if (currentRows.Count == 0)
                {
                    return;
                }

                processedRaces++;
                int fieldSize = currentRows.Count > 0 ? currentRows.Count : declaredRunnerCount;
                bool isTarget = targetRaceIds.Contains(currentRaceId);
                bool hasWinner = currentRows.Any(row => row.FinishPos == 1);
                if (isTarget && hasWinner && fieldSize >= 2)
                {
                    var runners = new List<HyperparameterTrainer.RunnerExample>(currentRows.Count);
                    foreach (var row in currentRows)
                    {
                        horseStates.TryGetValue(row.HorseId, out var horseState);
                        FormState? jockeyState = null;
                        if (row.JockeyId.HasValue)
                        {
                            jockeyStates.TryGetValue(row.JockeyId.Value, out jockeyState);
                        }

                        float[] features = BuildFeatures(
                            raceDate,
                            courseName,
                            raceType,
                            surface,
                            distanceYards,
                            fieldSize,
                            row.Age,
                            row.WeightLbs,
                            horseState,
                            jockeyState,
                            row.JockeyId.HasValue,
                            topCourses);
                        float label = row.FinishPos == 1 ? 1f : 0f;
                        runners.Add(new HyperparameterTrainer.RunnerExample(
                            currentRaceId,
                            features,
                            label,
                            row.HorseId,
                            horseName: null,
                            startingPriceDecimal: null,
                            finishPosition: row.FinishPos,
                            fieldSize: fieldSize));
                    }

                    examples.Add(new HyperparameterTrainer.RaceExample(
                        currentRaceId,
                        raceDate,
                        runners,
                        raceType,
                        surface));
                    targetValidRaces++;
                }

                foreach (var row in currentRows)
                {
                    UpdateState(horseStates, row.HorseId, raceDate, row.FinishPos, fieldSize);
                    if (row.JockeyId.HasValue)
                    {
                        UpdateState(jockeyStates, row.JockeyId.Value, raceDate, row.FinishPos, fieldSize);
                    }
                }

                currentRows.Clear();
                currentRaceId = -1;
            }

            using var reader = command.ExecuteReader(CommandBehavior.SequentialAccess);
            while (reader.Read())
            {
                int raceId = reader.GetInt32(0);
                if (raceId != currentRaceId)
                {
                    FlushRace();
                    currentRaceId = raceId;
                    raceDate = reader.GetDateTime(1);
                    courseName = reader.IsDBNull(2) ? null : reader.GetString(2);
                    raceType = reader.IsDBNull(3) ? null : reader.GetString(3);
                    surface = reader.IsDBNull(4) ? null : reader.GetString(4);
                    distanceYards = reader.IsDBNull(5) ? null : Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture);
                    declaredRunnerCount = reader.IsDBNull(6) ? 0 : Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture);
                }

                currentRows.Add(new ModernRunnerRow
                {
                    HorseId = reader.GetInt32(7),
                    JockeyId = reader.IsDBNull(8) ? null : Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
                    Age = reader.IsDBNull(9) ? null : Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
                    WeightLbs = reader.IsDBNull(10) ? null : Convert.ToInt32(reader.GetValue(10), CultureInfo.InvariantCulture),
                    FinishPos = reader.IsDBNull(11) ? null : Convert.ToInt32(reader.GetValue(11), CultureInfo.InvariantCulture)
                });

                if (processedRaces > 0 && processedRaces % 100000 == 0 && currentRows.Count == 1)
                {
                    log($"[pre1988-ab] modern history progress: {processedRaces:N0} races");
                }
            }

            FlushRace();
            targetRaceCount = targetValidRaces;
            log($"[pre1988-ab] modern history replayed: {processedRaces:N0} races, target examples={examples.Count}");
            return examples;
        }

        private static Pre1988BuildResult BuildPre1988Examples(
            SqlConnection connection,
            IReadOnlyList<string> topCourses,
            Action<string> log)
        {
            var rows = connection.Query<OldRunnerRow>(@"
SELECT rc.CleanRaceId, rc.MeetingDate, rc.MeetingName, rc.RaceTitle, rc.DistanceText,
       rr.CleanRunnerId, rr.HistoricalHorseId, rr.HorseName, rr.JockeyName,
       rr.AgeYears, rr.WeightText, rr.FinishPosition, rr.SequenceNo
FROM dbo.Pre1988CleanRace rc
JOIN dbo.Pre1988CleanRunner rr ON rr.CleanRaceId = rc.CleanRaceId
WHERE rc.MeetingDate IS NOT NULL
ORDER BY rc.MeetingDate, rc.MeetingName, rc.CleanRaceId, rr.SequenceNo;",
                commandTimeout: 120).ToList();

            int identityCount = connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM dbo.Pre1988HistoricalHorse;");
            var states = new Dictionary<long, FormState>();
            var examples = new List<HyperparameterTrainer.RaceExample>();
            int datedRaces = 0;
            int trainingRaces = 0;

            foreach (var group in rows.GroupBy(row => row.CleanRaceId))
            {
                var runners = group.OrderBy(row => row.SequenceNo).ToList();
                if (runners.Count == 0)
                {
                    continue;
                }

                datedRaces++;
                var first = runners[0];
                DateTime raceDate = first.MeetingDate.Date;
                string courseName = first.MeetingName;
                string? raceType = InferOldRaceType(first.RaceTitle);
                string? surface = "Turf";
                int? distanceYards = ParseDistanceYards(first.DistanceText);
                int fieldSize = runners.Count;
                bool hasWinner = runners.Any(runner => runner.FinishPosition == 1);
                bool include = hasWinner && fieldSize >= 2;
                int raceId = -unchecked((int)first.CleanRaceId);

                if (include)
                {
                    var examplesForRace = new List<HyperparameterTrainer.RunnerExample>(runners.Count);
                    foreach (var row in runners)
                    {
                        FormState? horseState = null;
                        if (row.HistoricalHorseId.HasValue)
                        {
                            states.TryGetValue(row.HistoricalHorseId.Value, out horseState);
                        }

                        float[] features = BuildFeatures(
                            raceDate,
                            courseName,
                            raceType,
                            surface,
                            distanceYards,
                            fieldSize,
                            row.AgeYears,
                            ParseWeightLbs(row.WeightText),
                            horseState,
                            jockeyState: null,
                            hasJockeyId: false,
                            topCourses);
                        float label = row.FinishPosition == 1 ? 1f : 0f;
                        examplesForRace.Add(new HyperparameterTrainer.RunnerExample(
                            raceId,
                            features,
                            label,
                            horseId: null,
                            horseName: row.HorseName,
                            startingPriceDecimal: null,
                            finishPosition: row.FinishPosition,
                            fieldSize: fieldSize));
                    }

                    examples.Add(new HyperparameterTrainer.RaceExample(
                        raceId,
                        raceDate,
                        examplesForRace,
                        raceType,
                        surface));
                    trainingRaces++;
                }

                foreach (var row in runners)
                {
                    if (!row.HistoricalHorseId.HasValue)
                    {
                        continue;
                    }

                    UpdateState(states, row.HistoricalHorseId.Value, raceDate, row.FinishPosition, fieldSize);
                }
            }

            log($"[pre1988-ab] pre-1988 replay: dated={datedRaces}, training={trainingRaces}, rows={rows.Count}");
            return new Pre1988BuildResult
            {
                DatedRaces = datedRaces,
                TrainingExamples = examples,
                IdentityCount = identityCount
            };
        }

        private static (Metrics Metrics, double Temperature, List<int> TestRaceIds, List<float> TestLabels, List<float> TestProbabilities, List<HyperparameterTrainer.RunnerExample> TestExamples) TrainAndEvaluate(
            List<HyperparameterTrainer.RaceExample> trainingRaces,
            List<HyperparameterTrainer.RaceExample> devRaces,
            List<HyperparameterTrainer.RaceExample> testRaces,
            int iterations,
            int seed,
            Action<string> log,
            string label)
        {
            var ml = new MLContext(seed);
            int trainRows = trainingRaces.Sum(race => race.Runners.Count);
            log($"[pre1988-ab] {label}: training {trainingRaces.Count:N0} races / {trainRows:N0} rows, {iterations} iterations");
            var model = LightGbmRankingModel.Train(
                ml,
                trainingRaces,
                BaseFeatureCount,
                iterations: iterations,
                leaves: 31,
                learningRate: 0.05,
                minimumRowsPerLeaf: 50);

            var devRaw = LightGbmRankingModel.PredictScores(ml, model, devRaces);
            FlattenRaces(devRaces, out var devRaceIds, out var devLabels, out var devExamples);
            var calibration = LightGbmCalibration.Fit(
                devRaw,
                devRaceIds,
                devLabels,
                devExamples,
                fitMarketWeight: false);
            var devProb = LightGbmCalibration.Apply(devRaw, devRaceIds, devExamples, calibration);
            var devMetrics = RaceMetrics.Compute(devRaceIds, devProb, devLabels);

            var testRaw = LightGbmRankingModel.PredictScores(ml, model, testRaces);
            FlattenRaces(testRaces, out var testRaceIds, out var testLabels, out var testExamples);
            var testProb = LightGbmCalibration.Apply(testRaw, testRaceIds, testExamples, calibration);
            var testMetrics = RaceMetrics.Compute(testRaceIds, testProb, testLabels);

            log(
                $"[pre1988-ab] {label}: dev race LL {devMetrics.RaceLogLoss:F5}, Brier {devMetrics.Brier:F5}, top1 {devMetrics.Top1Accuracy:P2}; " +
                $"test race LL {testMetrics.RaceLogLoss:F5}, Brier {testMetrics.Brier:F5}, top1 {testMetrics.Top1Accuracy:P2}");

            return (new Metrics
            {
                TrainRaces = trainingRaces.Count,
                TrainRows = trainRows,
                DevRunnerLogLoss = devMetrics.RunnerLogLoss,
                DevRaceLogLoss = devMetrics.RaceLogLoss,
                DevBrier = devMetrics.Brier,
                DevTop1Accuracy = devMetrics.Top1Accuracy,
                DevTop3Accuracy = devMetrics.Top3Accuracy,
                TestRunnerLogLoss = testMetrics.RunnerLogLoss,
                TestRaceLogLoss = testMetrics.RaceLogLoss,
                TestBrier = testMetrics.Brier,
                TestTop1Accuracy = testMetrics.Top1Accuracy,
                TestTop3Accuracy = testMetrics.Top3Accuracy
            }, calibration.Temperature, testRaceIds, testLabels, testProb.ToList(), testExamples);
        }

        private static float[] BuildFeatures(
            DateTime raceDate,
            string? courseName,
            string? raceType,
            string? surface,
            int? distanceYards,
            int fieldSize,
            int? age,
            int? weightLbs,
            FormState? horseState,
            FormState? jockeyState,
            bool hasJockeyId,
            IReadOnlyList<string> topCourses)
        {
            var features = new float[BaseFeatureCount];
            int i = 0;
            features[i++] = age ?? 0;
            features[i++] = age.HasValue ? 0f : 1f;
            features[i++] = weightLbs ?? 0;
            features[i++] = weightLbs.HasValue ? 0f : 1f;
            features[i++] = fieldSize;

            string typeKey = (raceType ?? string.Empty).ToLowerInvariant();
            features[i++] = typeKey.Contains("hurdle") ? 1f : 0f;
            features[i++] = typeKey.Contains("chase") || typeKey.Contains("steeple") ? 1f : 0f;
            features[i++] = typeKey.Length == 0 || typeKey.Contains("flat") ? 1f : 0f;
            features[i++] = typeKey.Length > 0 && !typeKey.Contains("hurdle") && !typeKey.Contains("chase") &&
                            !typeKey.Contains("steeple") && !typeKey.Contains("flat") ? 1f : 0f;

            string surfaceKey = (surface ?? string.Empty).ToLowerInvariant();
            features[i++] = surfaceKey.Contains("turf") || surfaceKey.Length == 0 ? 1f : 0f;
            features[i++] = surfaceKey.Contains("all") ? 1f : 0f;
            features[i++] = surfaceKey.Length == 0 ? 1f : 0f;

            features[i++] = distanceYards ?? 0;
            features[i++] = distanceYards.HasValue ? 0f : 1f;

            for (int c = 0; c < TopCourseCount; c++)
            {
                bool match = c < topCourses.Count && !string.IsNullOrWhiteSpace(courseName) &&
                             string.Equals(courseName.Trim(), topCourses[c], StringComparison.OrdinalIgnoreCase);
                features[i++] = match ? 1f : 0f;
            }

            if (horseState is not null)
            {
                features[i++] = 1f;
                features[i++] = Math.Min(100f, horseState.Starts);
                features[i++] = MathF.Log(1f + horseState.Starts);
                features[i++] = Math.Min(50f, horseState.Wins);
                features[i++] = (horseState.Wins + 0.5f) / (horseState.Starts + 2f);
                features[i++] = (horseState.Places + 0.5f) / (horseState.Starts + 2f);
                features[i++] = horseState.FinishCount > 0
                    ? (float)(horseState.FinishRatioSum / horseState.FinishCount)
                    : 0f;
                features[i++] = horseState.LastFinishRatio ?? 0f;
                features[i++] = horseState.LastFinishRatio.HasValue ? 0f : 1f;
                if (horseState.LastRunDate.HasValue)
                {
                    double days = Math.Max(0, (raceDate - horseState.LastRunDate.Value).TotalDays);
                    features[i++] = MathF.Log(1f + (float)Math.Min(days, 3650));
                    features[i++] = 0f;
                }
                else
                {
                    features[i++] = 0f;
                    features[i++] = 1f;
                }

                if (horseState.LastWinDate.HasValue)
                {
                    double days = Math.Max(0, (raceDate - horseState.LastWinDate.Value).TotalDays);
                    features[i++] = MathF.Log(1f + (float)Math.Min(days, 3650));
                    features[i++] = 0f;
                }
                else
                {
                    features[i++] = 0f;
                    features[i++] = 1f;
                }
            }
            else
            {
                i += 13;
            }

            if (jockeyState is not null)
            {
                features[i++] = 1f;
                features[i++] = MathF.Log(1f + jockeyState.Starts);
                features[i++] = (jockeyState.Wins + 0.5f) / (jockeyState.Starts + 2f);
                features[i++] = (jockeyState.Places + 0.5f) / (jockeyState.Starts + 2f);
                features[i++] = 0f;
            }
            else
            {
                features[i++] = 0f;
                features[i++] = 0f;
                features[i++] = 0f;
                features[i++] = 0f;
                features[i++] = hasJockeyId ? 0f : 1f;
            }

            return features;
        }

        private static void UpdateState(
            Dictionary<int, FormState> states,
            int key,
            DateTime raceDate,
            int? finishPos,
            int fieldSize)
        {
            if (!states.TryGetValue(key, out var state))
            {
                state = new FormState();
                states[key] = state;
            }

            ApplyRun(state, raceDate, finishPos, fieldSize);
        }

        private static void UpdateState(
            Dictionary<long, FormState> states,
            long key,
            DateTime raceDate,
            int? finishPos,
            int fieldSize)
        {
            if (!states.TryGetValue(key, out var state))
            {
                state = new FormState();
                states[key] = state;
            }

            ApplyRun(state, raceDate, finishPos, fieldSize);
        }

        private static void ApplyRun(FormState state, DateTime raceDate, int? finishPos, int fieldSize)
        {
            state.Starts++;
            state.LastRunDate = raceDate;
            if (finishPos.HasValue && finishPos.Value > 0)
            {
                int pos = finishPos.Value;
                if (pos == 1)
                {
                    state.Wins++;
                    state.LastWinDate = raceDate;
                }

                if (pos <= 3)
                {
                    state.Places++;
                }

                float ratio = fieldSize > 1 ? Math.Min(1f, (float)pos / fieldSize) : 0.5f;
                state.FinishRatioSum += ratio;
                state.FinishCount++;
                state.LastFinishRatio = ratio;
            }
        }

        private static string? InferOldRaceType(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            if (title.Contains("Hurdle", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Hnrdle", StringComparison.OrdinalIgnoreCase))
            {
                return "Hurdle";
            }

            if (title.Contains("Steeple", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Chase", StringComparison.OrdinalIgnoreCase) ||
                title.Contains("Chose", StringComparison.OrdinalIgnoreCase))
            {
                return "Chase";
            }

            return "Flat";
        }

        private static int? ParseWeightLbs(string? weightText)
        {
            if (string.IsNullOrWhiteSpace(weightText))
            {
                return null;
            }

            var match = Regex.Match(weightText, @"(\d{1,2})\s*st(?:\s*(\d{1,2})\s*lb)?", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                return null;
            }

            int stone = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int pounds = match.Groups[2].Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
            int lbs = stone * 14 + pounds;
            return lbs is >= 70 and <= 260 ? lbs : null;
        }

        private static int? ParseDistanceYards(string? distanceText)
        {
            if (string.IsNullOrWhiteSpace(distanceText))
            {
                return null;
            }

            string text = distanceText.ToLowerInvariant();
            int total = 0;
            bool found = false;
            var mileMatch = Regex.Match(text, @"(\d+)\s*m(?:iles?)?\b");
            if (mileMatch.Success)
            {
                total += int.Parse(mileMatch.Groups[1].Value, CultureInfo.InvariantCulture) * 1760;
                found = true;
            }
            else if (text.Contains("one mile") || text.Contains("a mile"))
            {
                total += 1760;
                found = true;
            }
            else if (text.Contains("two miles"))
            {
                total += 3520;
                found = true;
            }

            var furlongMatch = Regex.Match(text, @"(\d+)\s*f(?:ur(?:longs?)?)?\b");
            if (furlongMatch.Success)
            {
                total += int.Parse(furlongMatch.Groups[1].Value, CultureInfo.InvariantCulture) * 220;
                found = true;
            }

            return found && total is >= 440 and <= 10000 ? total : null;
        }

        private static void FlattenRaces(
            IReadOnlyList<HyperparameterTrainer.RaceExample> races,
            out List<int> raceIds,
            out List<float> labels,
            out List<HyperparameterTrainer.RunnerExample> examples)
        {
            raceIds = new List<int>();
            labels = new List<float>();
            examples = new List<HyperparameterTrainer.RunnerExample>();
            foreach (var race in races)
            {
                foreach (var runner in race.Runners)
                {
                    raceIds.Add(race.RaceId);
                    labels.Add(runner.Label);
                    examples.Add(runner);
                }
            }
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
            var deltas = new double[common.Count];
            for (int i = 0; i < deltas.Length; i++)
            {
                int sampled = common[random.Next(common.Count)];
                deltas[i] = treatment[sampled] - baseline[sampled];
            }

            // Bootstrap the mean delta directly to get a distribution-free CI.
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
            return (se, bootstrapMeans[(int)(bootstrapMeans.Length * 0.025)],
                bootstrapMeans[(int)(bootstrapMeans.Length * 0.975)]);
        }

        private sealed class FormState
        {
            public int Starts { get; set; }
            public int Wins { get; set; }
            public int Places { get; set; }
            public double FinishRatioSum { get; set; }
            public int FinishCount { get; set; }
            public float? LastFinishRatio { get; set; }
            public DateTime? LastRunDate { get; set; }
            public DateTime? LastWinDate { get; set; }
        }

        private sealed class ModernRunnerRow
        {
            public int HorseId { get; set; }
            public int? JockeyId { get; set; }
            public int? Age { get; set; }
            public int? WeightLbs { get; set; }
            public int? FinishPos { get; set; }
        }

        private sealed class OldRunnerRow
        {
            public long CleanRaceId { get; set; }
            public DateTime MeetingDate { get; set; }
            public string MeetingName { get; set; } = string.Empty;
            public string? RaceTitle { get; set; }
            public string? DistanceText { get; set; }
            public long CleanRunnerId { get; set; }
            public long? HistoricalHorseId { get; set; }
            public string HorseName { get; set; } = string.Empty;
            public string? JockeyName { get; set; }
            public int? AgeYears { get; set; }
            public string? WeightText { get; set; }
            public int? FinishPosition { get; set; }
            public int SequenceNo { get; set; }
        }

        private sealed class Pre1988BuildResult
        {
            public int DatedRaces { get; set; }
            public int IdentityCount { get; set; }
            public List<HyperparameterTrainer.RaceExample> TrainingExamples { get; set; } = new();
        }
    }
}
