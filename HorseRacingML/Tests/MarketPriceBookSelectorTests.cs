using System;
using HorseRacingML.ML;
using Xunit;

namespace HorseRacingML.Tests
{
    public class MarketPriceBookSelectorTests
    {
        [Fact]
        public void Select_UsesCompleteAnchorBook()
        {
            var anchor = new[] { 2f, 4f };
            var live = new[] { 1.9f, 4.1f };
            var opening = new[] { 2.5f, 4.5f };

            var selection = MarketPriceBookSelector.Select(anchor, live, opening, completePartialAnchor: true);

            Assert.Equal(MarketPriceBookSelector.SourceAnchor, selection.SourceCode);
            Assert.False(selection.CompletedPartialAnchor);
            Assert.Equal(anchor, selection.Prices);
            Assert.Equal(2, selection.AnchorPricedRunners);
        }

        [Fact]
        public void Select_UsesCompleteLiveQuoteBeforeOpeningFallback()
        {
            var anchor = new[] { 2f, 0f };
            var live = new[] { 1.9f, 4.1f };
            var opening = new[] { 2.5f, 4.5f };

            var selection = MarketPriceBookSelector.Select(anchor, live, opening, completePartialAnchor: true);

            Assert.Equal(MarketPriceBookSelector.SourceLive, selection.SourceCode);
            Assert.Equal(live, selection.Prices);
        }

        [Fact]
        public void Select_CompletesPartialAnchorBookUsingOpeningImpliedMissingRunners()
        {
            // Anchor-priced runners imply conditional probabilities 2/3 and 1/3
            // over an anchor overround of 0.75. Missing runners take their
            // opening-implied full-field probabilities; the remaining mass is
            // allocated to the observed anchor runners in proportion.
            var anchor = new[] { 2f, 4f, 0f, 0f };
            var live = new[] { 0f, 0f, 0f, 0f };
            var opening = new[] { 3f, 5f, 2f, 4f };

            var selection = MarketPriceBookSelector.Select(anchor, live, opening, completePartialAnchor: true);

            Assert.Equal(MarketPriceBookSelector.SourceAnchor, selection.SourceCode);
            Assert.True(selection.CompletedPartialAnchor);
            Assert.Equal(4, selection.Prices.Length);
            Assert.All(selection.Prices, price => Assert.True(price > 1f && float.IsFinite(price)));

            double overround = 0d;
            foreach (float price in selection.Prices)
            {
                overround += 1d / price;
            }

            Assert.Equal(0.75d, overround, 6);
            var probabilities = new double[4];
            for (int i = 0; i < 4; i++)
            {
                probabilities[i] = (1d / selection.Prices[i]) / overround;
            }

            double openingOverround = 1d / 3d + 1d / 5d + 1d / 2d + 1d / 4d;
            double missingMass = (1d / 2d) / openingOverround + (1d / 4d) / openingOverround;
            Assert.Equal((2d / 3d) * (1d - missingMass), probabilities[0], 6);
            Assert.Equal((1d / 3d) * (1d - missingMass), probabilities[1], 6);
            Assert.Equal((1d / 2d) / openingOverround, probabilities[2], 6);
            Assert.Equal((1d / 4d) / openingOverround, probabilities[3], 6);
            Assert.Equal(1d, probabilities[0] + probabilities[1] + probabilities[2] + probabilities[3], 6);
        }

        [Fact]
        public void Select_FallsBackToOpeningWhenCompletionDisabledOrAnchorTooSparse()
        {
            var anchor = new[] { 2f, 4f, 0f, 0f };
            var live = new[] { 0f, 0f, 0f, 0f };
            var opening = new[] { 3f, 5f, 2f, 4f };

            var disabled = MarketPriceBookSelector.Select(anchor, live, opening, completePartialAnchor: false);
            Assert.Equal(MarketPriceBookSelector.SourceOpening, disabled.SourceCode);
            Assert.False(disabled.CompletedPartialAnchor);
            Assert.Equal(opening, disabled.Prices);

            var oneAnchor = new[] { 2f, 0f, 0f, 0f };
            var tooSparse = MarketPriceBookSelector.Select(oneAnchor, live, opening, completePartialAnchor: true);
            Assert.Equal(MarketPriceBookSelector.SourceOpening, tooSparse.SourceCode);
            Assert.False(tooSparse.CompletedPartialAnchor);
        }
    }
}
