using System;
using System.Collections.Generic;

namespace HorseRacingML.ML
{
    internal sealed class MarketPriceSelection
    {
        public float[] Prices { get; init; } = Array.Empty<float>();
        public int SourceCode { get; init; }
        public int AnchorPricedRunners { get; init; }
        public int LivePricedRunners { get; init; }
        public int OpeningPricedRunners { get; init; }
        public bool CompletedPartialAnchor { get; init; }
    }

    /// <summary>
    /// Chooses one coherent pre-off market price source for a race. Historical
    /// rows prefer the timestamped T-N Betfair anchor when the full book is
    /// present. When only part of the anchor book exists but the opening book
    /// is complete, the anchor book is completed by taking the opening-implied
    /// probability for the missing runners and allocating the remaining mass
    /// to the observed anchor runners in proportion to their conditional anchor
    /// probabilities. This avoids falling back to the much weaker opening show
    /// for every partial-anchor race.
    /// </summary>
    internal static class MarketPriceBookSelector
    {
        public const int SourceNone = 0;
        public const int SourceAnchor = 1;
        public const int SourceLive = 2;
        public const int SourceOpening = 3;

        public static MarketPriceSelection Select(
            IReadOnlyList<float> anchorPrices,
            IReadOnlyList<float> livePrices,
            IReadOnlyList<float> openingPrices,
            bool completePartialAnchor)
        {
            if (anchorPrices is null) throw new ArgumentNullException(nameof(anchorPrices));
            if (livePrices is null) throw new ArgumentNullException(nameof(livePrices));
            if (openingPrices is null) throw new ArgumentNullException(nameof(openingPrices));

            int rowCount = anchorPrices.Count;
            if (livePrices.Count != rowCount || openingPrices.Count != rowCount)
            {
                throw new ArgumentException("Market price arrays must have the same runner count.");
            }

            int anchorCount = CountPriced(anchorPrices);
            int liveCount = CountPriced(livePrices);
            int openingCount = CountPriced(openingPrices);

            float[] marketPrices;
            int sourceCode;
            bool completed = false;

            if (rowCount > 0 && anchorCount == rowCount)
            {
                sourceCode = SourceAnchor;
                marketPrices = CopyPrices(anchorPrices);
            }
            else if (rowCount > 0 && liveCount == rowCount)
            {
                sourceCode = SourceLive;
                marketPrices = CopyPrices(livePrices);
            }
            else if (rowCount > 0 && openingCount == rowCount)
            {
                if (completePartialAnchor &&
                    anchorCount >= 2 &&
                    anchorCount < rowCount &&
                    TryCompletePartialAnchor(anchorPrices, openingPrices, out var completedPrices))
                {
                    sourceCode = SourceAnchor;
                    marketPrices = completedPrices;
                    completed = true;
                }
                else
                {
                    sourceCode = SourceOpening;
                    marketPrices = CopyPrices(openingPrices);
                }
            }
            else if (anchorCount >= liveCount &&
                     anchorCount >= openingCount &&
                     anchorCount > 0)
            {
                sourceCode = SourceAnchor;
                marketPrices = CopyPrices(anchorPrices);
            }
            else if (liveCount >= openingCount && liveCount > 0)
            {
                sourceCode = SourceLive;
                marketPrices = CopyPrices(livePrices);
            }
            else if (openingCount > 0)
            {
                sourceCode = SourceOpening;
                marketPrices = CopyPrices(openingPrices);
            }
            else
            {
                sourceCode = SourceNone;
                marketPrices = CopyPrices(anchorPrices);
            }

            return new MarketPriceSelection
            {
                Prices = marketPrices,
                SourceCode = sourceCode,
                AnchorPricedRunners = anchorCount,
                LivePricedRunners = liveCount,
                OpeningPricedRunners = openingCount,
                CompletedPartialAnchor = completed
            };
        }

        private static int CountPriced(IReadOnlyList<float> prices)
        {
            int count = 0;
            for (int i = 0; i < prices.Count; i++)
            {
                if (IsPriced(prices[i]))
                {
                    count++;
                }
            }

            return count;
        }

        private static bool IsPriced(float price) => price > 1f && float.IsFinite(price);

        private static float[] CopyPrices(IReadOnlyList<float> prices)
        {
            var copy = new float[prices.Count];
            for (int i = 0; i < prices.Count; i++)
            {
                copy[i] = prices[i];
            }

            return copy;
        }

        private static bool TryCompletePartialAnchor(
            IReadOnlyList<float> anchorPrices,
            IReadOnlyList<float> openingPrices,
            out float[] completedPrices)
        {
            completedPrices = Array.Empty<float>();
            int count = anchorPrices.Count;
            if (count < 2 || openingPrices.Count != count)
            {
                return false;
            }

            double anchorOverround = 0d;
            double openingOverround = 0d;
            for (int i = 0; i < count; i++)
            {
                if (IsPriced(anchorPrices[i]))
                {
                    anchorOverround += 1d / anchorPrices[i];
                }

                if (!IsPriced(openingPrices[i]))
                {
                    return false;
                }

                openingOverround += 1d / openingPrices[i];
            }

            if (anchorOverround <= double.Epsilon ||
                openingOverround <= double.Epsilon ||
                !double.IsFinite(anchorOverround) ||
                !double.IsFinite(openingOverround))
            {
                return false;
            }

            double missingMass = 0d;
            for (int i = 0; i < count; i++)
            {
                if (!IsPriced(anchorPrices[i]))
                {
                    missingMass += (1d / openingPrices[i]) / openingOverround;
                }
            }

            if (missingMass <= 1e-9 || missingMass >= 1d - 1e-9)
            {
                return false;
            }

            var result = new float[count];
            for (int i = 0; i < count; i++)
            {
                double probability;
                if (IsPriced(anchorPrices[i]))
                {
                    double anchorConditional = (1d / anchorPrices[i]) / anchorOverround;
                    probability = anchorConditional * (1d - missingMass);
                }
                else
                {
                    probability = (1d / openingPrices[i]) / openingOverround;
                }

                if (!(probability > 1e-12) || !double.IsFinite(probability))
                {
                    return false;
                }

                // Preserve the anchor book's overround so the downstream
                // de-vig and MarketOverround feature stay on the same scale.
                double price = 1d / (probability * anchorOverround);
                if (!double.IsFinite(price) || price <= 1d || price > float.MaxValue)
                {
                    return false;
                }

                result[i] = (float)price;
            }

            completedPrices = result;
            return true;
        }
    }
}
