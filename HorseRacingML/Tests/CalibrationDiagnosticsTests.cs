using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.ML;
using Xunit;

namespace HorseRacingML.Tests
{
    public class CalibrationDiagnosticsTests
    {
        private static CalibrationEvaluator.Observation Observation(
            int raceId,
            double[] model,
            double[] market,
            double[] startingPrice,
            double[] labels,
            int sourceCode)
        {
            return new CalibrationEvaluator.Observation
            {
                RaceId = raceId,
                RaceDate = new DateTime(2025, 1, raceId),
                ModelProbabilities = model,
                MarketProbabilities = market,
                StartingPriceProbabilities = startingPrice,
                Labels = labels,
                MarketRanks = Enumerable.Range(1, model.Length).ToArray(),
                MarketSourceCode = sourceCode,
                MarketAnchorCoverage = sourceCode == 1 ? 1d : 0d
            };
        }

        [Fact]
        public void BuildMarketSourceBreakdown_SplitsAnchoredAndOpeningFallback()
        {
            var observations = new List<CalibrationEvaluator.Observation>
            {
                Observation(
                    1,
                    new[] { 0.6, 0.4 },
                    new[] { 0.5, 0.5 },
                    new[] { 0.4, 0.6 },
                    new[] { 1d, 0d },
                    sourceCode: 1),
                Observation(
                    2,
                    new[] { 0.2, 0.8 },
                    new[] { 0.3, 0.7 },
                    new[] { 0.3, 0.7 },
                    new[] { 0d, 1d },
                    sourceCode: 1),
                Observation(
                    3,
                    new[] { 0.3, 0.7 },
                    new[] { 0.6, 0.4 },
                    new[] { 0.5, 0.5 },
                    new[] { 0d, 1d },
                    sourceCode: 3)
            };

            var breakdown = CalibrationEvaluator.BuildMarketSourceBreakdown(observations);

            Assert.Equal(2, breakdown.Count);
            Assert.Equal("Anchor", breakdown[0].Source);
            Assert.Equal(2, breakdown[0].Races);
            Assert.Equal("OpeningFallback", breakdown[1].Source);
            Assert.Equal(1, breakdown[1].Races);

            double expectedAnchorModel = (-Math.Log(0.6) - Math.Log(0.8)) / 2d;
            double expectedAnchorMarket = (-Math.Log(0.5) - Math.Log(0.7)) / 2d;
            double expectedAnchorSp = (-Math.Log(0.4) - Math.Log(0.7)) / 2d;
            Assert.Equal(expectedAnchorModel, breakdown[0].Model!.RaceLogLoss, 6);
            Assert.Equal(expectedAnchorMarket, breakdown[0].Market!.RaceLogLoss, 6);
            Assert.Equal(expectedAnchorSp, breakdown[0].StartingPrice!.RaceLogLoss, 6);
            Assert.NotNull(breakdown[0].InformationVsMarket);
            Assert.NotNull(breakdown[0].InformationVsStartingPrice);
            Assert.True(breakdown[0].InformationVsStartingPrice!.DeltaR2 > 0d);

            Assert.Equal(-Math.Log(0.7), breakdown[1].Model!.RaceLogLoss, 6);
            Assert.Equal(-Math.Log(0.4), breakdown[1].Market!.RaceLogLoss, 6);
            Assert.Equal(-Math.Log(0.5), breakdown[1].StartingPrice!.RaceLogLoss, 6);
        }

        [Fact]
        public void EvaluateStartingPrice_AndInformation_HandleWholeWindow()
        {
            var observations = new List<CalibrationEvaluator.Observation>
            {
                Observation(
                    1,
                    new[] { 0.6, 0.4 },
                    new[] { 0.5, 0.5 },
                    new[] { 0.4, 0.6 },
                    new[] { 1d, 0d },
                    sourceCode: 1),
                Observation(
                    2,
                    new[] { 0.3, 0.7 },
                    new[] { 0.6, 0.4 },
                    new[] { 0.5, 0.5 },
                    new[] { 0d, 1d },
                    sourceCode: 3)
            };

            var sp = CalibrationEvaluator.EvaluateStartingPrice(observations);
            Assert.NotNull(sp);
            Assert.Equal((-Math.Log(0.4) - Math.Log(0.5)) / 2d, sp!.RaceLogLoss, 6);
            Assert.Equal(2, sp.RaceCount);

            var information = CalibrationEvaluator.EvaluateInformationVersusStartingPrice(observations);
            Assert.NotNull(information);
            Assert.Equal(2, information!.RaceCount);
            Assert.NotNull(information.MarketPseudoR2);
            Assert.True(information.DeltaR2.HasValue);

            // Model beats SP on race 1 (0.6 vs 0.4) and loses on race 2
            // (0.7 vs 0.5); the paired delta must be finite and signed.
            Assert.True(double.IsFinite(information.DeltaR2!.Value));
        }

        [Fact]
        public void ClosingLineDiagnostics_DetectsModelResidualAlignedWithSpMove()
        {
            var observations = new List<CalibrationEvaluator.Observation>
            {
                Observation(
                    1,
                    new[] { 0.6, 0.4 },
                    new[] { 0.5, 0.5 },
                    new[] { 0.7, 0.3 },
                    new[] { 1d, 0d },
                    sourceCode: 1),
                Observation(
                    2,
                    new[] { 0.3, 0.7 },
                    new[] { 0.5, 0.5 },
                    new[] { 0.3, 0.7 },
                    new[] { 0d, 1d },
                    sourceCode: 1)
            };

            var diagnostics = CalibrationEvaluator.BuildClosingLineDiagnostics(observations);

            Assert.Equal(2, diagnostics.Races);
            Assert.Equal(4, diagnostics.Runners);
            Assert.True(diagnostics.ResidualVsSpMoveCorrelation > 0.9);
            Assert.True(diagnostics.ModelTopPickAverageSpMoveLogOdds > 0d);
            Assert.Equal(1d, diagnostics.ModelTopPickPositiveMoveRate, 6);
        }

        [Fact]
        public void BuildMarketSourceBreakdown_SkipsClosingLineWhenSpIncomplete()
        {
            var observations = new List<CalibrationEvaluator.Observation>
            {
                Observation(
                    1,
                    new[] { 0.6, 0.4 },
                    new[] { 0.5, 0.5 },
                    new[] { 0.5, 0d },
                    new[] { 1d, 0d },
                    sourceCode: 1)
            };

            var diagnostics = CalibrationEvaluator.BuildClosingLineDiagnostics(observations);

            Assert.Equal(0, diagnostics.Races);
            Assert.Equal(0, diagnostics.Runners);
            Assert.Equal(0d, diagnostics.ResidualVsSpMoveCorrelation);
        }

        [Fact]
        public void StartingPriceMetrics_AreNullWhenNoBookExists()
        {
            var observations = new List<CalibrationEvaluator.Observation>
            {
                Observation(
                    1,
                    new[] { 0.6, 0.4 },
                    new[] { 0.5, 0.5 },
                    new[] { 0d, 0d },
                    new[] { 1d, 0d },
                    sourceCode: -1)
            };

            Assert.Null(CalibrationEvaluator.EvaluateStartingPrice(observations));
            Assert.Null(CalibrationEvaluator.EvaluateInformationVersusStartingPrice(observations));
            var breakdown = CalibrationEvaluator.BuildMarketSourceBreakdown(observations);
            Assert.Single(breakdown);
            Assert.Equal("Unknown", breakdown[0].Source);
            Assert.Null(breakdown[0].StartingPrice);
            Assert.Null(breakdown[0].InformationVsStartingPrice);
        }
    }
}
