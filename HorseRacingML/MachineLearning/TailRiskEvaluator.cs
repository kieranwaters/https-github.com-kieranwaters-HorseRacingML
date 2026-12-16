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
    /// Dev-fitted tail-risk treatments for a saved race-softmax artifact.
    ///
    /// The evaluator compares:
    ///   * the unmodified model,
    ///   * global residual temperature scaling,
    ///   * a market-relative residual cap (model may not disagree with the
    ///     no-vig market by more than a factor c),
    ///   * a tighter cap and optional residual shrink for low-information
    ///     runners (few career starts / no history).
    ///
    /// The fit uses dev only. The top dev candidates are frozen and reported
    /// once on test. No artifact is modified.
    /// </summary>
    public static class TailRiskEvaluator
    {
        private const double MinimumProbability = 1e-12;

        public sealed class RaceObservation
        {
            public int RaceId { get; init; }
            public DateTime RaceDate { get; init; }
            public string Course { get; init; } = string.Empty;
            public string RaceType { get; init; } = string.Empty;
            public string Going { get; init; } = string.Empty;
            public string Surface { get; init; } = string.Empty;
            public int? Class { get; init; }
            public int FieldSize { get; init; }
            public string[] HorseNames { get; init; } = Array.Empty<string>();
            public double[] Model { get; init; } = Array.Empty<double>();
            public double[] Market { get; init; } = Array.Empty<double>();
            public double[] Labels { get; init; } = Array.Empty<double>();
            public double[] Starts { get; init; } = Array.Empty<double>();
            public bool[] HasHistory { get; init; } = Array.Empty<bool>();
            public double[] StartingPrice { get; init; } = Array.Empty<double>();
        }

        public sealed class Treatment
        {
            public string Name { get; init; } = string.Empty;
            public double CapHigh { get; init; } = double.PositiveInfinity;
            public double CapLow { get; init; } = double.PositiveInfinity;
            public int LowStartThreshold { get; init; } = -1;
            public double LowShrink { get; init; } = 1d;
            public double Temperature { get; init; } = 1d;
        }

        public sealed class Metrics
        {
            public double RaceLogLoss { get; init; }
            public double Top1Accuracy { get; init; }
            public double Top3Accuracy { get; init; }
            public double RunnerLogLoss { get; init; }
            public double Brier { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
            public double MedianRaceLogLoss { get; init; }
            public double P90RaceLogLoss { get; init; }
            public double P99RaceLogLoss { get; init; }
            public double MaxRaceLogLoss { get; init; }
            public int RacesOver5 { get; init; }
            public int RacesOver7 { get; init; }
            public int RacesOver9 { get; init; }
        }

        public sealed class Candidate
        {
            public string Name { get; init; } = string.Empty;
            public double CapHigh { get; init; }
            public double CapLow { get; init; }
            public int LowStartThreshold { get; init; }
            public double LowShrink { get; init; }
            public double Temperature { get; init; }
            public Metrics Dev { get; init; } = new();
            public Metrics Test { get; init; } = new();
            public double TestRaceLogLossDeltaVsBaseline { get; init; }
        }

        public sealed class WorstRace
        {
            public int RaceId { get; init; }
            public DateTime RaceDate { get; init; }
            public string Course { get; init; } = string.Empty;
            public string RaceType { get; init; } = string.Empty;
            public string Going { get; init; } = string.Empty;
            public string Surface { get; init; } = string.Empty;
            public int? Class { get; init; }
            public int FieldSize { get; init; }
            public string Winner { get; init; } = string.Empty;
            public double WinnerModelProbability { get; init; }
            public double WinnerMarketProbability { get; init; }
            public double WinnerStartingPrice { get; init; }
            public double WinnerCareerStarts { get; init; }
            public double RaceLogLoss { get; init; }
        }

        public sealed class Report
        {
            public string ModelFile { get; init; } = string.Empty;
            public DateTime DevStart { get; init; }
            public DateTime DevEnd { get; init; }
            public DateTime TestStart { get; init; }
            public DateTime TestEnd { get; init; }
            public int DevRaces { get; init; }
            public int TestRaces { get; init; }
            public Metrics BaselineDev { get; init; } = new();
            public Metrics BaselineTest { get; init; } = new();
            public Candidate? Selected { get; init; }
            public List<Candidate> TopCandidates { get; init; } = new();
            public List<WorstRace> BaselineWorstTest { get; init; } = new();
            public List<WorstRace> SelectedWorstTest { get; init; } = new();
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            MLParameter parameter,
            string modelPath,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            if (parameter is null) throw new ArgumentNullException(nameof(parameter));
            log ??= Console.WriteLine;

            var runtime = TrainedModelRuntime.TryLoad(modelPath, out var status)
                ?? throw new InvalidOperationException($"Could not load model: {status}");
            log($"[tail] model: {Path.GetFileName(modelPath)} ({status})");

            var devStart = parameter.DevStartDate ?? new DateTime(2024, 12, 13);
            var devEnd = parameter.DevEndDate ?? new DateTime(2025, 11, 29);
            var testStart = parameter.TestStartDate ?? new DateTime(2025, 11, 30);
            var testEnd = parameter.TestEndDate ?? new DateTime(2026, 11, 21);

            var devIds = new HashSet<int>(repository.GetRaceIdsBetweenDates(devStart, devEnd));
            var testIds = new HashSet<int>(repository.GetRaceIdsBetweenDates(testStart, testEnd));
            var included = new HashSet<int>(devIds);
            included.UnionWith(testIds);
            log($"[tail] preparing {devIds.Count} dev and {testIds.Count} test races; full history replay");

            var prepared = trainer.PrepareDataset(
                includeRaceIds: included,
                stateRaceWhitelist: null,
                includeIdentifiers: true,
                minimumRaceDate: null);

            var dev = new List<RaceObservation>();
            var test = new List<RaceObservation>();
            int skipped = 0;
            foreach (var race in prepared.Races)
            {
                var observation = BuildObservation(race, runtime);
                if (observation is null)
                {
                    skipped++;
                    continue;
                }

                if (devIds.Contains(observation.RaceId))
                {
                    dev.Add(observation);
                }
                else if (testIds.Contains(observation.RaceId))
                {
                    test.Add(observation);
                }
            }

            log($"[tail] observations: dev {dev.Count}, test {test.Count}, skipped {skipped}");
            if (dev.Count == 0 || test.Count == 0)
            {
                throw new InvalidOperationException("Tail-risk evaluation produced an empty dev or test set.");
            }

            var baseline = new Treatment { Name = "baseline" };
            var baselineDev = Evaluate(dev, baseline);
            var baselineTest = Evaluate(test, baseline);
            log($"[tail] baseline dev race LL {baselineDev.RaceLogLoss:F5}, test race LL {baselineTest.RaceLogLoss:F5}");

            var candidates = BuildCandidates()
                .Select(treatment => new Candidate
                {
                    Name = treatment.Name,
                    CapHigh = treatment.CapHigh,
                    CapLow = treatment.CapLow,
                    LowStartThreshold = treatment.LowStartThreshold,
                    LowShrink = treatment.LowShrink,
                    Temperature = treatment.Temperature,
                    Dev = Evaluate(dev, treatment)
                })
                .OrderBy(candidate => candidate.Dev.RaceLogLoss)
                .ThenBy(candidate => candidate.Dev.RunnerLogLoss)
                .Take(25)
                .ToList();

            var selected = candidates.FirstOrDefault();
            var selectedTreatment = selected is null
                ? baseline
                : new Treatment
                {
                    Name = selected.Name,
                    CapHigh = selected.CapHigh,
                    CapLow = selected.CapLow,
                    LowStartThreshold = selected.LowStartThreshold,
                    LowShrink = selected.LowShrink,
                    Temperature = selected.Temperature
                };

            var top = new List<Candidate>();
            foreach (var candidate in candidates)
            {
                var treatment = new Treatment
                {
                    Name = candidate.Name,
                    CapHigh = candidate.CapHigh,
                    CapLow = candidate.CapLow,
                    LowStartThreshold = candidate.LowStartThreshold,
                    LowShrink = candidate.LowShrink,
                    Temperature = candidate.Temperature
                };
                var testMetrics = Evaluate(test, treatment);
                top.Add(new Candidate
                {
                    Name = candidate.Name,
                    CapHigh = candidate.CapHigh,
                    CapLow = candidate.CapLow,
                    LowStartThreshold = candidate.LowStartThreshold,
                    LowShrink = candidate.LowShrink,
                    Temperature = candidate.Temperature,
                    Dev = candidate.Dev,
                    Test = testMetrics,
                    TestRaceLogLossDeltaVsBaseline = testMetrics.RaceLogLoss - baselineTest.RaceLogLoss
                });
            }

            var selectedReport = top.FirstOrDefault();
            var selectedTest = selectedReport?.Test ?? baselineTest;
            var baselineWorst = new List<WorstRace>();
            var selectedWorst = new List<WorstRace>();
            EvaluateWorst(test, baseline, baselineWorst);
            EvaluateWorst(test, selectedTreatment, selectedWorst);

            log($"[tail] best dev candidate: {selectedTreatment.Name}");
            log($"[tail] selected dev race LL {selectedReport?.Dev.RaceLogLoss:F5}, test race LL {selectedTest.RaceLogLoss:F5}, delta vs baseline {selectedTest.RaceLogLoss - baselineTest.RaceLogLoss:+0.00000;-0.00000;0.00000}");
            log($"[tail] baseline test tail: median {baselineTest.MedianRaceLogLoss:F4}, p99 {baselineTest.P99RaceLogLoss:F4}, max {baselineTest.MaxRaceLogLoss:F4}; selected test tail: median {selectedTest.MedianRaceLogLoss:F4}, p99 {selectedTest.P99RaceLogLoss:F4}, max {selectedTest.MaxRaceLogLoss:F4}");

            return new Report
            {
                ModelFile = Path.GetFileName(modelPath),
                DevStart = devStart,
                DevEnd = devEnd,
                TestStart = testStart,
                TestEnd = testEnd,
                DevRaces = dev.Count,
                TestRaces = test.Count,
                BaselineDev = baselineDev,
                BaselineTest = baselineTest,
                Selected = selectedReport,
                TopCandidates = top,
                BaselineWorstTest = baselineWorst,
                SelectedWorstTest = selectedWorst
            };
        }

        private static IEnumerable<Treatment> BuildCandidates()
        {
            yield return new Treatment { Name = "baseline" };

            foreach (double temperature in new[] { 0.90, 0.95, 1.05, 1.10, 1.15, 1.20 })
            {
                yield return new Treatment
                {
                    Name = $"temp {temperature:0.00}",
                    Temperature = temperature
                };
            }

            foreach (double cap in new[] { 1.25, 1.50, 2.0, 2.5, 3.0, 4.0, 5.0, 10.0 })
            {
                yield return new Treatment
                {
                    Name = $"cap all {cap:0.00}",
                    CapHigh = cap,
                    CapLow = cap
                };
            }

            var highCaps = new[] { 1.50, 2.0, 2.5, 3.0, 4.0, 5.0, 10.0, double.PositiveInfinity };
            var lowCaps = new[] { 1.0, 1.25, 1.50, 2.0, 3.0 };
            var thresholds = new[] { 0, 1, 2 };
            var lowShrinks = new[] { 1.0, 0.75, 0.50, 0.25 };

            foreach (double high in highCaps)
            {
                foreach (double low in lowCaps)
                {
                    foreach (int threshold in thresholds)
                    {
                        foreach (double shrink in lowShrinks)
                        {
                            yield return new Treatment
                            {
                                Name = $"cap high {FormatCap(high)}, low {low:0.00}, starts<={threshold}, shrink {shrink:0.00}",
                                CapHigh = high,
                                CapLow = low,
                                LowStartThreshold = threshold,
                                LowShrink = shrink
                            };
                        }
                    }
                }
            }
        }

        private static string FormatCap(double value) =>
            double.IsPositiveInfinity(value) ? "inf" : value.ToString("0.00", CultureInfo.InvariantCulture);

        private static RaceObservation? BuildObservation(
            HyperparameterTrainer.TrainingDataset.PreparedDataset.PreparedRace race,
            TrainedModelRuntime runtime)
        {
            var rows = race.Rows;
            if (rows.Count < 2)
            {
                return null;
            }

            var rowDicts = rows
                .Select(row => (IDictionary<string, object?>)row)
                .ToList();
            if (!runtime.TryPredictRace(rowDicts, out var modelProbabilities) ||
                modelProbabilities.Length != rows.Count)
            {
                return null;
            }

            var indices = new List<int>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].TryGetValue("MarketProbMissing", out var missing) &&
                    missing is bool isMissing && isMissing)
                {
                    continue;
                }

                if (!TryGetDouble(rows[i], "MarketImpliedProb", out var marketProbability) ||
                    marketProbability <= 1e-6)
                {
                    continue;
                }

                indices.Add(i);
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

            double modelSum = indices.Sum(index => Math.Max(0, modelProbabilities[index]));
            double marketSum = indices.Sum(index =>
                TryGetDouble(rows[index], "MarketImpliedProb", out var value)
                    ? Math.Max(0, value)
                    : 0);
            if (modelSum <= 0 || marketSum <= 0)
            {
                return null;
            }

            var model = new double[indices.Count];
            var market = new double[indices.Count];
            var labels = new double[indices.Count];
            var starts = new double[indices.Count];
            var hasHistory = new bool[indices.Count];
            var names = new string[indices.Count];
            var sp = new double[indices.Count];

            for (int k = 0; k < indices.Count; k++)
            {
                int index = indices[k];
                TryGetDouble(rows[index], "MarketImpliedProb", out var marketProbability);
                model[k] = Math.Max(0, modelProbabilities[index]) / modelSum;
                market[k] = Math.Max(0, marketProbability) / marketSum;
                labels[k] = rows[index].TryGetValue("FinishPos", out var finish) &&
                            finish is not null &&
                            HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(
                                finish,
                                out var position) &&
                            position == 1
                    ? 1d
                    : 0d;
                starts[k] = TryGetDouble(rows[index], "CareerStarts", out var careerStarts)
                    ? Math.Max(0, careerStarts)
                    : 0d;
                hasHistory[k] = rows[index].TryGetValue("HasHistory", out var history) &&
                                history is bool historyFlag
                    ? historyFlag
                    : starts[k] > 0;
                names[k] = rows[index].TryGetValue("HorseName", out var name) && name is not null
                    ? name.ToString() ?? string.Empty
                    : string.Empty;
                sp[k] = TryGetDouble(rows[index], "SP_Decimal", out var startingPrice)
                    ? startingPrice
                    : 0d;
            }

            DateTime raceDate = DateTime.MinValue;
            string course = string.Empty;
            string raceType = string.Empty;
            string going = string.Empty;
            string surface = string.Empty;
            int? classValue = null;
            int fieldSize = indices.Count;
            if (rows[0].TryGetValue("RaceDate", out var dateValue) && dateValue is DateTime parsedDate)
            {
                raceDate = parsedDate;
            }

            if (rows[0].TryGetValue("CourseName", out var courseValue) && courseValue is not null)
            {
                course = courseValue.ToString() ?? string.Empty;
            }

            if (rows[0].TryGetValue("RaceType", out var raceTypeValue) && raceTypeValue is not null)
            {
                raceType = raceTypeValue.ToString() ?? string.Empty;
            }

            if (rows[0].TryGetValue("Going", out var goingValue) && goingValue is not null)
            {
                going = goingValue.ToString() ?? string.Empty;
            }

            if (rows[0].TryGetValue("Surface", out var surfaceValue) && surfaceValue is not null)
            {
                surface = surfaceValue.ToString() ?? string.Empty;
            }

            if (rows[0].TryGetValue("Class", out var classObject) &&
                classObject is not null &&
                HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(classObject, out var parsedClass))
            {
                classValue = parsedClass;
            }

            if (rows[0].TryGetValue("RunnerCount", out var runnerCount) &&
                runnerCount is not null &&
                HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(runnerCount, out var declaredRunners) &&
                declaredRunners > 0)
            {
                fieldSize = declaredRunners;
            }

            return new RaceObservation
            {
                RaceId = race.RaceId,
                RaceDate = raceDate,
                Course = course,
                RaceType = raceType,
                Going = going,
                Surface = surface,
                Class = classValue,
                FieldSize = fieldSize,
                HorseNames = names,
                Model = model,
                Market = market,
                Labels = labels,
                Starts = starts,
                HasHistory = hasHistory,
                StartingPrice = sp
            };
        }

        private static Metrics Evaluate(IReadOnlyList<RaceObservation> races, Treatment treatment)
        {
            var raceLosses = new List<double>(races.Count);
            double runnerLogLoss = 0;
            double brier = 0;
            int runnerCount = 0;
            int top1 = 0;
            int top3 = 0;

            foreach (var race in races)
            {
                int length = race.Model.Length;
                var probabilities = new double[length];
                double max = double.NegativeInfinity;
                var logits = new double[length];
                for (int i = 0; i < length; i++)
                {
                    double modelLog = Math.Log(Math.Max(race.Model[i], MinimumProbability));
                    double marketLog = Math.Log(Math.Max(race.Market[i], MinimumProbability));
                    double residual = modelLog - marketLog;
                    bool lowInformation = race.Starts[i] <= treatment.LowStartThreshold ||
                                          !race.HasHistory[i];
                    if (lowInformation)
                    {
                        residual *= treatment.LowShrink;
                    }

                    if (Math.Abs(treatment.Temperature - 1d) > 1e-12)
                    {
                        residual /= treatment.Temperature;
                    }

                    double cap = lowInformation ? treatment.CapLow : treatment.CapHigh;
                    if (double.IsFinite(cap) && cap >= 1d)
                    {
                        double limit = Math.Log(cap);
                        residual = Math.Clamp(residual, -limit, limit);
                    }

                    double logit = marketLog + residual;
                    logits[i] = logit;
                    if (logit > max)
                    {
                        max = logit;
                    }
                }

                double sum = 0;
                for (int i = 0; i < length; i++)
                {
                    probabilities[i] = Math.Exp(logits[i] - max);
                    sum += probabilities[i];
                }

                if (sum <= 0 || !double.IsFinite(sum))
                {
                    continue;
                }

                double winnerMass = 0;
                bool hasWinner = false;
                for (int i = 0; i < length; i++)
                {
                    probabilities[i] /= sum;
                    if (race.Labels[i] >= 0.5d)
                    {
                        hasWinner = true;
                        winnerMass += probabilities[i];
                    }
                }

                if (!hasWinner || winnerMass <= 0)
                {
                    continue;
                }

                double raceLoss = -Math.Log(Math.Clamp(winnerMass, MinimumProbability, 1d));
                raceLosses.Add(raceLoss);

                for (int i = 0; i < length; i++)
                {
                    double probability = Math.Clamp(probabilities[i], 1e-7, 1d - 1e-7);
                    double label = race.Labels[i] >= 0.5d ? 1d : 0d;
                    runnerLogLoss -= label > 0
                        ? Math.Log(probability)
                        : Math.Log(1d - probability);
                    brier += (probability - label) * (probability - label);
                    runnerCount++;
                }

                var ranked = Enumerable.Range(0, length)
                    .OrderByDescending(i => probabilities[i])
                    .ToList();
                if (ranked.Count > 0 && race.Labels[ranked[0]] >= 0.5d)
                {
                    top1++;
                }

                int topK = Math.Min(3, ranked.Count);
                for (int k = 0; k < topK; k++)
                {
                    if (race.Labels[ranked[k]] >= 0.5d)
                    {
                        top3++;
                        break;
                    }
                }
            }

            if (raceLosses.Count == 0 || runnerCount == 0)
            {
                return new Metrics();
            }

            var sorted = raceLosses.OrderBy(value => value).ToList();
            int raceCount = sorted.Count;
            return new Metrics
            {
                RaceLogLoss = sorted.Average(),
                Top1Accuracy = (double)top1 / raceCount,
                Top3Accuracy = (double)top3 / raceCount,
                RunnerLogLoss = runnerLogLoss / runnerCount,
                Brier = brier / runnerCount,
                RaceCount = raceCount,
                RunnerCount = runnerCount,
                MedianRaceLogLoss = Quantile(sorted, 0.50),
                P90RaceLogLoss = Quantile(sorted, 0.90),
                P99RaceLogLoss = Quantile(sorted, 0.99),
                MaxRaceLogLoss = sorted[^1],
                RacesOver5 = sorted.Count(value => value > 5d),
                RacesOver7 = sorted.Count(value => value > 7d),
                RacesOver9 = sorted.Count(value => value > 9d)
            };
        }

        private static void EvaluateWorst(
            IReadOnlyList<RaceObservation> races,
            Treatment treatment,
            List<WorstRace> destination)
        {
            foreach (var race in races)
            {
                int length = race.Model.Length;
                var logits = new double[length];
                double max = double.NegativeInfinity;
                for (int i = 0; i < length; i++)
                {
                    double modelLog = Math.Log(Math.Max(race.Model[i], MinimumProbability));
                    double marketLog = Math.Log(Math.Max(race.Market[i], MinimumProbability));
                    double residual = modelLog - marketLog;
                    bool lowInformation = race.Starts[i] <= treatment.LowStartThreshold ||
                                          !race.HasHistory[i];
                    if (lowInformation)
                    {
                        residual *= treatment.LowShrink;
                    }

                    if (Math.Abs(treatment.Temperature - 1d) > 1e-12)
                    {
                        residual /= treatment.Temperature;
                    }

                    double cap = lowInformation ? treatment.CapLow : treatment.CapHigh;
                    if (double.IsFinite(cap) && cap >= 1d)
                    {
                        double limit = Math.Log(cap);
                        residual = Math.Clamp(residual, -limit, limit);
                    }

                    logits[i] = marketLog + residual;
                    if (logits[i] > max)
                    {
                        max = logits[i];
                    }
                }

                double sum = 0;
                for (int i = 0; i < length; i++)
                {
                    logits[i] = Math.Exp(logits[i] - max);
                    sum += logits[i];
                }

                if (sum <= 0)
                {
                    continue;
                }

                double winnerMass = 0;
                int winnerIndex = -1;
                for (int i = 0; i < length; i++)
                {
                    logits[i] /= sum;
                    if (race.Labels[i] >= 0.5d)
                    {
                        winnerMass += logits[i];
                        winnerIndex = i;
                    }
                }

                if (winnerIndex < 0 || winnerMass <= 0)
                {
                    continue;
                }

                destination.Add(new WorstRace
                {
                    RaceId = race.RaceId,
                    RaceDate = race.RaceDate,
                    Course = race.Course,
                    RaceType = race.RaceType,
                    Going = race.Going,
                    Surface = race.Surface,
                    Class = race.Class,
                    FieldSize = race.FieldSize,
                    Winner = winnerIndex < race.HorseNames.Length ? race.HorseNames[winnerIndex] : string.Empty,
                    WinnerModelProbability = race.Model[winnerIndex],
                    WinnerMarketProbability = race.Market[winnerIndex],
                    WinnerStartingPrice = winnerIndex < race.StartingPrice.Length ? race.StartingPrice[winnerIndex] : 0d,
                    WinnerCareerStarts = winnerIndex < race.Starts.Length ? race.Starts[winnerIndex] : 0d,
                    RaceLogLoss = -Math.Log(Math.Clamp(winnerMass, MinimumProbability, 1d))
                });
            }

            destination.Sort((left, right) => right.RaceLogLoss.CompareTo(left.RaceLogLoss));
            if (destination.Count > 25)
            {
                destination.RemoveRange(25, destination.Count - 25);
            }
        }

        private static double Quantile(IReadOnlyList<double> sorted, double quantile)
        {
            if (sorted.Count == 0)
            {
                return 0;
            }

            int index = (int)Math.Floor((sorted.Count - 1) * quantile);
            return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
        }

        private static bool TryGetDouble(Dictionary<string, object?> row, string key, out double value)
        {
            value = 0;
            if (!row.TryGetValue(key, out var raw) || raw is null)
            {
                return false;
            }

            try
            {
                value = raw switch
                {
                    double d when double.IsFinite(d) => d,
                    float f when float.IsFinite(f) => f,
                    decimal m => (double)m,
                    int i => i,
                    long l => l,
                    short s => s,
                    byte b => b,
                    string text when double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) => parsed,
                    _ => Convert.ToDouble(raw, CultureInfo.InvariantCulture)
                };
                return double.IsFinite(value);
            }
            catch
            {
                return false;
            }
        }
    }
}
