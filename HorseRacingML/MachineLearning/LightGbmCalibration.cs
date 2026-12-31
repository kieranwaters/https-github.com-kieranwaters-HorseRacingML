using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.ML;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Fits the two-parameter LightGBM output calibration on held-out races:
    /// logits = rawScore / Temperature + MarketWeight * centredLogMarketProb.
    /// LambdaRank scores are only defined up to a monotone transform and a
    /// scale, so scoring raw scores directly with a softmax produces
    /// near-uniform probabilities even when the ranking accuracy is good.
    /// </summary>
    public static class LightGbmCalibration
    {
        public sealed class Parameters
        {
            public double InvTemperature { get; init; } = 1d;
            public double MarketWeight { get; init; }
            public double Temperature => InvTemperature > 1e-12d ? 1d / InvTemperature : 1d;
            public double RaceLogLoss { get; init; }
        }

        /// <summary>
        /// Trains a LightGBM LambdaRank member on the first 90% of the supplied
        /// chronological races and fits its temperature and market offset on the
        /// remaining 10%. The held-out calibration slice is disjoint from the
        /// trees' training rows and from any later validation/test races.
        /// </summary>
        public static (ITransformer Model, Parameters Calibration) TrainRanker(
            MLContext ml,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races,
            int featureCount,
            int iterations,
            int? calibrationRaceCount = null)
        {
            if (ml is null) throw new ArgumentNullException(nameof(ml));
            if (races is null) throw new ArgumentNullException(nameof(races));
            if (races.Count == 0)
            {
                throw new InvalidOperationException("No races were supplied for LightGBM training.");
            }

            int calibrationCount = calibrationRaceCount ??
                (races.Count >= 50 ? Math.Max(1, races.Count / 10) : 0);
            calibrationCount = Math.Clamp(calibrationCount, 0, Math.Max(0, races.Count - 1));
            var trainRaces = calibrationCount > 0
                ? races.Take(races.Count - calibrationCount).ToList()
                : races.ToList();
            var calibrationRaces = calibrationCount > 0
                ? races.Skip(races.Count - calibrationCount).ToList()
                : races.ToList();
            var model = LightGbmRankingModel.Train(
                ml,
                trainRaces,
                featureCount,
                iterations: iterations);
            var rawScores = LightGbmRankingModel.PredictScores(ml, model, calibrationRaces);
            Flatten(
                calibrationRaces,
                out var raceIds,
                out var labels,
                out var examples);
            var calibration = Fit(
                rawScores,
                raceIds,
                labels,
                examples,
                fitMarketWeight: true);
            return (model, calibration);
        }

        public static float[] PredictCalibrated(
            MLContext ml,
            ITransformer model,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races,
            Parameters calibration)
        {
            if (ml is null) throw new ArgumentNullException(nameof(ml));
            if (model is null) throw new ArgumentNullException(nameof(model));
            if (races is null) throw new ArgumentNullException(nameof(races));
            if (races.Count == 0)
            {
                return Array.Empty<float>();
            }

            var rawScores = LightGbmRankingModel.PredictScores(ml, model, races);
            Flatten(races, out var raceIds, out _, out var examples);
            return Apply(rawScores, raceIds, examples, calibration);
        }

        private static void Flatten(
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

        public static Parameters Fit(
            IReadOnlyList<float> rawScores,
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> labels,
            IReadOnlyList<HyperparameterTrainer.RunnerExample> examples,
            bool fitMarketWeight = true,
            int iterations = 700)
        {
            if (rawScores is null || raceIds is null || labels is null || examples is null)
            {
                throw new ArgumentNullException("calibration inputs");
            }

            int count = Math.Min(
                rawScores.Count,
                Math.Min(raceIds.Count, Math.Min(labels.Count, examples.Count)));
            if (count == 0)
            {
                return new Parameters();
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

            if (starts.Count == 0)
            {
                return new Parameters();
            }

            double rawSum = 0d;
            double rawSquareSum = 0d;
            double marketSum = 0d;
            double marketSquareSum = 0d;
            int rowsWithMarket = 0;
            for (int i = 0; i < count; i++)
            {
                double score = rawScores[i];
                if (!double.IsFinite(score))
                {
                    score = 0d;
                }

                rawSum += score;
                rawSquareSum += score * score;
                double market = examples[i].MarketLogProbability;
                if (double.IsFinite(market) && examples[i].HasMarketPrice)
                {
                    marketSum += market;
                    marketSquareSum += market * market;
                    rowsWithMarket++;
                }
            }

            double rawMean = rawSum / count;
            double rawStd = Math.Sqrt(Math.Max(0d, rawSquareSum / count - rawMean * rawMean));
            double invTemperature = rawStd > 1e-8d
                ? Math.Clamp(1.5d / rawStd, 1e-4d, 1000d)
                : 1d;
            double marketWeight = 0d;
            if (fitMarketWeight && rowsWithMarket > 0)
            {
                double marketMean = marketSum / rowsWithMarket;
                double marketStd = Math.Sqrt(Math.Max(
                    0d,
                    marketSquareSum / rowsWithMarket - marketMean * marketMean));
                if (marketStd > 1e-8d)
                {
                    // A modest positive market prior is a safer starting point
                    // when raw ranking scores already include market features.
                    marketWeight = 0.2d;
                }
            }

            double adaptiveClock = 0d;
            double invM = 0d;
            double vM = 0d;
            double mWeight = 0d;
            double vWeight = 0d;
            const double beta1 = 0.9d;
            const double beta2 = 0.999d;
            const double eps = 1e-8d;
            const double learningRate = 0.05d;

            double EvaluateLoss(double invT, double weight)
            {
                double loss = 0d;
                int races = 0;
                for (int r = 0; r < starts.Count; r++)
                {
                    int start = starts[r];
                    int end = ends[r];
                    int n = end - start;
                    if (n == 0)
                    {
                        continue;
                    }

                    var logits = new double[n];
                    double max = double.NegativeInfinity;
                    bool hasWinner = false;
                    for (int i = 0; i < n; i++)
                    {
                        int idx = start + i;
                        double score = double.IsFinite(rawScores[idx]) ? rawScores[idx] : 0d;
                        double market = examples[idx].MarketLogProbability;
                        if (!examples[idx].HasMarketPrice || !double.IsFinite(market))
                        {
                            market = 0d;
                        }

                        double logit = score * invT + weight * market;
                        logits[i] = logit;
                        if (logit > max)
                        {
                            max = logit;
                        }

                        if (labels[idx] >= 0.5f)
                        {
                            hasWinner = true;
                        }
                    }

                    if (!hasWinner)
                    {
                        continue;
                    }

                    double sum = 0d;
                    for (int i = 0; i < n; i++)
                    {
                        logits[i] = Math.Exp(logits[i] - max);
                        sum += logits[i];
                    }

                    if (sum <= double.Epsilon || !double.IsFinite(sum))
                    {
                        continue;
                    }

                    double winnerMass = 0d;
                    for (int i = 0; i < n; i++)
                    {
                        if (labels[start + i] >= 0.5f)
                        {
                            winnerMass += logits[i];
                        }
                    }

                    if (winnerMass > 0d)
                    {
                        loss -= Math.Log(Math.Clamp(winnerMass / sum, 1e-12d, 1d));
                        races++;
                    }
                }

                return races > 0 ? loss / races : double.MaxValue;
            }

            var groupStarts = starts.ToArray();
            var groupEnds = ends.ToArray();
            for (int iteration = 0; iteration < Math.Max(1, iterations); iteration++)
            {
                double gradInvT = 0d;
                double gradWeight = 0d;
                int usedRaces = 0;
                for (int r = 0; r < groupStarts.Length; r++)
                {
                    int start = groupStarts[r];
                    int end = groupEnds[r];
                    int n = end - start;
                    if (n < 2)
                    {
                        continue;
                    }

                    var logits = new double[n];
                    double max = double.NegativeInfinity;
                    bool hasWinner = false;
                    for (int i = 0; i < n; i++)
                    {
                        int idx = start + i;
                        double score = double.IsFinite(rawScores[idx]) ? rawScores[idx] : 0d;
                        double market = examples[idx].HasMarketPrice &&
                                        double.IsFinite(examples[idx].MarketLogProbability)
                            ? examples[idx].MarketLogProbability
                            : 0d;
                        double logit = score * invTemperature + marketWeight * market;
                        logits[i] = logit;
                        if (logit > max)
                        {
                            max = logit;
                        }

                        if (labels[idx] >= 0.5f)
                        {
                            hasWinner = true;
                        }
                    }

                    if (!hasWinner)
                    {
                        continue;
                    }

                    double sum = 0d;
                    for (int i = 0; i < n; i++)
                    {
                        logits[i] = Math.Exp(logits[i] - max);
                        sum += logits[i];
                    }

                    if (sum <= double.Epsilon || !double.IsFinite(sum))
                    {
                        continue;
                    }

                    double raceGradInvT = 0d;
                    double raceGradWeight = 0d;
                    bool hasGradMarket = fitMarketWeight;
                    for (int i = 0; i < n; i++)
                    {
                        int idx = start + i;
                        double probability = logits[i] / sum;
                        double diff = probability - (labels[idx] >= 0.5f ? 1d : 0d);
                        double score = double.IsFinite(rawScores[idx]) ? rawScores[idx] : 0d;
                        double market = examples[idx].HasMarketPrice &&
                                        double.IsFinite(examples[idx].MarketLogProbability)
                            ? examples[idx].MarketLogProbability
                            : 0d;
                        raceGradInvT += diff * score;
                        if (hasGradMarket)
                        {
                            raceGradWeight += diff * market;
                        }
                    }

                    // Average each race's gradient so large fields do not
                    // dominate; a tiny L2 keeps the market weight finite.
                    gradInvT += raceGradInvT / n;
                    if (fitMarketWeight)
                    {
                        gradWeight += raceGradWeight / n;
                    }
                    usedRaces++;
                }

                if (usedRaces == 0)
                {
                    break;
                }

                gradInvT /= usedRaces;
                gradWeight = fitMarketWeight ? gradWeight / usedRaces : 0d;
                if (fitMarketWeight)
                {
                    gradWeight += 1e-4d * marketWeight;
                }

                adaptiveClock++;
                invM = beta1 * invM + (1d - beta1) * gradInvT;
                vM = beta2 * vM + (1d - beta2) * gradInvT * gradInvT;
                mWeight = beta1 * mWeight + (1d - beta1) * gradWeight;
                vWeight = beta2 * vWeight + (1d - beta2) * gradWeight * gradWeight;
                double correction1 = 1d - Math.Pow(beta1, adaptiveClock);
                double correction2 = 1d - Math.Pow(beta2, adaptiveClock);
                double stepInvT = learningRate * (invM / correction1) /
                                  (Math.Sqrt(vM / correction2) + eps);
                double stepWeight = learningRate * (mWeight / correction1) /
                                    (Math.Sqrt(vWeight / correction2) + eps);
                invTemperature = Math.Clamp(
                    invTemperature - stepInvT,
                    1e-4d,
                    1000d);
                if (fitMarketWeight)
                {
                    marketWeight = Math.Clamp(marketWeight - stepWeight, -2d, 4d);
                }
            }

            return new Parameters
            {
                InvTemperature = invTemperature,
                MarketWeight = fitMarketWeight ? marketWeight : 0d,
                RaceLogLoss = EvaluateLoss(invTemperature, fitMarketWeight ? marketWeight : 0d)
            };
        }

        public static float[] Apply(
            IReadOnlyList<float> rawScores,
            IReadOnlyList<int> raceIds,
            IReadOnlyList<HyperparameterTrainer.RunnerExample> examples,
            Parameters parameters)
        {
            int count = Math.Min(
                rawScores.Count,
                Math.Min(raceIds.Count, examples.Count));
            var probabilities = new float[count];
            if (count == 0)
            {
                return probabilities;
            }

            double invTemperature = parameters?.InvTemperature > 1e-12d
                ? parameters.InvTemperature
                : 1d;
            double marketWeight = parameters?.MarketWeight ?? 0d;
            int start = 0;
            while (start < count)
            {
                int end = start + 1;
                while (end < count && raceIds[end] == raceIds[start])
                {
                    end++;
                }

                var logits = new double[end - start];
                double max = double.NegativeInfinity;
                for (int i = start; i < end; i++)
                {
                    double score = double.IsFinite(rawScores[i]) ? rawScores[i] : 0d;
                    double market = examples[i].HasMarketPrice &&
                                    double.IsFinite(examples[i].MarketLogProbability)
                        ? examples[i].MarketLogProbability
                        : 0d;
                    double logit = score * invTemperature + marketWeight * market;
                    logits[i - start] = logit;
                    if (logit > max)
                    {
                        max = logit;
                    }
                }

                double sum = 0d;
                for (int i = 0; i < logits.Length; i++)
                {
                    logits[i] = Math.Exp(logits[i] - max);
                    sum += logits[i];
                }

                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    double uniform = 1d / Math.Max(1, logits.Length);
                    for (int i = start; i < end; i++)
                    {
                        probabilities[i] = (float)uniform;
                    }
                }
                else
                {
                    for (int i = start; i < end; i++)
                    {
                        probabilities[i] = (float)(logits[i - start] / sum);
                    }
                }

                start = end;
            }

            return probabilities;
        }
    }
}
