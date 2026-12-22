using System;
using System.Collections.Generic;
using System.Linq;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Race-aware evaluation metrics.
    ///
    /// A horse race is a single-choice problem: exactly one runner wins (dead
    /// heats aside), and the model's probabilities are normalised over the
    /// field. The runner-level binary log loss/Brier that the trainer used to
    /// report is a proper composite score, but it is dominated by the many
    /// losers in large fields and is not the metric live betting is judged on.
    /// The race log loss (<c>-log p(winner)</c>) and top-k accuracy are the
    /// primary metrics; the runner-level scores are kept for comparison with
    /// older runs.
    /// </summary>
    public sealed record RaceEvaluationMetrics(
        double RaceLogLoss,
        double Top1Accuracy,
        double Top3Accuracy,
        double RunnerLogLoss,
        double Brier,
        int RaceCount,
        int RunnerCount)
    {
        public static RaceEvaluationMetrics Empty { get; } = new(0, 0, 0, 0, 0, 0, 0);
    }

    /// <summary>
    /// Benter (1994) / Bolton-Chapman (1986) explanatory-power metrics.
    /// Pseudo-R^2 is <c>1 - L(model) / L(uniform)</c> over the same races, so
    /// 0 means no better than picking uniformly within each field. When a
    /// market baseline is supplied, MarketPseudoR2 and DeltaR2 report how much
    /// information the model adds over the public odds (<c>R2_combined -
    /// R2_market</c>), the heuristic Benter used for expected profitability.
    /// </summary>
    public sealed record RaceInformationMetrics(
        double PseudoR2,
        double? MarketPseudoR2,
        double? DeltaR2,
        double MeanUniformLogLoss,
        int RaceCount);

    public static class RaceMetrics
    {
        private const double MinimumProbability = 1e-7;

        public static RaceEvaluationMetrics Compute(
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> predictions,
            IReadOnlyList<float> labels)
        {
            if (raceIds is null || predictions is null || labels is null)
            {
                return RaceEvaluationMetrics.Empty;
            }

            int count = Math.Min(raceIds.Count, Math.Min(predictions.Count, labels.Count));
            if (count == 0)
            {
                return RaceEvaluationMetrics.Empty;
            }

            var grouped = new Dictionary<int, List<int>>();
            var raceOrder = new List<int>();
            for (int i = 0; i < count; i++)
            {
                int raceId = raceIds[i];
                if (!grouped.TryGetValue(raceId, out var indices))
                {
                    indices = new List<int>(8);
                    grouped[raceId] = indices;
                    raceOrder.Add(raceId);
                }

                indices.Add(i);
            }

            double raceLogLoss = 0;
            double runnerLogLoss = 0;
            double brier = 0;
            int raceCount = 0;
            int runnerCount = 0;
            int top1 = 0;
            int top3 = 0;

            foreach (int raceId in raceOrder)
            {
                var indices = grouped[raceId];
                if (indices.Count == 0)
                {
                    continue;
                }

                double probabilitySum = 0;
                foreach (int index in indices)
                {
                    float probability = predictions[index];
                    if (float.IsFinite(probability) && probability > 0f)
                    {
                        probabilitySum += probability;
                    }
                }

                if (probabilitySum <= double.Epsilon || !double.IsFinite(probabilitySum))
                {
                    continue;
                }

                var normalised = new double[indices.Count];
                bool hasWinner = false;
                double winnerMass = 0;
                for (int k = 0; k < indices.Count; k++)
                {
                    int index = indices[k];
                    double probability = float.IsFinite(predictions[index]) && predictions[index] > 0f
                        ? predictions[index] / probabilitySum
                        : 0;
                    normalised[k] = probability;

                    double label = labels[index];
                    if (label >= 0.5)
                    {
                        hasWinner = true;
                        winnerMass += probability;
                    }

                    double q = Math.Clamp(probability, MinimumProbability, 1d - MinimumProbability);
                    bool isWinner = label >= 0.5;
                    double y = isWinner ? 1d : 0d;
                    runnerLogLoss -= isWinner
                        ? Math.Log(q)
                        : Math.Log(1d - q);
                    brier += (q - y) * (q - y);
                    runnerCount++;
                }

                if (!hasWinner || winnerMass <= double.Epsilon)
                {
                    // An unpriced/dead-heat race with no usable winner cannot
                    // contribute a meaningful conditional likelihood.
                    continue;
                }

                raceLogLoss -= Math.Log(Math.Clamp(winnerMass, MinimumProbability, 1d));
                raceCount++;

                // Top-k accuracy: which runners did the model rank highest?
                // A dead heat counts as correct if any winner appears in the
                // top-k, and the metric is still one observation per race.
                var ranked = Enumerable.Range(0, normalised.Length)
                    .OrderByDescending(k => normalised[k])
                    .ToList();
                if (ranked.Count > 0)
                {
                    int best = ranked[0];
                    if (labels[indices[best]] >= 0.5)
                    {
                        top1++;
                    }
                }

                int topK = Math.Min(3, ranked.Count);
                bool winnerInTopK = false;
                for (int k = 0; k < topK; k++)
                {
                    if (labels[indices[ranked[k]]] >= 0.5)
                    {
                        winnerInTopK = true;
                        break;
                    }
                }

                if (winnerInTopK)
                {
                    top3++;
                }
            }

            if (raceCount == 0 || runnerCount == 0)
            {
                return RaceEvaluationMetrics.Empty;
            }

            return new RaceEvaluationMetrics(
                raceLogLoss / raceCount,
                (double)top1 / raceCount,
                (double)top3 / raceCount,
                runnerLogLoss / runnerCount,
                brier / runnerCount,
                raceCount,
                runnerCount);
        }

        /// <summary>
        /// Computes Benter-style explanatory power against the uniform
        /// within-race baseline and, when <paramref name="marketPredictions"/>
        /// is supplied, against the no-vig market probability vector. Races
        /// without a valid winner mass are skipped; when a market baseline is
        /// supplied only races valid for both model and market are counted so
        /// the DeltaR2 comparison is paired.
        /// </summary>
        public static RaceInformationMetrics ComputeInformationMetrics(
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> predictions,
            IReadOnlyList<float> labels,
            IReadOnlyList<float>? marketPredictions = null)
        {
            if (raceIds is null || predictions is null || labels is null)
            {
                return new RaceInformationMetrics(0d, null, null, 0d, 0);
            }

            int count = Math.Min(raceIds.Count, Math.Min(predictions.Count, labels.Count));
            bool hasMarket = marketPredictions is not null &&
                             marketPredictions.Count >= count;
            if (count == 0)
            {
                return new RaceInformationMetrics(0d, hasMarket ? 0d : null, hasMarket ? 0d : null, 0d, 0);
            }

            var grouped = new Dictionary<int, List<int>>();
            var raceOrder = new List<int>();
            for (int i = 0; i < count; i++)
            {
                int raceId = raceIds[i];
                if (!grouped.TryGetValue(raceId, out var indices))
                {
                    indices = new List<int>(8);
                    grouped[raceId] = indices;
                    raceOrder.Add(raceId);
                }

                indices.Add(i);
            }

            double modelNegLog = 0d;
            double marketNegLog = 0d;
            double uniformNegLog = 0d;
            int raceCount = 0;
            foreach (int raceId in raceOrder)
            {
                var indices = grouped[raceId];
                if (indices.Count < 2)
                {
                    continue;
                }

                double modelSum = 0d;
                double marketSum = 0d;
                foreach (int index in indices)
                {
                    float model = predictions[index];
                    if (float.IsFinite(model) && model > 0f)
                    {
                        modelSum += model;
                    }

                    if (hasMarket)
                    {
                        float market = marketPredictions![index];
                        if (float.IsFinite(market) && market > 0f)
                        {
                            marketSum += market;
                        }
                    }
                }

                if (modelSum <= double.Epsilon || !double.IsFinite(modelSum))
                {
                    continue;
                }

                if (hasMarket && (marketSum <= double.Epsilon || !double.IsFinite(marketSum)))
                {
                    continue;
                }

                double modelWinnerMass = 0d;
                double marketWinnerMass = 0d;
                bool hasWinner = false;
                foreach (int index in indices)
                {
                    if (labels[index] < 0.5f)
                    {
                        continue;
                    }

                    hasWinner = true;
                    float model = predictions[index];
                    if (float.IsFinite(model) && model > 0f)
                    {
                        modelWinnerMass += model / modelSum;
                    }

                    if (hasMarket)
                    {
                        float market = marketPredictions![index];
                        if (float.IsFinite(market) && market > 0f)
                        {
                            marketWinnerMass += market / marketSum;
                        }
                    }
                }

                if (!hasWinner || modelWinnerMass <= double.Epsilon)
                {
                    continue;
                }

                if (hasMarket && marketWinnerMass <= double.Epsilon)
                {
                    continue;
                }

                modelNegLog -= Math.Log(Math.Clamp(modelWinnerMass, MinimumProbability, 1d));
                uniformNegLog += Math.Log(indices.Count);
                if (hasMarket)
                {
                    marketNegLog -= Math.Log(Math.Clamp(marketWinnerMass, MinimumProbability, 1d));
                }

                raceCount++;
            }

            if (raceCount == 0 || uniformNegLog <= double.Epsilon)
            {
                return new RaceInformationMetrics(0d, hasMarket ? 0d : null, hasMarket ? 0d : null, 0d, 0);
            }

            double pseudoR2 = 1d - modelNegLog / uniformNegLog;
            double? marketPseudoR2 = null;
            double? deltaR2 = null;
            if (hasMarket)
            {
                double value = 1d - marketNegLog / uniformNegLog;
                marketPseudoR2 = value;
                deltaR2 = pseudoR2 - value;
            }

            return new RaceInformationMetrics(
                pseudoR2,
                marketPseudoR2,
                deltaR2,
                uniformNegLog / raceCount,
                raceCount);
        }

        public static double ComputeRaceLogLoss(
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> predictions,
            IReadOnlyList<float> labels)
        {
            return Compute(raceIds, predictions, labels).RaceLogLoss;
        }

        /// <summary>
        /// Binned expected calibration error over race-normalised runner
        /// probabilities. Each bin compares the mean predicted probability
        /// with the empirical win frequency; lower is better.
        /// </summary>
        public static double ComputeExpectedCalibrationError(
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> predictions,
            IReadOnlyList<float> labels,
            int binCount = 10)
        {
            if (raceIds is null || predictions is null || labels is null || binCount <= 0)
            {
                return 0d;
            }

            int count = Math.Min(raceIds.Count, Math.Min(predictions.Count, labels.Count));
            if (count == 0)
            {
                return 0d;
            }

            var grouped = new Dictionary<int, List<int>>();
            for (int i = 0; i < count; i++)
            {
                if (!grouped.TryGetValue(raceIds[i], out var indices))
                {
                    indices = new List<int>(8);
                    grouped[raceIds[i]] = indices;
                }

                indices.Add(i);
            }

            var probabilitySum = new double[binCount];
            var outcomeSum = new double[binCount];
            var binCounts = new int[binCount];
            int total = 0;

            foreach (var indices in grouped.Values)
            {
                double normaliser = 0;
                foreach (int index in indices)
                {
                    float probability = predictions[index];
                    if (float.IsFinite(probability) && probability > 0f)
                    {
                        normaliser += probability;
                    }
                }

                if (normaliser <= double.Epsilon || !double.IsFinite(normaliser))
                {
                    continue;
                }

                foreach (int index in indices)
                {
                    double probability = float.IsFinite(predictions[index]) && predictions[index] > 0f
                        ? predictions[index] / normaliser
                        : 0d;
                    double outcome = labels[index] >= 0.5f ? 1d : 0d;
                    int bin = Math.Clamp((int)(probability * binCount), 0, binCount - 1);
                    probabilitySum[bin] += probability;
                    outcomeSum[bin] += outcome;
                    binCounts[bin]++;
                    total++;
                }
            }

            if (total == 0)
            {
                return 0d;
            }

            double error = 0d;
            for (int bin = 0; bin < binCount; bin++)
            {
                if (binCounts[bin] == 0)
                {
                    continue;
                }

                double meanProbability = probabilitySum[bin] / binCounts[bin];
                double meanOutcome = outcomeSum[bin] / binCounts[bin];
                error += binCounts[bin] / (double)total * Math.Abs(meanProbability - meanOutcome);
            }

            return error;
        }

        public static (double Top1, double Top3) ComputeAccuracy(
            IReadOnlyList<int> raceIds,
            IReadOnlyList<float> predictions,
            IReadOnlyList<float> labels)
        {
            var metrics = Compute(raceIds, predictions, labels);
            return (metrics.Top1Accuracy, metrics.Top3Accuracy);
        }

        /// <summary>
        /// Applies the base final-race softening (p_i proportional to
        /// p_i^exponent) once per contiguous race group, matching
        /// <see cref="TrainedModelRuntime"/>'s live transform. Callers must
        /// apply it to the final top-level model/ensemble probabilities, not
        /// to individual ensemble members before combination.
        /// </summary>
        public static float[] ApplyProbabilityExponent(
            IReadOnlyList<float> predictions,
            IReadOnlyList<int> raceIds,
            double exponent)
        {
            if (predictions is null || raceIds is null)
            {
                return Array.Empty<float>();
            }

            int count = Math.Min(predictions.Count, raceIds.Count);
            if (count == 0)
            {
                return Array.Empty<float>();
            }

            if (!double.IsFinite(exponent) || exponent <= 0d || Math.Abs(exponent - 1d) < 1e-12)
            {
                var copy = new float[count];
                for (int i = 0; i < count; i++)
                {
                    copy[i] = float.IsFinite(predictions[i]) && predictions[i] > 0f
                        ? predictions[i]
                        : 0f;
                }

                return copy;
            }

            var output = new float[count];
            int start = 0;
            while (start < count)
            {
                int end = start + 1;
                while (end < count && raceIds[end] == raceIds[start])
                {
                    end++;
                }

                double sum = 0d;
                for (int i = start; i < end; i++)
                {
                    double p = float.IsFinite(predictions[i]) ? predictions[i] : 0d;
                    p = Math.Max(p, 1e-12d);
                    output[i] = (float)Math.Pow(p, exponent);
                    sum += output[i];
                }

                if (sum > double.Epsilon && double.IsFinite(sum))
                {
                    for (int i = start; i < end; i++)
                    {
                        output[i] = (float)(output[i] / sum);
                    }
                }
                else
                {
                    // Preserve total mass for an all-zero/degenerate race.
                    double uniform = (end - start) > 0 ? 1d / (end - start) : 0d;
                    for (int i = start; i < end; i++)
                    {
                        output[i] = (float)uniform;
                    }
                }

                start = end;
            }

            return output;
        }

        /// <summary>
        /// Combines several probability vectors by averaging them in probability
        /// space and renormalising per race. This is the arithmetic counterpart
        /// to <see cref="AverageLogProbabilities"/> used to compare ensemble
        /// combination rules.
        /// </summary>
        public static float[] AverageProbabilities(
            IReadOnlyList<IReadOnlyList<float>> memberPredictions,
            IReadOnlyList<int> raceIds)
        {
            if (memberPredictions is null || memberPredictions.Count == 0)
            {
                return Array.Empty<float>();
            }

            int count = memberPredictions[0].Count;
            if (count == 0 || raceIds.Count != count)
            {
                return Array.Empty<float>();
            }

            var output = new float[count];
            int start = 0;
            while (start < count)
            {
                int end = start + 1;
                while (end < count && raceIds[end] == raceIds[start])
                {
                    end++;
                }

                for (int i = start; i < end; i++)
                {
                    double sum = 0;
                    int members = 0;
                    foreach (var predictions in memberPredictions)
                    {
                        if (predictions.Count != count)
                        {
                            continue;
                        }

                        double probability = predictions[i];
                        if (double.IsFinite(probability) && probability > 0)
                        {
                            sum += probability;
                        }

                        members++;
                    }

                    output[i] = members > 0 ? (float)(sum / members) : 0f;
                }

                double total = 0;
                for (int i = start; i < end; i++)
                {
                    if (float.IsFinite(output[i]) && output[i] > 0)
                    {
                        total += output[i];
                    }
                }

                if (total > double.Epsilon && double.IsFinite(total))
                {
                    for (int i = start; i < end; i++)
                    {
                        output[i] = (float)(Math.Max(0f, output[i]) / total);
                    }
                }

                start = end;
            }

            return output;
        }

        /// <summary>
        /// Combines several probability vectors by averaging in log space and
        /// renormalising per race. Averaging logits is the standard way to
        /// ensemble conditional-logit models because it preserves the relative
        /// confidence of each member instead of letting one overconfident member
        /// dominate.
        /// </summary>
        public static float[] AverageLogProbabilities(
            IReadOnlyList<IReadOnlyList<float>> memberPredictions,
            IReadOnlyList<int> raceIds)
        {
            if (memberPredictions is null || memberPredictions.Count == 0)
            {
                return Array.Empty<float>();
            }

            int count = memberPredictions[0].Count;
            if (count == 0 || raceIds.Count != count)
            {
                return Array.Empty<float>();
            }

            var output = new float[count];
            int start = 0;
            while (start < count)
            {
                int end = start + 1;
                while (end < count && raceIds[end] == raceIds[start])
                {
                    end++;
                }

                for (int i = start; i < end; i++)
                {
                    double logSum = 0;
                    int members = 0;
                    foreach (var predictions in memberPredictions)
                    {
                        if (predictions.Count != count)
                        {
                            continue;
                        }

                        double probability = predictions[i];
                        if (!double.IsFinite(probability))
                        {
                            probability = 0;
                        }

                        // Clamp rather than skip: a member that assigns a zero
                        // probability must still pull the ensemble down.
                        logSum += Math.Log(Math.Max(probability, 1e-12));
                        members++;
                    }

                    output[i] = members > 0
                        ? (float)Math.Exp(logSum / members)
                        : 0f;
                }

                double sum = 0;
                for (int i = start; i < end; i++)
                {
                    if (float.IsFinite(output[i]) && output[i] > 0)
                    {
                        sum += output[i];
                    }
                }

                if (sum > double.Epsilon && double.IsFinite(sum))
                {
                    for (int i = start; i < end; i++)
                    {
                        output[i] = (float)(Math.Max(0f, output[i]) / sum);
                    }
                }

                start = end;
            }

            return output;
        }
    }
}
