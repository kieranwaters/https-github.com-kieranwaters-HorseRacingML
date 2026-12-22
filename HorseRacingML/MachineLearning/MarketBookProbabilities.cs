using System;
using System.Collections.Generic;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Pure helpers for converting decimal-priced books (industry SP and
    /// similar) into within-race no-vig probability vectors, matching the
    /// market normalisation used by the trainers and evaluation baselines.
    /// Entries without a usable price (&gt; 1) remain zero.
    /// </summary>
    internal static class MarketBookProbabilities
    {
        public static double[] FromDecimalPrices(IReadOnlyList<decimal?> prices)
        {
            if (prices is null || prices.Count == 0)
            {
                return Array.Empty<double>();
            }

            var output = new double[prices.Count];
            double overround = 0d;
            for (int i = 0; i < prices.Count; i++)
            {
                decimal? price = prices[i];
                if (price.HasValue && price.Value > 1m)
                {
                    overround += 1d / (double)price.Value;
                }
            }

            if (overround <= double.Epsilon || !double.IsFinite(overround))
            {
                return output;
            }

            for (int i = 0; i < prices.Count; i++)
            {
                decimal? price = prices[i];
                if (price.HasValue && price.Value > 1m)
                {
                    output[i] = (1d / (double)price.Value) / overround;
                }
            }

            return output;
        }
    }
}
