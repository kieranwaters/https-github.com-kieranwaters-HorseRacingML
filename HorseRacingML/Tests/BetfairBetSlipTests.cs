using System.Collections.Generic;
using HorseRacingML.Models;
using HorseRacingML.Services;
using Xunit;

namespace HorseRacingML.Tests
{
    public class BetfairBetSlipTests
    {
        [Fact]
        public void CalculateAffordableBackStake_DefaultsToOnePoundAndCapsAtBalance()
        {
            Assert.Equal(1.00m, BettingMath.CalculateAffordableBackStake(100m));
            Assert.Equal(1.00m, BettingMath.CalculateAffordableBackStake(1.00m));
            Assert.Equal(0.50m, BettingMath.CalculateAffordableBackStake(0.509m));
            Assert.Equal(0.99m, BettingMath.CalculateAffordableBackStake(0.999m));
            Assert.Equal(0m, BettingMath.CalculateAffordableBackStake(0m));
            Assert.Equal(0m, BettingMath.CalculateAffordableBackStake(-10m));
        }

        [Fact]
        public void CalculateAffordableLayStake_DefaultsToOnePoundAndCapsLiabilityAtBalance()
        {
            Assert.Equal(1.00m, BettingMath.CalculateAffordableLayStake(100m, 4.00m));
            Assert.Equal(0.50m, BettingMath.CalculateAffordableLayStake(1.50m, 4.00m));
            Assert.Equal(0.25m, BettingMath.CalculateAffordableLayStake(0.50m, 3.00m));
            Assert.Equal(0m, BettingMath.CalculateAffordableLayStake(100m, 1.00m));
            Assert.Equal(0m, BettingMath.CalculateAffordableLayStake(0m, 2.00m));
        }

        [Fact]
        public void SelectDefaultBackRunner_PrefersRecommendedBackRunner()
        {
            var race = new RaceDayReport
            {
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "AI Favourite",
                        AiProbability = 0.60,
                        MarketDecimalOdds = 1.80m,
                        Differential = 0.10
                    },
                    new()
                    {
                        HorseName = "Value Pick",
                        AiProbability = 0.20,
                        MarketDecimalOdds = 7.00m,
                        Differential = 0.22,
                        IsRecommended = true,
                        BetSide = SimulatorBetSide.Back
                    }
                }
            };

            var selected = BetfairBetSlipPlanner.SelectDefaultBackRunner(race);
            Assert.NotNull(selected);
            Assert.Equal("Value Pick", selected!.HorseName);
        }

        [Fact]
        public void SelectDefaultBackRunner_FallsBackToHighestAiProbabilityWhenNoBackRecommendation()
        {
            var race = new RaceDayReport
            {
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Lay Pick",
                        AiProbability = 0.15,
                        MarketDecimalOdds = 8.00m,
                        IsRecommended = true,
                        BetSide = SimulatorBetSide.Lay
                    },
                    new()
                    {
                        HorseName = "AI Favourite",
                        AiProbability = 0.55,
                        MarketDecimalOdds = 1.90m
                    },
                    new()
                    {
                        HorseName = "Second Favourite",
                        AiProbability = 0.25,
                        MarketDecimalOdds = 4.00m
                    }
                }
            };

            var selected = BetfairBetSlipPlanner.SelectDefaultBackRunner(race);
            Assert.NotNull(selected);
            Assert.Equal("AI Favourite", selected!.HorseName);
        }

        [Fact]
        public void SelectDefaultBackRunner_ReturnsNullForEmptyRace()
        {
            Assert.Null(BetfairBetSlipPlanner.SelectDefaultBackRunner(new RaceDayReport()));
            Assert.Null(BetfairBetSlipPlanner.SelectDefaultBackRunner(null));
        }

        [Fact]
        public void CalculateRequiredBackOdds_UsesMinEdgeCommissionAndBetfairTicks()
        {
            var runner = new RunnerDayReport
            {
                HorseName = "Test Horse",
                AiProbability = 0.40
            };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var filter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Back,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MinEdgePercent = 10m,
                MinOdds = 1.01m,
                MaxOdds = 9.99m,
                CommissionPercent = 2m,
                PriceSlippagePercent = 0m
            };

            var required = BetfairBetSlipPlanner.CalculateRequiredBackOdds(race, runner, filter);

            // 10% edge at 40% probability needs effective odds >= 2.75; after 2%
            // commission that is 2.7857..., rounded up to the 2.80 Betfair tick.
            Assert.Equal(2.80m, required);
            var effective = BettingMath.CalculateEffectiveDecimalOdds(required!.Value, 0.02m);
            Assert.True(0.40d * (double)effective - 1d >= 0.10d);
        }

        [Fact]
        public void CalculateRequiredBackOdds_RespectsMinOddsFloor()
        {
            var runner = new RunnerDayReport { HorseName = "Test Horse", AiProbability = 0.50 };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var filter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Back,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MinEdgePercent = 10m,
                MinOdds = 3.00m,
                MaxOdds = 10m,
                CommissionPercent = 2m
            };

            Assert.Equal(3.00m, BetfairBetSlipPlanner.CalculateRequiredBackOdds(race, runner, filter));
        }

        [Fact]
        public void CalculateRequiredBackOdds_AccountsForSlippage()
        {
            var runner = new RunnerDayReport { HorseName = "Test Horse", AiProbability = 0.50 };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var filter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Back,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MinEdgePercent = 0m,
                MinOdds = 1.01m,
                CommissionPercent = 5m,
                PriceSlippagePercent = 10m
            };

            var required = BetfairBetSlipPlanner.CalculateRequiredBackOdds(race, runner, filter);
            Assert.Equal(2.18m, required);
            var selected = BettingMath.ApplyPriceSlippage(required!.Value, 0.10m, SimulatorBetSide.Back);
            var effective = BettingMath.CalculateEffectiveDecimalOdds(selected, 0.05m);
            Assert.True(0.50d * (double)effective - 1d >= 0d);
        }

        [Fact]
        public void CalculateRequiredBackOdds_ReturnsNullWhenMaxOddsCannotReachMinEdge()
        {
            var runner = new RunnerDayReport { HorseName = "Test Horse", AiProbability = 0.40 };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var filter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Back,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MinEdgePercent = 10m,
                MinOdds = 1.01m,
                MaxOdds = 2.50m,
                CommissionPercent = 2m
            };

            Assert.Null(BetfairBetSlipPlanner.CalculateRequiredBackOdds(race, runner, filter));
        }

        [Fact]
        public void CalculateRequiredBackOdds_WorksEvenWhenFilterEvaluatesLaySide()
        {
            var runner = new RunnerDayReport { HorseName = "Test Horse", AiProbability = 0.40 };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var layFilter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Lay,
                PriceSource = SimulatorPriceSource.BetfairSp
            };
            var probabilityFilter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Back,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MinAiProbabilityPercent = 50m
            };

            Assert.Equal(2.58m, BetfairBetSlipPlanner.CalculateRequiredBackOdds(race, runner, layFilter));
            Assert.Null(BetfairBetSlipPlanner.CalculateRequiredBackOdds(race, runner, probabilityFilter));
        }

        [Fact]
        public void CalculateRequiredBackOdds_DoesNotDependOnLivePriceSource()
        {
            var runner = new RunnerDayReport { HorseName = "Test Horse", AiProbability = 0.40 };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var filter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Back,
                PriceSource = SimulatorPriceSource.StartingPrice,
                MinEdgePercent = 10m,
                MinOdds = 1.01m,
                MaxOdds = 9.99m,
                CommissionPercent = 2m
            };

            Assert.Equal(2.80m, BetfairBetSlipPlanner.CalculateRequiredBackOdds(race, runner, filter));
        }

        [Fact]
        public void CalculateRequiredLayOdds_ReturnsMaximumQualifyingLayPriceRoundedDown()
        {
            var runner = new RunnerDayReport { HorseName = "Test Horse", AiProbability = 0.20 };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var filter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Lay,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MinEdgePercent = 5m,
                MinOdds = 1.01m,
                MaxOdds = 9.99m,
                CommissionPercent = 2m
            };

            var required = BetfairBetSlipPlanner.CalculateRequiredLayOdds(race, runner, filter);

            Assert.Equal(4.10m, required);
            var effective = BettingMath.CalculateEffectiveLayDecimalOdds(required!.Value, 0.02m);
            Assert.True(0.80d * (double)effective - 1d >= 0.05d);
        }

        [Fact]
        public void CalculateRequiredLayOdds_RespectsMaxOddsAndReturnsNullWhenNoPriceFits()
        {
            var runner = new RunnerDayReport { HorseName = "Test Horse", AiProbability = 0.20 };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var cappedFilter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Lay,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MinEdgePercent = 5m,
                MinOdds = 1.01m,
                MaxOdds = 4.00m,
                CommissionPercent = 2m
            };
            var impossibleFilter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Lay,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MinEdgePercent = 5m,
                MinOdds = 5.00m,
                MaxOdds = 9.99m,
                CommissionPercent = 2m
            };

            Assert.Equal(4.00m, BetfairBetSlipPlanner.CalculateRequiredLayOdds(race, runner, cappedFilter));
            Assert.Null(BetfairBetSlipPlanner.CalculateRequiredLayOdds(race, runner, impossibleFilter));
        }

        [Fact]
        public void CalculateRequiredLayOdds_PortfolioUsesOuterLaySideAndLegThresholds()
        {
            var runner = new RunnerDayReport
            {
                HorseName = "Tribe",
                AiProbability = 0.5318,
                MarketDecimalOdds = 1.74m,
                LayDecimalOdds = 1.77m
            };
            var race = new RaceDayReport
            {
                RaceType = "Flat",
                Surface = "Turf",
                Going = "Good",
                DistanceYards = 1760,
                Runners = new List<RunnerDayReport> { runner }
            };
            var portfolio = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Lay,
                PriceSource = SimulatorPriceSource.StartingPrice,
                CommissionPercent = 2m,
                PriceSlippagePercent = 0m,
                MinOdds = 1.01m,
                MaxOdds = 5m,
                PortfolioFilters = new List<SimulatorFilterRequest>
                {
                    new()
                    {
                        BetSide = SimulatorBetSide.Back,
                        RaceType = "Flat",
                        Surface = "Turf",
                        Going = "Good",
                        MinDistanceYards = 1600,
                        MinEdgePercent = 20m,
                        MinOdds = 1.01m,
                        MaxOdds = 5m
                    },
                    new()
                    {
                        BetSide = SimulatorBetSide.Back,
                        RaceType = "Any",
                        Surface = "Any",
                        Going = "Any",
                        MinDistanceYards = 1600,
                        MinEdgePercent = 0m,
                        MinOdds = 1.01m,
                        MaxOdds = 5m
                    }
                }
            };

            var required = BetfairBetSlipPlanner.CalculateRequiredLayOdds(race, runner, portfolio);

            Assert.Equal(1.86m, required);
        }

        [Fact]
        public async System.Threading.Tasks.Task PrepareBetSlip_RejectsEmptySelectionListBeforeTouchingBrowser()
        {
            using var service = new HorseRacingML.Scraping.BetfairNavigationService(
                new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
            var result = await service.PrepareBetSlipAsync(new BetfairBetSlipPreparation
            {
                MarketUrl = "https://www.betfair.com/exchange/plus/horse-racing/test",
                BetSide = SimulatorBetSide.Back
            });

            Assert.False(result.Success);
            Assert.Contains("No selections", result.Message);
        }

        [Fact]
        public void CalculateRequiredLayOdds_WorksEvenWhenFilterEvaluatesBackSide()
        {
            var runner = new RunnerDayReport { HorseName = "Test Horse", AiProbability = 0.20 };
            var race = new RaceDayReport { Runners = new List<RunnerDayReport> { runner } };
            var backFilter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Back,
                PriceSource = SimulatorPriceSource.BetfairSp
            };
            var probabilityFilter = new SimulatorFilterRequest
            {
                BetSide = SimulatorBetSide.Lay,
                PriceSource = SimulatorPriceSource.BetfairSp,
                MaxAiProbabilityPercent = 10m
            };

            Assert.Equal(4.70m, BetfairBetSlipPlanner.CalculateRequiredLayOdds(race, runner, backFilter));
            Assert.Null(BetfairBetSlipPlanner.CalculateRequiredLayOdds(race, runner, probabilityFilter));
        }
    }
}
