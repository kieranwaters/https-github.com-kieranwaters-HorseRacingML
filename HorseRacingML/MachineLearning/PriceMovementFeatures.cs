using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Pre-decision price-movement features. Historical rows compare the
    /// opening show with the T-N anchor decision price; live rows compare the
    /// first captured flow snapshot with the decision-time quote. Betfair
    /// pre-off high/low columns (already filtered to the T-N cutoff by the
    /// historical importer) provide range position and volatility. All values
    /// are written for every runner with explicit missing flags so the schema
    /// remains stable.
    /// </summary>
    internal static class PriceMovementFeatures
    {
        public static readonly string[] FeatureNames =
        {
            "MarketMoveOpeningToAnchorLog",
            "MarketMoveOpeningToAnchorProbDelta",
            "MarketMoveOpeningToAnchorRankRelative",
            "MarketMoveOpeningToAnchorMinusFieldMean",
            "MarketMoveOpeningToAnchorFieldMean",
            "MarketMoveOpeningToAnchorRankChange",
            "MarketMovePriceMissing",
            "MarketMoveProbDeltaMissing",
            "MarketMoveRankChangeMissing",
            "MarketMoveBfPositionInRange",
            "MarketMoveBfRangeLog",
            "MarketMoveBfAnchorVsMidLog",
            "MarketMoveBfPositionMinusFieldMean",
            "MarketMoveBfMissing",
            "MarketMoveT60ToDecisionLog",
            "MarketMoveT30ToDecisionLog",
            "MarketMoveT15ToDecisionLog",
            "MarketMoveT60ToT30Log",
            "MarketMoveT30ToT15Log",
            "MarketMoveT60ToDecisionRankRelative",
            "MarketMoveT60ToDecisionMinusFieldMean",
            "MarketMoveT30ToDecisionRankRelative",
            "MarketMoveT30ToDecisionMinusFieldMean",
            "MarketMoveT60Missing",
            "MarketMoveT30Missing",
            "MarketMoveT15Missing"
        };

        public static void AddFeatures(
            IReadOnlyList<Dictionary<string, object?>> rows,
            IReadOnlyList<float> decisionPrices,
            IReadOnlyList<float> decisionProbabilities,
            IReadOnlyList<int> marketRanks,
            IReadOnlyList<float> openingPrices,
            IReadOnlyList<float> openingRankRelative,
            bool openingUsable,
            int marketSourceCode)
        {
            if (rows is null || rows.Count == 0)
            {
                return;
            }

            int count = rows.Count;
            if (decisionPrices.Count != count ||
                decisionProbabilities.Count != count ||
                marketRanks.Count != count ||
                openingPrices.Count != count ||
                openingRankRelative.Count != count)
            {
                return;
            }

            bool anchorLike = marketSourceCode == MarketPriceBookSelector.SourceAnchor ||
                              marketSourceCode == MarketPriceBookSelector.SourceLive;

            double openingOverround = 0d;
            for (int i = 0; i < count; i++)
            {
                if (IsPriced(openingPrices[i]))
                {
                    openingOverround += 1d / openingPrices[i];
                }
            }

            var moveLogs = new double?[count];
            var moveRankRelative = new float[count];
            var moveMinusMean = new float[count];
            var moveProbDelta = new float[count];
            var rankChange = new float[count];
            var bfPosition = new double?[count];
            var bfRangeLog = new float[count];
            var bfVsMidLog = new float[count];
            var bfPositionMinusMean = new float[count];
            var t60Logs = new double?[count];
            var t30Logs = new double?[count];
            var t60RankRelative = new float[count];
            var t60MinusMean = new float[count];
            var t30RankRelative = new float[count];
            var t30MinusMean = new float[count];

            Array.Fill(moveRankRelative, 0.5f);
            Array.Fill(t60RankRelative, 0.5f);
            Array.Fill(t30RankRelative, 0.5f);
            Array.Fill(bfPosition, null);
            var validLogs = new List<double>(count);
            var validBfPositions = new List<double>(count);

            for (int i = 0; i < count; i++)
            {
                var row = rows[i];
                float decisionPrice = anchorLike && IsPriced(decisionPrices[i])
                    ? decisionPrices[i]
                    : 0f;
                float earlyPrice = IsPriced(openingPrices[i]) ? openingPrices[i] : 0f;
                if (TryReadFloat(row, "MarketMoveEarlyPrice", out var earlyOverride) &&
                    IsPriced(earlyOverride))
                {
                    earlyPrice = earlyOverride;
                }

                bool hasMove = decisionPrice > 1f &&
                               earlyPrice > 1f &&
                               float.IsFinite(decisionPrice) &&
                               float.IsFinite(earlyPrice);
                if (hasMove)
                {
                    // Positive = odds shortened (backed), matching
                    // MarketMoveOpeningToLowLog and MarketBookSteam.
                    double move = Math.Log((double)earlyPrice / decisionPrice);
                    if (double.IsFinite(move))
                    {
                        moveLogs[i] = move;
                        validLogs.Add(move);
                    }
                    else
                    {
                        hasMove = false;
                    }
                }

                row["MarketMoveOpeningToAnchorLog"] = hasMove
                    ? (float)moveLogs[i]!.Value
                    : 0f;
                row["MarketMovePriceMissing"] = hasMove ? 0f : 1f;

                bool hasProbDelta = false;
                if (hasMove &&
                    openingOverround > double.Epsilon &&
                    IsPriced(openingPrices[i]) &&
                    decisionProbabilities[i] > 0f &&
                    float.IsFinite(decisionProbabilities[i]))
                {
                    double openProb = (1d / openingPrices[i]) / openingOverround;
                    double delta = Math.Clamp(decisionProbabilities[i], 0d, 1d) -
                                   Math.Clamp(openProb, 0d, 1d);
                    if (double.IsFinite(delta))
                    {
                        moveProbDelta[i] = (float)delta;
                        hasProbDelta = true;
                    }
                }

                row["MarketMoveOpeningToAnchorProbDelta"] = moveProbDelta[i];
                row["MarketMoveProbDeltaMissing"] = hasProbDelta ? 0f : 1f;

                bool hasRankChange = openingUsable &&
                                     openingRankRelative[i] > 0f &&
                                     marketRanks[i] > 0 &&
                                     count > 0;
                if (hasRankChange)
                {
                    float currentRankRelative = marketRanks[i] / (float)count;
                    rankChange[i] = openingRankRelative[i] - currentRankRelative;
                }

                row["MarketMoveOpeningToAnchorRankChange"] = rankChange[i];
                row["MarketMoveRankChangeMissing"] = hasRankChange ? 0f : 1f;

                float preOffHigh = TryReadFloat(row, "BetfairPreOffHigh", out var highValue)
                    ? highValue
                    : 0f;
                float preOffLow = TryReadFloat(row, "BetfairPreOffLow", out var lowValue)
                    ? lowValue
                    : 0f;
                bool hasBfRange = anchorLike &&
                                  decisionPrice > 1f &&
                                  preOffHigh > 1f &&
                                  preOffLow > 1f &&
                                  preOffHigh > preOffLow &&
                                  float.IsFinite(preOffHigh) &&
                                  float.IsFinite(preOffLow);
                if (hasBfRange)
                {
                    double position = Math.Clamp(
                        ((double)decisionPrice - preOffLow) / (preOffHigh - preOffLow),
                        0d,
                        1d);
                    double range = Math.Log((double)preOffHigh / preOffLow);
                    double mid = Math.Sqrt((double)preOffLow * preOffHigh);
                    double vsMid = mid > 0d
                        ? Math.Log((double)decisionPrice / mid)
                        : 0d;
                    if (double.IsFinite(position) &&
                        double.IsFinite(range) &&
                        double.IsFinite(vsMid))
                    {
                        bfPosition[i] = position;
                        bfRangeLog[i] = (float)range;
                        bfVsMidLog[i] = (float)vsMid;
                        validBfPositions.Add(position);
                    }
                    else
                    {
                        hasBfRange = false;
                    }
                }

                row["MarketMoveBfPositionInRange"] = hasBfRange
                    ? (float)bfPosition[i]!.Value
                    : 0.5f;
                row["MarketMoveBfRangeLog"] = hasBfRange ? bfRangeLog[i] : 0f;
                row["MarketMoveBfAnchorVsMidLog"] = hasBfRange ? bfVsMidLog[i] : 0f;
                row["MarketMoveBfMissing"] = hasBfRange ? 0f : 1f;

                float t60Price = TryReadFloat(row, "BetfairLastTradedT60", out var t60Value) &&
                                 IsPriced(t60Value)
                    ? t60Value
                    : 0f;
                float t30Price = TryReadFloat(row, "BetfairLastTradedT30", out var t30Value) &&
                                 IsPriced(t30Value)
                    ? t30Value
                    : 0f;
                float t15Price = TryReadFloat(row, "BetfairLastTradedT15", out var t15Value) &&
                                 IsPriced(t15Value)
                    ? t15Value
                    : 0f;

                bool hasT60 = anchorLike && decisionPrice > 1f && t60Price > 1f;
                bool hasT30 = anchorLike && decisionPrice > 1f && t30Price > 1f;
                bool hasT15 = anchorLike && decisionPrice > 1f && t15Price > 1f;
                bool hasT60T30 = anchorLike && t60Price > 1f && t30Price > 1f;
                bool hasT30T15 = anchorLike && t30Price > 1f && t15Price > 1f;
                double t60Log = hasT60 ? Math.Log((double)t60Price / decisionPrice) : 0d;
                double t30Log = hasT30 ? Math.Log((double)t30Price / decisionPrice) : 0d;
                double t15Log = hasT15 ? Math.Log((double)t15Price / decisionPrice) : 0d;
                double t60T30Log = hasT60T30 ? Math.Log((double)t60Price / t30Price) : 0d;
                double t30T15Log = hasT30T15 ? Math.Log((double)t30Price / t15Price) : 0d;
                if (hasT60 && double.IsFinite(t60Log))
                {
                    t60Logs[i] = t60Log;
                }
                else
                {
                    hasT60 = false;
                }

                if (hasT30 && double.IsFinite(t30Log))
                {
                    t30Logs[i] = t30Log;
                }
                else
                {
                    hasT30 = false;
                }

                row["MarketMoveT60ToDecisionLog"] = hasT60 ? (float)t60Log : 0f;
                row["MarketMoveT30ToDecisionLog"] = hasT30 ? (float)t30Log : 0f;
                row["MarketMoveT15ToDecisionLog"] = hasT15 && double.IsFinite(t15Log)
                    ? (float)t15Log
                    : 0f;
                row["MarketMoveT60ToT30Log"] = hasT60T30 && double.IsFinite(t60T30Log)
                    ? (float)t60T30Log
                    : 0f;
                row["MarketMoveT30ToT15Log"] = hasT30T15 && double.IsFinite(t30T15Log)
                    ? (float)t30T15Log
                    : 0f;
                row["MarketMoveT60Missing"] = hasT60 ? 0f : 1f;
                row["MarketMoveT30Missing"] = hasT30 ? 0f : 1f;
                row["MarketMoveT15Missing"] = hasT15 ? 0f : 1f;
            }

            float fieldMeanMove = validLogs.Count > 0
                ? (float)validLogs.Average()
                : 0f;
            if (validLogs.Count > 0)
            {
                var ordered = Enumerable.Range(0, count)
                    .Where(index => moveLogs[index].HasValue)
                    .OrderByDescending(index => moveLogs[index]!.Value)
                    .ThenBy(index => index)
                    .ToList();
                for (int position = 0; position < ordered.Count; position++)
                {
                    moveRankRelative[ordered[position]] =
                        (position + 1f) / ordered.Count;
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (moveLogs[i].HasValue)
                {
                    moveMinusMean[i] = (float)moveLogs[i]!.Value - fieldMeanMove;
                }
            }

            float fieldMeanBfPosition = validBfPositions.Count > 0
                ? (float)validBfPositions.Average()
                : 0.5f;
            for (int i = 0; i < count; i++)
            {
                if (bfPosition[i].HasValue)
                {
                    bfPositionMinusMean[i] = (float)bfPosition[i]!.Value - fieldMeanBfPosition;
                }

                var row = rows[i];
                row["MarketMoveOpeningToAnchorRankRelative"] = moveRankRelative[i];
                row["MarketMoveOpeningToAnchorMinusFieldMean"] = moveLogs[i].HasValue
                    ? moveMinusMean[i]
                    : 0f;
                row["MarketMoveOpeningToAnchorFieldMean"] = fieldMeanMove;
                row["MarketMoveBfPositionMinusFieldMean"] = bfPosition[i].HasValue
                    ? bfPositionMinusMean[i]
                    : 0f;
            }

            ApplyFieldRelative(
                t60Logs,
                rows,
                "MarketMoveT60ToDecisionRankRelative",
                "MarketMoveT60ToDecisionMinusFieldMean");
            ApplyFieldRelative(
                t30Logs,
                rows,
                "MarketMoveT30ToDecisionRankRelative",
                "MarketMoveT30ToDecisionMinusFieldMean");
        }

        private static void ApplyFieldRelative(
            double?[] logs,
            IReadOnlyList<Dictionary<string, object?>> rows,
            string rankKey,
            string minusMeanKey)
        {
            var valid = new List<double>(rows.Count);
            for (int i = 0; i < logs.Length; i++)
            {
                if (logs[i].HasValue && double.IsFinite(logs[i]!.Value))
                {
                    valid.Add(logs[i]!.Value);
                }
            }

            double mean = valid.Count > 0 ? valid.Average() : 0d;
            var ranked = Enumerable.Range(0, logs.Length)
                .Where(index => logs[index].HasValue && double.IsFinite(logs[index]!.Value))
                .OrderByDescending(index => logs[index]!.Value)
                .ThenBy(index => index)
                .ToList();
            var rankRelative = new float[logs.Length];
            Array.Fill(rankRelative, 0.5f);
            for (int position = 0; position < ranked.Count; position++)
            {
                rankRelative[ranked[position]] = (position + 1f) / ranked.Count;
            }

            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                bool validValue = i < logs.Length &&
                                  logs[i].HasValue &&
                                  double.IsFinite(logs[i]!.Value);
                row[rankKey] = validValue ? rankRelative[i] : 0.5f;
                row[minusMeanKey] = validValue ? (float)(logs[i]!.Value - mean) : 0f;
            }
        }

        private static bool IsPriced(float price) =>
            price > 1f && float.IsFinite(price);

        private static bool TryReadFloat(
            IReadOnlyDictionary<string, object?> row,
            string key,
            out float value)
        {
            value = 0f;
            if (row is null || !row.TryGetValue(key, out var raw) || raw is null)
            {
                return false;
            }

            try
            {
                value = raw is string text
                    ? float.Parse(text, NumberStyles.Any, CultureInfo.InvariantCulture)
                    : Convert.ToSingle(raw, CultureInfo.InvariantCulture);
                return float.IsFinite(value);
            }
            catch
            {
                return false;
            }
        }
    }
}
