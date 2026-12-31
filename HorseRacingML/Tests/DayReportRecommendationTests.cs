using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HorseRacingML.Models;
using HorseRacingML.Services;
using Xunit;

namespace HorseRacingML.Tests
{
    public class DayReportRecommendationTests
    {
        [Fact]
        public void Apply_MarksRacesThatPassedFilterAndUsesSuppliedBankroll()
        {
            var passedRace = new RaceDayReport
            {
                MarketId = "1.100",
                RaceTitle = "15:00 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 16),
                OffTime = new TimeSpan(15, 0, 0),
                RaceType = "Flat",
                Surface = "Allweather",
                Class = 4,
                DistanceYards = 1540,
                DistanceText = "7f",
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        ClothNumber = 1,
                        HorseName = "Passes Filter",
                        JockeyName = "J. Rider",
                        MarketDecimalOdds = 3.0m,
                        AiProbability = 0.50,
                        AiDecimalOdds = 2.0m
                    },
                    new()
                    {
                        ClothNumber = 2,
                        HorseName = "Other Runner",
                        JockeyName = "A. Rider",
                        MarketDecimalOdds = 4.0m,
                        AiProbability = 0.25,
                        AiDecimalOdds = 4.0m
                    }
                }
            };
            var failedRace = new RaceDayReport
            {
                MarketId = "1.200",
                RaceTitle = "15:30 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 16),
                OffTime = new TimeSpan(15, 30, 0),
                RaceType = "Hurdle",
                Surface = "Turf",
                Class = 4,
                DistanceYards = 1540,
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        ClothNumber = 1,
                        HorseName = "Fails Filter",
                        JockeyName = "J. Rider",
                        MarketDecimalOdds = 3.0m,
                        AiProbability = 0.50,
                        AiDecimalOdds = 2.0m
                    }
                }
            };
            var model = new DayReportViewModel
            {
                Bankroll = 250m,
                Races = new List<RaceDayReport> { passedRace, failedRace }
            };

            DayReportRecommendationService.Apply(model, filter: null);

            Assert.Equal(250m, model.Bankroll);
            Assert.Equal(250m, model.RecommendationFilter.StartingBankroll);
            Assert.Equal(2, model.RecommendationRacesConsidered);
            Assert.Equal(1, model.RecommendationRacesPassedFilter);
            Assert.Equal(1, model.RecommendationRacesWithCandidate);
            Assert.Equal(1, model.RecommendationRacesWithBet);
            Assert.True(passedRace.PassedRaceFilter);
            Assert.False(failedRace.PassedRaceFilter);
            Assert.True(passedRace.Runners[0].IsRecommended);
            Assert.Equal(61.22m, passedRace.Runners[0].RecommendedStake);
        }

        [Fact]
        public void Apply_RejectsOutOfRangeProbabilitiesWithoutThrowing()
        {
            var race = new RaceDayReport
            {
                MarketId = "1.300",
                RaceTitle = "15:00 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 16),
                OffTime = new TimeSpan(15, 0, 0),
                RaceType = "Flat",
                Surface = "Allweather",
                Class = 4,
                DistanceYards = 1540,
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Too High",
                        MarketDecimalOdds = 3m,
                        AiProbability = 1.2,
                        AiDecimalOdds = 0.8333m
                    },
                    new()
                    {
                        HorseName = "NaN",
                        MarketDecimalOdds = 4m,
                        AiProbability = double.NaN
                    },
                    new()
                    {
                        HorseName = "Value",
                        MarketDecimalOdds = 3m,
                        AiProbability = 0.5,
                        AiDecimalOdds = 2m
                    },
                    new()
                    {
                        HorseName = "Other",
                        MarketDecimalOdds = 5m,
                        AiProbability = 0.25,
                        AiDecimalOdds = 4m
                    }
                }
            };
            var model = new DayReportViewModel
            {
                Bankroll = 200m,
                Races = new List<RaceDayReport> { race }
            };

            DayReportRecommendationService.Apply(model, filter: null);

            Assert.Null(race.Runners[0].AiProbability);
            Assert.Null(race.Runners[0].AiDecimalOdds);
            Assert.Null(race.Runners[0].Edge);
            Assert.Null(race.Runners[0].Differential);
            Assert.False(race.Runners[0].IsRecommended);
            Assert.Null(race.Runners[1].AiProbability);
            Assert.Null(race.Runners[1].Edge);
            Assert.True(race.Runners[2].IsRecommended);
            Assert.NotNull(race.Runners[2].Edge);
            Assert.Single(model.Recommendations);
            Assert.Equal("Value", model.Recommendations[0].HorseName);
        }

        [Fact]
        public void Apply_ClearsStaleMarketMetricsWhenCommissionMakesEffectiveOddsInvalid()
        {
            var race = new RaceDayReport
            {
                MarketId = "1.400",
                RaceTitle = "15:00 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 16),
                OffTime = new TimeSpan(15, 0, 0),
                RaceType = "Flat",
                Surface = "Allweather",
                Class = 4,
                DistanceYards = 1540,
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Value",
                        MarketDecimalOdds = 3m,
                        AiProbability = 0.5,
                        AiDecimalOdds = 2m
                    },
                    new()
                    {
                        HorseName = "Other",
                        MarketDecimalOdds = 4m,
                        AiProbability = 0.25,
                        AiDecimalOdds = 4m
                    }
                }
            };
            var model = new DayReportViewModel
            {
                Bankroll = 200m,
                Races = new List<RaceDayReport> { race }
            };
            var filter = DayReportRecommendationService.CreateRequestedFilter(200m);
            DayReportRecommendationService.Apply(model, filter);
            Assert.NotNull(race.Runners[0].EffectiveMarketDecimalOdds);
            Assert.NotNull(race.Runners[0].MarketProbability);
            Assert.NotNull(race.Runners[0].Differential);
            Assert.NotEmpty(model.Recommendations);

            filter.CommissionPercent = 100m;
            DayReportRecommendationService.Apply(model, filter);

            Assert.Empty(model.Recommendations);
            Assert.All(race.Runners, runner =>
            {
                Assert.Null(runner.EffectiveMarketDecimalOdds);
                Assert.Null(runner.CommissionRate);
                Assert.Null(runner.MarketProbability);
                Assert.Null(runner.Differential);
                Assert.Null(runner.Edge);
                Assert.Null(runner.KellyFraction);
                Assert.Null(runner.SuggestedStake);
            });
        }

        [Fact]
        public void CreateRequestedFilter_UsesBetfairBankrollWhenPositive()
        {
            Assert.Equal(425.75m, DayReportRecommendationService.CreateRequestedFilter(425.75m).StartingBankroll);
            Assert.Equal(
                DayReportRecommendationService.DefaultStartingBankroll,
                DayReportRecommendationService.CreateRequestedFilter(0m).StartingBankroll);
        }

        [Fact]
        public void Apply_LayUsesDerivedLayOddsAndReportsLiabilityAndLayStake()
        {
            var race = new RaceDayReport
            {
                MarketId = "1.500",
                RaceTitle = "15:00 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 16),
                OffTime = new TimeSpan(15, 0, 0),
                RaceType = "Flat",
                Surface = "Allweather",
                Class = 4,
                DistanceYards = 1540,
                DistanceText = "7f",
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Lay Value",
                        MarketDecimalOdds = 5.0m,
                        AiProbability = 0.15,
                        AiDecimalOdds = 6.67m
                    },
                    new()
                    {
                        HorseName = "Other Runner",
                        MarketDecimalOdds = 1.25m,
                        AiProbability = 0.85,
                        AiDecimalOdds = 1.18m
                    }
                }
            };
            var model = new DayReportViewModel
            {
                Bankroll = 100m,
                Races = new List<RaceDayReport> { race }
            };
            var filter = DayReportRecommendationService.CreateRequestedFilter(100m);
            filter.BetSide = SimulatorBetSide.Lay;
            filter.CommissionPercent = 0m;
            filter.MinEdgePercent = 0m;
            filter.MinProbabilitySpread = 0m;
            filter.StakeMode = SimulatorStakeMode.Flat;
            filter.FlatStake = 10m;

            DayReportRecommendationService.Apply(model, filter);

            var recommendation = Assert.Single(model.Recommendations);
            Assert.Equal(SimulatorBetSide.Lay, recommendation.BetSide);
            Assert.Equal("Lay Value", recommendation.HorseName);
            Assert.Equal(5.0m, recommendation.DecimalOdds);
            Assert.Equal(1.25m, recommendation.EffectiveDecimalOdds, 6);
            Assert.Equal(10m, recommendation.Stake);
            Assert.Equal(2.5m, recommendation.ExchangeStake);
            Assert.Equal(0.0625d, recommendation.Edge, 6);
            Assert.Equal(0.05d, recommendation.Differential, 6);
            Assert.Equal(0.15d, recommendation.AiProbability, 6);
            Assert.Equal(0.2d, recommendation.MarketProbability, 6);

            var runner = race.Runners[0];
            Assert.True(runner.IsRecommended);
            Assert.Equal(5.0m, runner.LayDecimalOddsUsed);
            Assert.Equal(10m, runner.RecommendedStake);
            Assert.Equal(2.5m, runner.RecommendedExchangeStake);
            Assert.Equal(1.25m, runner.EffectiveMarketDecimalOdds!.Value, 6);
            Assert.Equal(0.2d, runner.MarketProbability!.Value, 6);
            Assert.Equal(0.05d, runner.Differential!.Value, 6);
            Assert.Equal(0.0625d, runner.Edge!.Value, 6);
            Assert.False(race.Runners[1].IsRecommended);
        }

        [Fact]
        public void Apply_LayPrefersCapturedLiveLayPriceWhenAvailable()
        {
            var race = new RaceDayReport
            {
                MarketId = "1.600",
                RaceTitle = "15:00 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 16),
                OffTime = new TimeSpan(15, 0, 0),
                RaceType = "Flat",
                Surface = "Allweather",
                Class = 4,
                DistanceYards = 1540,
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Live Lay",
                        MarketDecimalOdds = 5.0m,
                        LayDecimalOdds = 5.5m,
                        AiProbability = 0.15,
                        AiDecimalOdds = 6.67m
                    },
                    new()
                    {
                        HorseName = "Other Runner",
                        MarketDecimalOdds = 1.25m,
                        LayDecimalOdds = 1.3m,
                        AiProbability = 0.85,
                        AiDecimalOdds = 1.18m
                    }
                }
            };
            var model = new DayReportViewModel
            {
                Bankroll = 100m,
                Races = new List<RaceDayReport> { race }
            };
            var filter = DayReportRecommendationService.CreateRequestedFilter(100m);
            filter.BetSide = SimulatorBetSide.Lay;
            filter.CommissionPercent = 0m;
            filter.MinEdgePercent = 0m;
            filter.MinProbabilitySpread = 0m;
            filter.StakeMode = SimulatorStakeMode.Flat;
            filter.FlatStake = 10m;

            DayReportRecommendationService.Apply(model, filter);

            var recommendation = Assert.Single(model.Recommendations);
            Assert.Equal(5.5m, recommendation.DecimalOdds);
            Assert.Equal(5.5m, race.Runners[0].LayDecimalOddsUsed);
            Assert.Equal(1m + 1m / 4.5m, recommendation.EffectiveDecimalOdds, 6);
            Assert.Equal(10m / 4.5m, recommendation.ExchangeStake, 2);
        }

        [Fact]
        public void CreateCombinedPortfolio_FlattensNestedFiltersAndClearsDateWindow()
        {
            var baseline = DayReportRecommendationService.CreateRequestedFilter(250m);
            baseline.SnapshotKey = "snapshot-1";
            baseline.FromDate = new DateTime(2026, 1, 1);
            baseline.ToDate = new DateTime(2026, 2, 1);
            var flatLeg = DayReportRecommendationService.CreateRequestedFilter(100m);
            flatLeg.RaceType = "Flat";
            flatLeg.MinEdgePercent = 5m;
            var hurdleLeg = DayReportRecommendationService.CreateRequestedFilter(100m);
            hurdleLeg.RaceType = "Hurdle";
            hurdleLeg.MinEdgePercent = 8m;
            var nestedPortfolio = DayReportRecommendationService.CreateRequestedFilter(100m);
            nestedPortfolio.PortfolioFilters = new List<SimulatorFilterRequest> { hurdleLeg };

            var combined = DayReportRecommendationService.CreateCombinedPortfolio(
                baseline,
                new[] { flatLeg, nestedPortfolio },
                startingBankroll: 300m);

            Assert.True(combined.HasPortfolio);
            Assert.Equal(2, combined.PortfolioFilters.Count);
            Assert.Equal("Flat", combined.PortfolioFilters[0].RaceType);
            Assert.Equal(5m, combined.PortfolioFilters[0].MinEdgePercent);
            Assert.Equal("Hurdle", combined.PortfolioFilters[1].RaceType);
            Assert.Equal(8m, combined.PortfolioFilters[1].MinEdgePercent);
            Assert.All(combined.PortfolioFilters, leg => Assert.False(leg.HasPortfolio));
            Assert.Null(combined.FromDate);
            Assert.Null(combined.ToDate);
            Assert.Equal(0m, combined.ConfirmPercent);
            Assert.Equal(0, combined.BootstrapSamples);
            Assert.Equal(1, combined.Page);
            Assert.Equal(300m, combined.StartingBankroll);
            Assert.Equal("snapshot-1", combined.SnapshotKey);
        }

        [Fact]
        public void Apply_PortfolioUnionBetsInAnyMatchingLegAndDeduplicatesSharedSelections()
        {
            var flatLeg = CreatePortfolioTestLeg("Flat", "Allweather");
            var hurdleLeg = CreatePortfolioTestLeg("Hurdle", "Turf");
            var rootFilter = DayReportRecommendationService.CreateRequestedFilter(100m);
            rootFilter.Surface = "Any";
            rootFilter.MaxRunners = null;
            rootFilter.MinDistanceYards = null;
            rootFilter.MaxDistanceYards = null;
            rootFilter.CommissionPercent = 0m;
            rootFilter.StakeMode = SimulatorStakeMode.Flat;
            rootFilter.FlatStake = 10m;
            // Top-level value thresholds must not be used in portfolio mode;
            // only each leg's own thresholds apply.
            rootFilter.MinEdgePercent = 99m;
            rootFilter.MinProbabilitySpread = 0.99m;
            rootFilter.PortfolioFilters = new List<SimulatorFilterRequest> { flatLeg, hurdleLeg };

            var flatRace = CreatePortfolioTestRace(
                "1.700", "Flat", "Allweather", new DateTime(2026, 12, 16), "Value Flat");
            var hurdleRace = CreatePortfolioTestRace(
                "1.701", "Hurdle", "Turf", new DateTime(2026, 12, 16), "Value Hurdle");
            var sharedRace = CreatePortfolioTestRace(
                "1.702", "Flat", "Allweather", new DateTime(2026, 12, 16), "Shared Value");
            var model = new DayReportViewModel
            {
                Bankroll = 100m,
                Races = new List<RaceDayReport> { flatRace, hurdleRace, sharedRace }
            };

            DayReportRecommendationService.Apply(model, rootFilter);

            Assert.All(
                new[] { flatRace, hurdleRace, sharedRace },
                race => Assert.True(race.PassedRaceFilter));
            Assert.Equal(3, model.RecommendationRacesPassedFilter);
            Assert.Equal(3, model.RecommendationRacesWithBet);
            Assert.Equal(3, model.Recommendations.Count);
            Assert.Contains(model.Recommendations, r => r.HorseName == "Value Flat");
            Assert.Contains(model.Recommendations, r => r.HorseName == "Value Hurdle");
            Assert.Equal(1, model.Recommendations.Count(r => r.HorseName == "Shared Value"));
            Assert.Equal(1, sharedRace.Runners.Count(r => r.IsRecommended));
            Assert.All(model.Recommendations, r => Assert.Equal(10m, r.Stake));
        }

        [Fact]
        public void PassesPreFilter_PortfolioPassesWhenAnyLegRaceConditionsMatch()
        {
            var race = CreatePortfolioTestRace(
                "1.703", "Hurdle", "Turf", new DateTime(2026, 12, 16), "Value Hurdle");
            var flatLeg = CreatePortfolioTestLeg("Flat", "Allweather");
            var hurdleLeg = CreatePortfolioTestLeg("Hurdle", "Turf");
            var portfolio = DayReportRecommendationService.CreateCombinedPortfolio(
                DayReportRecommendationService.CreateRequestedFilter(100m),
                new[] { flatLeg, hurdleLeg });

            Assert.True(DayReportRecommendationService.PassesPreFilter(race, 2, portfolio));

            portfolio.PortfolioFilters = new List<SimulatorFilterRequest> { flatLeg };
            Assert.False(DayReportRecommendationService.PassesPreFilter(race, 2, portfolio));

            portfolio.FromDate = new DateTime(2026, 12, 17);
            portfolio.PortfolioFilters = new List<SimulatorFilterRequest> { hurdleLeg };
            Assert.False(DayReportRecommendationService.PassesPreFilter(race, 2, portfolio));
        }

        [Fact]
        public void PortfolioFilter_JsonRoundTripPreservesCombinedLegs()
        {
            var flatLeg = CreatePortfolioTestLeg("Flat", "Allweather");
            flatLeg.Courses = new List<string> { "Kempton", "Wolverhampton" };
            flatLeg.MaxOdds = 9.5m;
            var hurdleLeg = CreatePortfolioTestLeg("Hurdle", "Turf");
            hurdleLeg.MinDistanceYards = 3200;
            var combined = DayReportRecommendationService.CreateCombinedPortfolio(
                DayReportRecommendationService.CreateRequestedFilter(250m),
                new[] { flatLeg, hurdleLeg });

            var json = JsonSerializer.Serialize(combined);
            var loaded = JsonSerializer.Deserialize<SimulatorFilterRequest>(json);

            Assert.NotNull(loaded);
            Assert.True(loaded!.HasPortfolio);
            Assert.Equal(2, loaded.PortfolioFilters.Count);
            Assert.Equal("Flat", loaded.PortfolioFilters[0].RaceType);
            Assert.Equal(new[] { "Kempton", "Wolverhampton" }, loaded.PortfolioFilters[0].Courses);
            Assert.Equal(9.5m, loaded.PortfolioFilters[0].MaxOdds);
            Assert.Equal("Hurdle", loaded.PortfolioFilters[1].RaceType);
            Assert.Equal((short?)3200, loaded.PortfolioFilters[1].MinDistanceYards);
        }

        [Fact]
        public void CreateRequestedFilter_MatchesTheDefaultDayReportFilter()
        {
            var filter = DayReportRecommendationService.CreateRequestedFilter();

            Assert.Equal("Any", filter.RaceType);
            Assert.Equal("Allweather", filter.Surface);
            Assert.Equal("Any", filter.Going);
            Assert.Equal("Any", filter.AgeRestriction);
            Assert.Null(filter.MinRunners);
            Assert.Equal(16, filter.MaxRunners);
            Assert.Null(filter.ClassMin);
            Assert.Null(filter.ClassMax);
            Assert.Equal((short?)800, filter.MinDistanceYards);
            Assert.Equal((short?)1700, filter.MaxDistanceYards);
            Assert.Equal(10m, filter.MinEdgePercent);
            Assert.Null(filter.MaxEdgePercent);
            Assert.Equal(1.01m, filter.MinOdds);
            Assert.Equal(9.99m, filter.MaxOdds);
            Assert.Equal(0m, filter.MinAiProbabilityPercent);
            Assert.Null(filter.MaxAiProbabilityPercent);
            Assert.Equal(0.01m, filter.MinProbabilitySpread);
            Assert.Equal(2m, filter.CommissionPercent);
            Assert.Equal(SimulatorPriceSource.BetfairSp, filter.PriceSource);
            Assert.Equal(SimulatorBetSide.Both, filter.BetSide);
            Assert.Equal(0m, filter.PriceSlippagePercent);
            Assert.Equal(SimulatorSelectionStrategy.HighestEdge, filter.SelectionStrategy);
            Assert.Equal(1, filter.BetsPerRace);
            Assert.Equal(1000m, filter.StartingBankroll);
            Assert.Equal(SimulatorStakeMode.Kelly, filter.StakeMode);
            Assert.Equal(100m, filter.MaxKellyPercent);
            Assert.Equal(1m, filter.KellyMultiplier);
            Assert.Equal(1m, filter.FlatStake);
            Assert.Equal(1m, filter.BankrollPercent);
            Assert.Equal(100m, filter.MaxStakePercent);
            Assert.Null(filter.MaxStakeAmount);
            Assert.Equal(0m, filter.MinStake);
            Assert.Equal(100m, filter.MaxDailyStakePercent);
            Assert.Equal(100m, filter.MaxDailyLossPercent);
            Assert.Equal(1m, filter.ConfirmPercent);
            Assert.Equal(1000, filter.BootstrapSamples);
            Assert.Equal(100, filter.PageSize);
        }

        [Fact]
        public void Apply_BothUsesBackAndLayRecommendationsByDefault()
        {
            var backRace = new RaceDayReport
            {
                MarketId = "1.710",
                RaceTitle = "15:00 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 27),
                OffTime = new TimeSpan(15, 0, 0),
                RaceType = "Flat",
                Surface = "Allweather",
                Class = 4,
                DistanceYards = 1540,
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Back Value",
                        MarketDecimalOdds = 2.0m,
                        AiProbability = 0.70,
                        AiDecimalOdds = 1.43m
                    },
                    new()
                    {
                        HorseName = "Back Other",
                        MarketDecimalOdds = 4.0m,
                        AiProbability = 0.25,
                        AiDecimalOdds = 4.0m
                    }
                }
            };
            var layRace = new RaceDayReport
            {
                MarketId = "1.711",
                RaceTitle = "15:30 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 27),
                OffTime = new TimeSpan(15, 30, 0),
                RaceType = "Flat",
                Surface = "Allweather",
                Class = 4,
                DistanceYards = 1540,
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Lay Value",
                        MarketDecimalOdds = 5.0m,
                        AiProbability = 0.15,
                        AiDecimalOdds = 6.67m
                    },
                    new()
                    {
                        HorseName = "Lay Other",
                        MarketDecimalOdds = 1.25m,
                        AiProbability = 0.80,
                        AiDecimalOdds = 1.25m
                    }
                }
            };
            var model = new DayReportViewModel
            {
                Bankroll = 100m,
                Races = new List<RaceDayReport> { backRace, layRace }
            };
            var filter = DayReportRecommendationService.CreateRequestedFilter(100m);
            Assert.Equal(SimulatorBetSide.Both, filter.BetSide);
            filter.CommissionPercent = 0m;
            filter.MinEdgePercent = 0m;
            filter.MinProbabilitySpread = 0m;
            filter.StakeMode = SimulatorStakeMode.Flat;
            filter.FlatStake = 10m;

            DayReportRecommendationService.Apply(model, filter);

            Assert.Equal(2, model.Recommendations.Count);
            var back = Assert.Single(model.Recommendations, r => r.HorseName == "Back Value");
            Assert.Equal(SimulatorBetSide.Back, back.BetSide);
            Assert.Equal(10m, back.Stake);
            Assert.Equal(10m, back.ExchangeStake);
            Assert.Equal(SimulatorBetSide.Back, backRace.Runners[0].BetSide);

            var lay = Assert.Single(model.Recommendations, r => r.HorseName == "Lay Value");
            Assert.Equal(SimulatorBetSide.Lay, lay.BetSide);
            Assert.Equal(10m, lay.Stake);
            Assert.Equal(2.5m, lay.ExchangeStake);
            Assert.Equal(10m, layRace.Runners[0].RecommendedStake);
            Assert.Equal(2.5m, layRace.Runners[0].RecommendedExchangeStake);
            Assert.Equal(SimulatorBetSide.Lay, layRace.Runners[0].BetSide);
        }

        private static SimulatorFilterRequest CreatePortfolioTestLeg(string raceType, string surface)
        {
            var leg = DayReportRecommendationService.CreateRequestedFilter(100m);
            leg.RaceType = raceType;
            leg.Surface = surface;
            leg.MaxRunners = null;
            leg.MinDistanceYards = null;
            leg.MaxDistanceYards = null;
            leg.CommissionPercent = 0m;
            leg.PriceSource = SimulatorPriceSource.BetfairSp;
            leg.MinEdgePercent = 10m;
            leg.MaxEdgePercent = null;
            leg.MinOdds = 1.01m;
            leg.MaxOdds = null;
            leg.MinAiProbabilityPercent = 0m;
            leg.MaxAiProbabilityPercent = null;
            leg.MinProbabilitySpread = 0.01m;
            return leg;
        }

        private static RaceDayReport CreatePortfolioTestRace(
            string marketId,
            string raceType,
            string surface,
            DateTime date,
            string valueHorseName)
        {
            return new RaceDayReport
            {
                MarketId = marketId,
                RaceTitle = $"15:00 {marketId}",
                VenueName = "Kempton",
                RaceDate = date,
                OffTime = new TimeSpan(15, 0, 0),
                RaceType = raceType,
                Surface = surface,
                Class = 4,
                DistanceYards = 1540,
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = valueHorseName,
                        MarketDecimalOdds = 3.0m,
                        AiProbability = 0.50,
                        AiDecimalOdds = 2.0m
                    },
                    new()
                    {
                        HorseName = "Other Runner",
                        MarketDecimalOdds = 4.0m,
                        AiProbability = 0.25,
                        AiDecimalOdds = 4.0m
                    }
                }
            };
        }
    }
}
