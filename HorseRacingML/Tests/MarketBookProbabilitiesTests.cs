using System;
using System.Collections.Generic;
using HorseRacingML.ML;
using Xunit;

namespace HorseRacingML.Tests
{
    public class MarketBookProbabilitiesTests
    {
        [Fact]
        public void FromDecimalPrices_NormalisesBookAndIgnoresMissingPrices()
        {
            var probabilities = MarketBookProbabilities.FromDecimalPrices(
                new decimal?[] { 2m, 4m, null, 0m, 1m });

            Assert.Equal(5, probabilities.Length);
            Assert.Equal(2d / 3d, probabilities[0], 8);
            Assert.Equal(1d / 3d, probabilities[1], 8);
            Assert.Equal(0d, probabilities[2]);
            Assert.Equal(0d, probabilities[3]);
            Assert.Equal(0d, probabilities[4]);
            Assert.Equal(1d, probabilities[0] + probabilities[1], 8);
        }

        [Fact]
        public void FromDecimalPrices_ReturnsZerosWhenNoUsablePrices()
        {
            var probabilities = MarketBookProbabilities.FromDecimalPrices(
                new decimal?[] { null, 1m, 0.5m });

            Assert.Equal(3, probabilities.Length);
            Assert.All(probabilities, value => Assert.Equal(0d, value));
            Assert.Empty(MarketBookProbabilities.FromDecimalPrices(Array.Empty<decimal?>()));
        }
    }
}
