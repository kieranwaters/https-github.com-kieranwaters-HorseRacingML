using System;
using System.Collections.Generic;
using HorseRacingML.ML;
using Xunit;

namespace HorseRacingML.Tests
{
    public class PriceMovementFeaturesTests
    {
        [Fact]
        public void AddFeatures_ComputesOpeningToAnchorMovementAndFieldRelativeValues()
        {
            var rows = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["BetfairPreOffHigh"] = 2.0m,
                    ["BetfairPreOffLow"] = 1.4m
                },
                new()
                {
                    ["BetfairPreOffHigh"] = 6.0m,
                    ["BetfairPreOffLow"] = 4.0m
                }
            };

            PriceMovementFeatures.AddFeatures(
                rows,
                decisionPrices: new[] { 1.5f, 5.0f },
                decisionProbabilities: new[] { 0.6f, 0.4f },
                marketRanks: new[] { 2, 1 },
                openingPrices: new[] { 2.0f, 4.0f },
                openingRankRelative: new[] { 0.5f, 1.0f },
                openingUsable: true,
                marketSourceCode: MarketPriceBookSelector.SourceAnchor);

            double expectedMove0 = Math.Log(2.0 / 1.5);
            double expectedMove1 = Math.Log(4.0 / 5.0);
            double expectedMean = (expectedMove0 + expectedMove1) / 2d;
            double openingOverround = 1d / 2d + 1d / 4d;

            Assert.Equal(expectedMove0, Convert.ToDouble(rows[0]["MarketMoveOpeningToAnchorLog"]), 6);
            Assert.Equal(expectedMove1, Convert.ToDouble(rows[1]["MarketMoveOpeningToAnchorLog"]), 6);
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketMovePriceMissing"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketMoveProbDeltaMissing"]));

            Assert.Equal(
                (0.6d - (1d / 2d) / openingOverround),
                Convert.ToDouble(rows[0]["MarketMoveOpeningToAnchorProbDelta"]), 6);
            Assert.Equal(
                (0.4d - (1d / 4d) / openingOverround),
                Convert.ToDouble(rows[1]["MarketMoveOpeningToAnchorProbDelta"]), 6);

            Assert.Equal(0.5f, Convert.ToSingle(rows[0]["MarketMoveOpeningToAnchorRankRelative"]));
            Assert.Equal(1.0f, Convert.ToSingle(rows[1]["MarketMoveOpeningToAnchorRankRelative"]));
            Assert.Equal(expectedMove0 - expectedMean,
                Convert.ToDouble(rows[0]["MarketMoveOpeningToAnchorMinusFieldMean"]), 6);
            Assert.Equal(expectedMean,
                Convert.ToDouble(rows[0]["MarketMoveOpeningToAnchorFieldMean"]), 6);

            Assert.Equal(-0.5f, Convert.ToSingle(rows[0]["MarketMoveOpeningToAnchorRankChange"]), 6);
            Assert.Equal(0.5f, Convert.ToSingle(rows[1]["MarketMoveOpeningToAnchorRankChange"]), 6);
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketMoveRankChangeMissing"]));

            double expectedPosition0 = (1.5 - 1.4) / (2.0 - 1.4);
            double expectedPosition1 = (5.0 - 4.0) / (6.0 - 4.0);
            double expectedPositionMean = (expectedPosition0 + expectedPosition1) / 2d;
            Assert.Equal(expectedPosition0,
                Convert.ToDouble(rows[0]["MarketMoveBfPositionInRange"]), 6);
            Assert.Equal(Math.Log(2.0 / 1.4),
                Convert.ToDouble(rows[0]["MarketMoveBfRangeLog"]), 6);
            Assert.Equal(Math.Log(1.5 / Math.Sqrt(1.4 * 2.0)),
                Convert.ToDouble(rows[0]["MarketMoveBfAnchorVsMidLog"]), 6);
            Assert.Equal(expectedPosition0 - expectedPositionMean,
                Convert.ToDouble(rows[0]["MarketMoveBfPositionMinusFieldMean"]), 6);
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketMoveBfMissing"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketMoveT60Missing"]));
        }

        [Fact]
        public void AddFeatures_ComputesT60T30T15PricePathMovement()
        {
            var rows = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["BetfairLastTradedT60"] = 2.5m,
                    ["BetfairLastTradedT30"] = 2.2m,
                    ["BetfairLastTradedT15"] = 1.8m
                },
                new()
                {
                    ["BetfairLastTradedT60"] = 4.0m,
                    ["BetfairLastTradedT30"] = 4.5m,
                    ["BetfairLastTradedT15"] = 5.0m
                }
            };

            PriceMovementFeatures.AddFeatures(
                rows,
                decisionPrices: new[] { 1.5f, 5.0f },
                decisionProbabilities: new[] { 0.6f, 0.4f },
                marketRanks: new[] { 1, 2 },
                openingPrices: new[] { 2.0f, 4.0f },
                openingRankRelative: new[] { 0.5f, 1.0f },
                openingUsable: true,
                marketSourceCode: MarketPriceBookSelector.SourceAnchor);

            double expectedT60 = Math.Log(2.5 / 1.5);
            double expectedT30 = Math.Log(2.2 / 1.5);
            double expectedT15 = Math.Log(1.8 / 1.5);
            Assert.Equal(expectedT60, Convert.ToDouble(rows[0]["MarketMoveT60ToDecisionLog"]), 6);
            Assert.Equal(expectedT30, Convert.ToDouble(rows[0]["MarketMoveT30ToDecisionLog"]), 6);
            Assert.Equal(expectedT15, Convert.ToDouble(rows[0]["MarketMoveT15ToDecisionLog"]), 6);
            Assert.Equal(Math.Log(2.5 / 2.2),
                Convert.ToDouble(rows[0]["MarketMoveT60ToT30Log"]), 6);
            Assert.Equal(Math.Log(2.2 / 1.8),
                Convert.ToDouble(rows[0]["MarketMoveT30ToT15Log"]), 6);
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketMoveT60Missing"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketMoveT30Missing"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketMoveT15Missing"]));

            double expectedT60Row1 = Math.Log(4.0 / 5.0);
            double meanT60 = (expectedT60 + expectedT60Row1) / 2d;
            Assert.Equal(0.5f, Convert.ToSingle(rows[0]["MarketMoveT60ToDecisionRankRelative"]));
            Assert.Equal(1.0f, Convert.ToSingle(rows[1]["MarketMoveT60ToDecisionRankRelative"]));
            Assert.Equal(expectedT60 - meanT60,
                Convert.ToDouble(rows[0]["MarketMoveT60ToDecisionMinusFieldMean"]), 6);
        }

        [Fact]
        public void AddFeatures_MarksAnchorMovementMissingForOpeningFallback()
        {
            var rows = new List<Dictionary<string, object?>>
            {
                new()
                {
                    ["BetfairPreOffHigh"] = 3.0m,
                    ["BetfairPreOffLow"] = 2.0m
                },
                new()
                {
                    ["BetfairPreOffHigh"] = 4.0m,
                    ["BetfairPreOffLow"] = 3.0m
                }
            };

            PriceMovementFeatures.AddFeatures(
                rows,
                decisionPrices: new[] { 2.0f, 3.0f },
                decisionProbabilities: new[] { 0.6f, 0.4f },
                marketRanks: new[] { 1, 2 },
                openingPrices: new[] { 2.0f, 3.0f },
                openingRankRelative: new[] { 0.5f, 1.0f },
                openingUsable: true,
                marketSourceCode: MarketPriceBookSelector.SourceOpening);

            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketMovePriceMissing"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketMoveProbDeltaMissing"]));
            Assert.Equal(0f, Convert.ToSingle(rows[0]["MarketMoveOpeningToAnchorLog"]));
            Assert.Equal(0.5f, Convert.ToSingle(rows[0]["MarketMoveBfPositionInRange"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketMoveBfMissing"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketMoveT60Missing"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketMoveT30Missing"]));
            Assert.Equal(1f, Convert.ToSingle(rows[0]["MarketMoveT15Missing"]));
        }
    }
}
