using System;
using System.Collections.Generic;
using System.Linq;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Pure per-race normalisation, calibration and scoring helpers shared by
    /// the binary and race-softmax training paths. Extracted from
    /// HyperparameterTrainer so the numerical code can be reviewed and tested
    /// independently of the TensorFlow session/graph code.
    /// </summary>
    internal static class RaceSoftmaxCalibration
    {
    /// <summary>
    /// Normalises predictions to sum to one within each race. Softmax
    /// predictions are already normalised; this is intentionally idempotent
    /// so the same metric path can be used for the binary fallback.
    /// </summary>
    internal static void NormalizePerRace(float[] predictions, IReadOnlyList<int> raceIds)
    {
        if (predictions.Length == 0 || raceIds.Count == 0)
        {
            return;
        }

        int start = 0;
        while (start < predictions.Length)
        {
            int end = start + 1;
            while (end < predictions.Length && raceIds[end] == raceIds[start])
            {
                end++;
            }

            double sum = 0;
            for (int i = start; i < end; i++)
            {
                if (float.IsFinite(predictions[i]) && predictions[i] > 0f)
                {
                    sum += predictions[i];
                }
            }

            if (sum > 0 && double.IsFinite(sum))
            {
                for (int i = start; i < end; i++)
                {
                    predictions[i] = (float)(Math.Max(0f, predictions[i]) / sum);
                }
            }

            start = end;
        }
    }

    /// <summary>
    /// Fits a single temperature by minimising the race-level conditional
    /// log loss (<c>-log p(winner)</c>). This is the metric RaceSoftmax is
    /// trained with and the metric live betting is judged on. The old
    /// runner-level binary fit is kept for the legacy Binary objective.
    /// </summary>
    internal static double FitTemperaturePerRaceCategorical(
        float[] predictions,
        float[] labels,
        IReadOnlyList<int> raceIds)
    {
        if (predictions.Length == 0 || predictions.Length != labels.Length || raceIds.Count != predictions.Length)
        {
            return 1.0;
        }

        // Precompute race boundaries, winner positions and clamped log
        // probabilities once. The grid search evaluates ~100 temperatures,
        // and previously rescanned the full arrays and called Math.Pow for
        // every runner on each evaluation.
        var logProbabilities = new double[predictions.Length];
        for (int i = 0; i < predictions.Length; i++)
        {
            double p = Math.Clamp((double)predictions[i], 1e-12, 1.0);
            logProbabilities[i] = Math.Log(p);
        }

        var raceStarts = new List<int>();
        var raceEnds = new List<int>();
        var raceWinners = new List<int[]>();
        int scan = 0;
        while (scan < predictions.Length)
        {
            int end = scan + 1;
            while (end < predictions.Length && raceIds[end] == raceIds[scan])
            {
                end++;
            }

            var winners = new List<int>();
            for (int i = scan; i < end; i++)
            {
                if (labels[i] >= 0.5f)
                {
                    winners.Add(i);
                }
            }

            raceStarts.Add(scan);
            raceEnds.Add(end);
            raceWinners.Add(winners.ToArray());
            scan = end;
        }

        double bestTemperature = 1.0;
        double bestLoss = double.MaxValue;

        double Evaluate(double temperature)
        {
            if (!(temperature > 0) || !double.IsFinite(temperature))
            {
                return double.MaxValue;
            }

            double inverseTemperature = 1.0 / temperature;
            double loss = 0;
            int races = 0;
            for (int r = 0; r < raceStarts.Count; r++)
            {
                int index = raceStarts[r];
                int end = raceEnds[r];

                double sum = 0;
                for (int i = index; i < end; i++)
                {
                    sum += Math.Exp(logProbabilities[i] * inverseTemperature);
                }

                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    continue;
                }

                var winners = raceWinners[r];
                double winnerMass = 0;
                for (int w = 0; w < winners.Length; w++)
                {
                    winnerMass += Math.Exp(logProbabilities[winners[w]] * inverseTemperature);
                }

                if (winners.Length > 0 && winnerMass > double.Epsilon)
                {
                    double q = Math.Clamp(winnerMass / sum, 1e-12, 1d);
                    loss -= Math.Log(q);
                    races++;
                }
            }

            return races == 0 ? double.MaxValue : loss / races;
        }

        for (double temperature = 0.25; temperature <= 4.0; temperature += 0.05)
        {
            double loss = Evaluate(temperature);
            if (loss < bestLoss)
            {
                bestLoss = loss;
                bestTemperature = temperature;
            }
        }

        // Refine around the coarse optimum so the final temperature is not
        // quantised to a 0.05 step.
        double coarse = bestTemperature;
        for (double temperature = Math.Max(0.1, coarse - 0.1);
             temperature <= Math.Min(6.0, coarse + 0.1);
             temperature += 0.01)
        {
            double loss = Evaluate(temperature);
            if (loss < bestLoss)
            {
                bestLoss = loss;
                bestTemperature = temperature;
            }
        }

        return Math.Round(bestTemperature, 4);
    }

    internal static double FitTemperaturePerRace(
        float[] predictions,
        float[] labels,
        IReadOnlyList<int> raceIds)
    {
        if (predictions.Length == 0 || predictions.Length != labels.Length || raceIds.Count != predictions.Length)
        {
            return 1.0;
        }

        double bestTemperature = 1.0;
        double bestLoss = double.MaxValue;

        for (double temperature = 0.25; temperature <= 4.0; temperature += 0.05)
        {
            double loss = 0;
            int index = 0;
            while (index < predictions.Length)
            {
                int end = index + 1;
                while (end < predictions.Length && raceIds[end] == raceIds[index])
                {
                    end++;
                }

                double sum = 0;
                for (int i = index; i < end; i++)
                {
                    double p = Math.Clamp((double)predictions[i], 1e-12, 1.0);
                    sum += Math.Pow(p, 1.0 / temperature);
                }

                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    index = end;
                    continue;
                }

                for (int i = index; i < end; i++)
                {
                    double p = Math.Clamp((double)predictions[i], 1e-12, 1.0);
                    double q = Math.Pow(p, 1.0 / temperature) / sum;
                    q = Math.Clamp(q, 1e-7, 1 - 1e-7);
                    double target = labels[i];
                    loss -= target * Math.Log(q) + (1 - target) * Math.Log(1 - q);
                }

                index = end;
            }

            if (loss < bestLoss)
            {
                bestLoss = loss;
                bestTemperature = temperature;
            }
        }

        return bestTemperature;
    }

    internal static void ApplyTemperaturePerRace(
        float[] predictions,
        IReadOnlyList<int> raceIds,
        double temperature)
    {
        if (predictions.Length == 0 || temperature <= 0 || !double.IsFinite(temperature))
        {
            return;
        }

        int start = 0;
        while (start < predictions.Length)
        {
            int end = start + 1;
            while (end < predictions.Length && raceIds[end] == raceIds[start])
            {
                end++;
            }

            double sum = 0;
            for (int i = start; i < end; i++)
            {
                double p = Math.Clamp((double)predictions[i], 1e-12, 1.0);
                sum += Math.Pow(p, 1.0 / temperature);
            }

            if (sum > double.Epsilon && double.IsFinite(sum))
            {
                for (int i = start; i < end; i++)
                {
                    double p = Math.Clamp((double)predictions[i], 1e-12, 1.0);
                    predictions[i] = (float)(Math.Pow(p, 1.0 / temperature) / sum);
                }
            }

            start = end;
        }
    }

    internal static double ComputeLogLossScore(float[] predictions, float[] labels)
    {
        if (predictions.Length == 0)
        {
            return 0;
        }

        double sum = 0;
        for (int i = 0; i < predictions.Length; i++)
        {
            double p = Math.Clamp((double)predictions[i], 1e-7, 1 - 1e-7);
            double target = labels[i];
            sum -= target * Math.Log(p) + (1 - target) * Math.Log(1 - p);
        }
        return sum / predictions.Length;
    }

    internal static double ComputeBrierScore(float[] predictions, float[] labels)
    {
        if (predictions.Length == 0)
        {
            return 0;
        }

        double sum = 0;
        for (int i = 0; i < predictions.Length; i++)
        {
            double diff = predictions[i] - labels[i];
            sum += diff * diff;
        }
        return sum / predictions.Length;
    }

    internal static void ShuffleIndices(int[] values, Random random)
    {
        for (int i = values.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }
    }

    }
}
