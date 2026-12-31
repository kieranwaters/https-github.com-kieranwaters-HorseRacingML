using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Linq;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class BettingSimulatorTests
    {
        [Fact]
        public void FiltersByRaceTypeAndFieldSize()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true), (0.5, 2.0m, false)),
                CreateRace(2, "Hurdle", 5, "2024-01-02", (0.7, 4.0m, true), (0.3, 2.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                RaceType = "Flat",
                MinRunners = 6,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            var bet = Assert.Single(result.Bets);
            Assert.Equal(1, bet.RaceId);
            Assert.Equal("Flat", bet.RaceType);
            Assert.Equal(8, bet.RunnerCount);
        }

        [Fact]
        public void MinimumEdgeExcludesLowValueRaces()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true), (0.5, 2.0m, false)),
                CreateRace(2, "Hurdle", 5, "2024-01-02", (0.7, 4.0m, true), (0.3, 2.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 55m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            var bet = Assert.Single(result.Bets);
            Assert.Equal(2, bet.RaceId);
            Assert.True(bet.Edge > 1.0d);
            Assert.Equal(1.8d, bet.Edge, 6);
        }

        [Fact]
        public void FlatStakesProduceTheExpectedBankrollAndDrawdown()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 2.0m, true)),
                CreateRace(2, "Flat", 8, "2024-01-02", (0.5, 2.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            Assert.Equal(2, result.BetCount);
            Assert.Equal(1, result.WinCount);
            Assert.Equal(1, result.LossCount);
            Assert.Equal(20m, result.TotalStaked);
            Assert.Equal(100m, result.EndingBankroll);
            Assert.Equal(0m, result.Profit);
            Assert.Equal(0m, result.Roi);
            Assert.Equal(10m, result.MaxDrawdown);
            Assert.Equal(1, result.LongestWinStreak);
            Assert.Equal(1, result.LongestLosingStreak);
            Assert.Equal(1m, result.ProfitFactor);
        }

        [Fact]
        public void SelectsOnlyTheHighestEdgeRunnerInEachRace()
        {
            var snapshot = BuildSnapshot(
                CreateRace(
                    1,
                    "Flat",
                    8,
                    "2024-01-01",
                    (0.4, 4.0m, true),
                    (0.6, 2.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            var bet = Assert.Single(result.Bets);
            Assert.Equal("Horse 1", bet.HorseName);
            Assert.Equal(0.4d, bet.AiProbability, 6);
        }

        [Fact]
        public void FiltersByOddsAndAiProbability()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true)),
                CreateRace(2, "Flat", 8, "2024-01-02", (0.5, 8.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                MaxOdds = 5m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            var bet = Assert.Single(result.Bets);
            Assert.Equal(1, bet.RaceId);
            Assert.True(bet.DecimalOdds <= 5m);
        }

        [Fact]
        public void CommissionReducesProfit()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 2.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 10m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = -100m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            var bet = Assert.Single(result.Bets);
            Assert.Equal(1.9m, bet.EffectiveDecimalOdds, 6);
            Assert.Equal(9m, bet.Profit);
            Assert.Equal(109m, result.EndingBankroll);
        }

        [Fact]
        public void KellyIsCappedByMaxKellyAndBankroll()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.9, 5.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Kelly,
                MaxKellyPercent = 10m
            });

            var bet = Assert.Single(result.Bets);
            Assert.InRange(bet.Stake, 0m, 10m);
            Assert.True(bet.Stake <= 100m);
        }

        [Fact]
        public void KellyMultiplierScalesStakeBeforeTheHardCap()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.9, 5.0m, true)));

            SimulatorFilterRequest Filter(decimal multiplier) => new()
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Kelly,
                MaxKellyPercent = 100m,
                KellyMultiplier = multiplier
            };

            var fullKelly = BettingSimulationEngine.Simulate(snapshot, Filter(1m));
            var quarterKelly = BettingSimulationEngine.Simulate(snapshot, Filter(0.25m));

            // Full Kelly for p=0.9 at 5.0 decimal odds is 0.875 of bankroll.
            Assert.Equal(87.5m, fullKelly.Bets[0].Stake);
            Assert.Equal(21.87m, quarterKelly.Bets[0].Stake);
        }

        [Fact]
        public void BootstrapResamplesMeetingsRatherThanIndividualRaces()
        {
            // Two meetings: both bets at meeting A win, both at meeting B lose.
            // Resampling meetings gives P(profit > 0) ~= P(AA) = 0.25; treating
            // the four races as independent would give 5/16 = 0.3125.
            var dayA = new DateTime(2024, 1, 1);
            var dayB = new DateTime(2024, 1, 2);
            var snapshot = BuildSnapshot(
                CreateRaceDetailed(1, dayA, "Flat", 8, null, null, null, null, (0.5, 2.0m, true)),
                CreateRaceDetailed(2, dayA, "Flat", 8, null, null, null, null, (0.5, 2.0m, true)),
                CreateRaceDetailed(3, dayB, "Flat", 8, null, null, null, null, (0.5, 2.0m, false)),
                CreateRaceDetailed(4, dayB, "Flat", 8, null, null, null, null, (0.5, 2.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = -100m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                BootstrapSamples = 4000,
                BootstrapSeed = 7
            });

            Assert.Equal(4, result.BetCount);
            Assert.InRange(result.ProbabilityOfProfit, 0.22, 0.28);
            Assert.True(result.RoiConfidenceLow <= result.RoiConfidenceHigh);
        }

        [Fact]
        public void BankrollPercentStakeUsesCurrentBankroll()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true)),
                CreateRace(2, "Flat", 8, "2024-01-02", (0.5, 3.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.BankrollPercent,
                BankrollPercent = 10m
            });

            Assert.Equal(2, result.BetCount);
            Assert.Equal(10m, result.Bets[0].Stake);
            Assert.Equal(12m, result.Bets[1].Stake);
        }

        [Fact]
        public void UndatedRacesAreBetAfterDatedRaces()
        {
            var snapshot = BuildSnapshot(
                CreateRaceDetailed(1, new DateTime(2024, 1, 1), "Flat", 8, null, null, null, null, (0.5, 2.0m, true)),
                CreateRaceDetailed(2, null, "Flat", 8, null, null, null, null, (0.5, 2.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            Assert.Equal(2, result.BetCount);
            Assert.Equal(1, result.Bets[0].RaceId);
            Assert.Equal(2, result.Bets[1].RaceId);
            Assert.Null(result.Bets[1].RaceDate);
        }

        [Fact]
        public void BetfairPriceSourceIsUsedWhenAvailable()
        {
            var snapshot = BuildSnapshot(
                CreateRaceDetailed(1, new DateTime(2024, 1, 1), "Flat", 8, 4.0m, null, null, null, (0.4, 2.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = -100m,
                PriceSource = SimulatorPriceSource.BetfairSp,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            var bet = Assert.Single(result.Bets);
            Assert.Equal(4.0m, bet.DecimalOdds);
            Assert.Equal(30m, bet.Profit);
        }

        [Fact]
        public void PriceSlippageIsAppliedBeforeSettlement()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 2.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = -100m,
                PriceSlippagePercent = 10m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            var bet = Assert.Single(result.Bets);
            Assert.Equal(1.9m, bet.DecimalOdds, 6);
            Assert.Equal(9m, bet.Profit);
        }

        [Fact]
        public void MaxStakeAmountCapsTheStake()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.9, 5.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 1_000m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Kelly,
                MaxKellyPercent = 100m,
                MaxStakeAmount = 2m
            });

            var bet = Assert.Single(result.Bets);
            Assert.Equal(2m, bet.Stake);
        }

        [Fact]
        public void MinStakeSkipsTinyBets()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.9, 5.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 1m,
                MinStake = 10m
            });

            Assert.Empty(result.Bets);
        }

        [Fact]
        public void DailyLossLimitStopsFurtherBetsOnTheSameDay()
        {
            var date = new DateTime(2024, 1, 1);
            var snapshot = BuildSnapshot(
                CreateRaceDetailed(1, date, "Flat", 8, null, null, null, null, (0.5, 2.0m, false)),
                CreateRaceDetailed(2, date, "Flat", 8, null, null, null, null, (0.5, 2.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                MaxDailyLossPercent = 5m
            });

            Assert.Single(result.Bets);
            Assert.Equal(1, result.Bets[0].RaceId);
        }

        [Fact]
        public void DailyStakeLimitCapsTheDay()
        {
            var date = new DateTime(2024, 1, 1);
            var snapshot = BuildSnapshot(
                CreateRaceDetailed(1, date, "Flat", 8, null, null, null, null, (0.5, 2.0m, true)),
                CreateRaceDetailed(2, date, "Flat", 8, null, null, null, null, (0.5, 2.0m, true)),
                CreateRaceDetailed(3, date, "Flat", 8, null, null, null, null, (0.5, 2.0m, true)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                MaxDailyStakePercent = 15m
            });

            Assert.Equal(2, result.BetCount);
            Assert.Equal(15m, result.TotalStaked);
        }

        [Fact]
        public void BootstrapStatisticsAreBoundedAndDeterministic()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true), (0.5, 2.0m, false)),
                CreateRace(2, "Flat", 8, "2024-01-02", (0.6, 3.0m, false), (0.4, 2.0m, false)),
                CreateRace(3, "Flat", 8, "2024-01-03", (0.7, 3.0m, true), (0.3, 2.0m, false)));

            var filter = new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                BootstrapSamples = 250,
                BootstrapSeed = 7
            };

            var first = BettingSimulationEngine.Simulate(snapshot, filter);
            var second = BettingSimulationEngine.Simulate(snapshot, filter);

            Assert.Equal(250, first.BootstrapSamples);
            Assert.InRange(first.ProbabilityOfProfit, 0d, 1d);
            Assert.True(first.RoiConfidenceLow <= first.RoiConfidenceHigh);
            Assert.Equal(first.RoiConfidenceLow, second.RoiConfidenceLow, 10);
            Assert.Equal(first.ProbabilityOfProfit, second.ProbabilityOfProfit, 10);
        }

        [Fact]
        public void ExpectedProfitAndWinsMatchProbabilities()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true), (0.5, 2.0m, false)),
                CreateRace(2, "Flat", 8, "2024-01-02", (0.4, 4.0m, true), (0.6, 2.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            Assert.Equal(2, result.BetCount);
            // Race 1: 0.5 * 3.0 - 1 = 0.5 edge; Race 2: 0.4 * 4.0 - 1 = 0.6 edge.
            Assert.Equal(11m, result.ExpectedProfit, 6);
            Assert.Equal(0.9d, result.ExpectedWins, 6);
            Assert.Equal(2, result.WinCount);
        }

        [Fact]
        public void SelectionStrategiesCanChooseDifferentRunners()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.7, 2.0m, true), (0.5, 3.0m, false)));

            var edge = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = -100m,
                SelectionStrategy = SimulatorSelectionStrategy.HighestEdge,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });
            var shortest = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = -100m,
                SelectionStrategy = SimulatorSelectionStrategy.ShortestPrice,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            Assert.Equal("Horse 2", Assert.Single(edge.Bets).HorseName);
            Assert.Equal("Horse 1", Assert.Single(shortest.Bets).HorseName);
        }

        [Fact]
        public void TopPickAndFavouriteStrategiesRespectValueFilters()
        {
            // Horse 1 is the highest-probability and shortest-priced runner,
            // but its 40% edge is below the 45% cut-off. Horse 2 has a 50% edge.
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.7, 2.0m, true), (0.5, 3.0m, false)));

            var filter = new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 45m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            };

            var topPickFilter = filter.Clone();
            topPickFilter.SelectionStrategy = SimulatorSelectionStrategy.ModelTopPick;
            var topPick = BettingSimulationEngine.Simulate(snapshot, topPickFilter);

            var favouriteFilter = filter.Clone();
            favouriteFilter.SelectionStrategy = SimulatorSelectionStrategy.MarketFavourite;
            var favourite = BettingSimulationEngine.Simulate(snapshot, favouriteFilter);

            Assert.Equal("Horse 2", Assert.Single(topPick.Bets).HorseName);
            Assert.Equal("Horse 2", Assert.Single(favourite.Bets).HorseName);
        }

        [Fact]
        public void AnalyticsBaselinesRemainUnfiltered()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.7, 2.0m, true), (0.5, 3.0m, false)));

            var filter = new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 80m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            };

            var baselines = SimulatorAnalytics.BuildBaselines(snapshot, filter);

            var topPick = Assert.Single(
                baselines,
                row => row.Name.Contains("top pick", StringComparison.OrdinalIgnoreCase));
            var favourite = Assert.Single(
                baselines,
                row => row.Name.Contains("favourite", StringComparison.OrdinalIgnoreCase));

            Assert.Equal(1, topPick.Bets);
            Assert.Equal(1, favourite.Bets);
        }

        [Fact]
        public void MultipleBetsPerRaceAreSupported()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true), (0.4, 4.0m, false), (0.3, 5.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = -100m,
                BetsPerRace = 2,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            Assert.Equal(2, result.BetCount);
        }

        [Fact]
        public void DefaultMinimumEdgeExcludesZeroExpectedValueBets()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 2.0m, true), (0.3, 3.0m, false)));

            var result = BettingSimulationEngine.Simulate(snapshot, new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m
            });

            Assert.Empty(result.Bets);
            Assert.Equal(0, result.RacesWithCandidate);
            Assert.Equal(0, result.RacesWithStake);
        }

        [Fact]
        public void CrossFieldValidationRejectsInvertedRanges()
        {
            var filter = new SimulatorFilterRequest
            {
                MinRunners = 10,
                MaxRunners = 5,
                MinOdds = 5m,
                MaxOdds = 2m,
                MinEdgePercent = 10m,
                MaxEdgePercent = 1m,
                FromDate = new DateTime(2024, 2, 1),
                ToDate = new DateTime(2024, 1, 1)
            };

            var results = new List<ValidationResult>();
            var valid = Validator.TryValidateObject(
                filter,
                new ValidationContext(filter),
                results,
                validateAllProperties: true);

            Assert.False(valid);
            Assert.Contains(results, result => result.ErrorMessage!.Contains("runners", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(results, result => result.ErrorMessage!.Contains("odds", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(results, result => result.ErrorMessage!.Contains("edge", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(results, result => result.ErrorMessage!.Contains("from date", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void EmptyCourseSelectionIncludesEveryCourse()
        {
            var ascot = CreateRace(
                1,
                "Flat",
                8,
                "2024-01-01",
                (0.5, 3.0m, true),
                (0.3, 2.0m, false));
            var chester = CreateRace(
                2,
                "Flat",
                8,
                "2024-01-02",
                (0.5, 3.0m, true),
                (0.3, 2.0m, false));
            ascot[0].CourseName = "Ascot";
            chester[0].CourseName = "Chester";

            var result = BettingSimulationEngine.Simulate(
                BuildSnapshot(ascot, chester),
                new SimulatorFilterRequest
                {
                    StartingBankroll = 100m,
                    CommissionPercent = 0m,
                    MinProbabilitySpread = 0m,
                    MinEdgePercent = 0m,
                    StakeMode = SimulatorStakeMode.Flat,
                    FlatStake = 10m,
                    Courses = new List<string>()
                });

            Assert.Equal(2, result.BetCount);
        }

        [Fact]
        public void AnalyticsBuildComparisonBaselinesAndWalkForward()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true), (0.5, 2.0m, false)),
                CreateRace(2, "Flat", 8, "2024-01-10", (0.6, 3.0m, false), (0.4, 2.0m, false)),
                CreateRace(3, "Flat", 8, "2024-01-20", (0.7, 3.0m, true), (0.3, 2.0m, false)),
                CreateRace(4, "Flat", 8, "2024-01-30", (0.5, 3.0m, true), (0.5, 2.0m, false)));

            var filter = new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                ConfirmPercent = 30m
            };

            var comparison = SimulatorAnalytics.BuildComparison(snapshot, filter);
            Assert.NotNull(comparison);
            Assert.Contains(comparison.Tune.BetCount, new[] { 1, 2, 3 });
            Assert.NotNull(comparison.Confirm);

            var baselines = SimulatorAnalytics.BuildBaselines(snapshot, filter);
            Assert.Equal(3, baselines.Count);
            Assert.Contains(baselines, row => row.Name.Contains("favourite", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(baselines, row => row.Name.Contains("top pick", StringComparison.OrdinalIgnoreCase));

            var walkForward = SimulatorAnalytics.BuildWalkForward(snapshot, filter);
            Assert.Equal(4, walkForward.Count);
            Assert.All(walkForward, period => Assert.NotNull(period.Label));
        }

        [Fact]
        public void SnapshotBuilderNormalisesProbabilitiesAndCapturesPrices()
        {
            var examples = new List<HyperparameterTrainer.RunnerExample>
            {
                new(
                    1,
                    new float[] { 0.1f },
                    0f,
                    1,
                    "Horse 1",
                    2.0m,
                    betfairSp: 4.0m,
                    betfairLastTradedPrice: 3.5m),
                new(
                    1,
                    new float[] { 0.2f },
                    1f,
                    2,
                    "Horse 2",
                    5.0m,
                    betfairSp: 6.0m,
                    betfairLastTradedPrice: 5.5m)
            };
            var result = new HyperparameterTrainer.TrainingResult
            {
                ValidationPredictions = new[] { 0.25f, 0.75f },
                ValidationLabels = new[] { 0f, 1f },
                ValidationRaceIds = new[] { 1, 1 },
                ValidationExamples = examples
            };
            var summaries = new Dictionary<int, RaceSummary>
            {
                [1] = new RaceSummary
                {
                    RaceId = 1,
                    RaceDate = new DateTime(2024, 1, 1),
                    Title = "Flat Race",
                    CourseName = "Test",
                    Surface = "Turf",
                    Going = "Good",
                    RunnerCount = 2
                }
            };

            var snapshot = SimulatorSnapshotBuilder.Build(
                result,
                new[] { 0.25f, 0.75f },
                summaries,
                new MLParameter { Objective = "RaceSoftmax", ModelHash = "abc", TestEndDate = new DateTime(2024, 1, 1) },
                new DateTime(2024, 1, 1),
                new DateTime(2024, 1, 31),
                1,
                10,
                1,
                "test");

            Assert.Single(snapshot.Races);
            Assert.Equal(2, snapshot.Runners.Count);
            Assert.Equal(1d, snapshot.Runners.Sum(row => row.Probability), 6);
            Assert.Equal(4.0m, snapshot.Runners[0].BetfairSp);
            Assert.Equal(3.5m, snapshot.Runners[0].BetfairLastTradedPrice);
            Assert.True(snapshot.Summary.HasBetfairPrices);
            Assert.Equal(2, snapshot.Summary.PricedRunnerCount);
            Assert.Equal(new DateTime(2024, 1, 1), snapshot.Summary.FirstRaceDate);
            Assert.Equal("abc", snapshot.Summary.ModelHash);
            Assert.Null(snapshot.Summary.PredictionsModelHash);
            Assert.Null(snapshot.Summary.CalibrationModelHash);
        }

        [Fact]
        public void CalibrationPatcherRefusesCrossModelSnapshots()
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "horseracing-simulator-tests",
                Guid.NewGuid().ToString("N"));
            try
            {
                var configuration = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Training:SimulatorSnapshotDirectory"] = directory
                    })
                    .Build();
                var snapshot = BuildSnapshot(
                    CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true)));
                snapshot.Summary.ValidationStart = new DateTime(2024, 1, 1);
                snapshot.Summary.ValidationEnd = new DateTime(2024, 1, 31);
                snapshot.Summary.ModelHash = "model-a";
                snapshot.Summary.PredictionsModelHash = "model-a";
                snapshot.Summary.Source = "test";

                var store = new BettingSimulatorStore(configuration);
                store.Set(snapshot);

                var model = new TrainedModel
                {
                    FieldCalibration = new List<FieldCalibrationBucket>
                    {
                        new() { MaxFieldSize = 8, Intercept = 0d, Slope = 1d },
                        new() { MaxFieldSize = int.MaxValue, Intercept = 0.1d, Slope = 1.05d }
                    }
                };
                var parameter = new MLParameter
                {
                    ModelHash = "model-b",
                    ModelArtifact = "model-b.json"
                };

                var exception = Assert.Throws<InvalidOperationException>(
                    () => SimulatorCalibrationPatcher.Apply(store, parameter, model));
                Assert.Contains("Rebuild the snapshot", exception.Message);
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        }

        [Fact]
        public void StorePersistsAndReloadsSnapshots()
        {
            var directory = Path.Combine(
                Path.GetTempPath(),
                "horseracing-simulator-tests",
                Guid.NewGuid().ToString("N"));
            try
            {
                var configuration = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Training:SimulatorSnapshotDirectory"] = directory
                    })
                    .Build();
                var snapshot = BuildSnapshot(
                    CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true)));
                snapshot.Summary.ValidationStart = new DateTime(2024, 1, 1);
                snapshot.Summary.ValidationEnd = new DateTime(2024, 1, 31);
                snapshot.Summary.ModelHash = "abcdef1234567890";
                snapshot.Summary.Source = "test";
                snapshot.Races = new List<SimulatorRace>
                {
                    new()
                    {
                        RaceId = 1,
                        RaceDate = new DateTime(2024, 1, 1),
                        RunnerCount = 1,
                        Runners = snapshot.Runners
                    }
                };

                var store = new BettingSimulatorStore(configuration);
                var key = store.Set(snapshot);
                Assert.True(File.Exists(Path.Combine(directory, "index.json")));

                var reloadedStore = new BettingSimulatorStore(configuration);
                var reloaded = reloadedStore.Get(key);
                Assert.NotNull(reloaded);
                Assert.Equal(1, reloaded!.Summary.RunnerCount);
                Assert.Equal("test", reloaded.Summary.Source);
                Assert.Single(reloaded.Runners);
                Assert.Single(reloaded.Races);
                Assert.Single(reloadedStore.List());
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        }

        [Fact]
        public void SummarySimulationMatchesDetailedSimulation()
        {
            var snapshot = BuildSnapshot(
                CreateRace(1, "Flat", 8, "2024-01-01", (0.5, 3.0m, true), (0.3, 4.0m, false)),
                CreateRace(2, "Flat", 8, "2024-01-02", (0.4, 5.0m, false), (0.6, 2.5m, true)));
            foreach (var runner in snapshot.Runners)
            {
                runner.Surface = "Allweather";
                runner.DistanceYards = 1540;
            }

            var filter = DayReportRecommendationService.CreateRequestedFilter(100m);
            filter.SnapshotKey = "snapshot";

            var detailed = BettingSimulationEngine.Simulate(snapshot, filter, collectDetails: true);
            var summary = BettingSimulationEngine.Simulate(snapshot, filter, collectDetails: false);

            Assert.Equal(detailed.EndingBankroll, summary.EndingBankroll);
            Assert.Equal(detailed.Profit, summary.Profit);
            Assert.Equal(detailed.BetCount, summary.BetCount);
            Assert.Equal(detailed.WinCount, summary.WinCount);
            Assert.Equal(detailed.TotalStaked, summary.TotalStaked);
            Assert.Equal(detailed.MaxDrawdownPercent, summary.MaxDrawdownPercent);
            Assert.Equal(detailed.Roi, summary.Roi);
            Assert.Equal(detailed.StrikeRate, summary.StrikeRate);
            Assert.True(detailed.Bets.Count > 0);
            Assert.Empty(summary.Bets);
        }

        [Fact]
        public void OptimizerReturnsTopFilterCombinationsForSnapshotWindow()
        {
            var races = new List<SimulatorRunnerRow[]>();
            for (int i = 1; i <= 12; i++)
            {
                var race = CreateRace(
                    i,
                    "Flat",
                    8,
                    new DateTime(2024, 1, 1).AddDays(i).ToString("yyyy-MM-dd"),
                    (0.55, 2.5m, i % 2 == 0),
                    (0.25, 4.5m, i % 2 != 0));
                foreach (var runner in race)
                {
                    runner.Surface = i % 3 == 0 ? "Turf" : "Allweather";
                }

                races.Add(race);
            }

            var snapshot = BuildSnapshot(races.ToArray());
            snapshot.Summary.Key = "optimizer-test";
            snapshot.Summary.ValidationStart = new DateTime(2024, 1, 2);
            snapshot.Summary.ValidationEnd = new DateTime(2024, 1, 13);
            var baseFilter = DayReportRecommendationService.CreateRequestedFilter(1000m);

            var optimization = SimulatorFilterOptimizer.Optimize(snapshot, baseFilter, maxCombinations: 5);

            Assert.Equal("optimizer-test", optimization.SnapshotKey);
            Assert.Equal(snapshot.Summary.ValidationStart, optimization.ValidationStart);
            Assert.Equal(snapshot.Summary.ValidationEnd, optimization.ValidationEnd);
            Assert.True(optimization.TuneEnd < optimization.ConfirmStart);
            Assert.Equal(optimization.SearchSpaceCombinations, optimization.EvaluatedCombinations);
            Assert.True(optimization.ExhaustiveSearchCompleted);
            Assert.True(optimization.EvaluatedCombinations > 1);
            Assert.NotEmpty(optimization.Combinations);
            Assert.True(optimization.Combinations.Count <= 5);
            Assert.All(optimization.Combinations, row =>
            {
                Assert.NotNull(row.Filter);
                Assert.False(string.IsNullOrWhiteSpace(row.Summary));
                Assert.Equal("optimizer-test", row.Filter.SnapshotKey);
                Assert.Null(row.Filter.FromDate);
                Assert.Null(row.Filter.ToDate);
                Assert.True(row.MeetsMinimumBets);
                Assert.True(row.TuneBetCount >= optimization.MinimumBets);
                Assert.True(row.ConfirmBetCount >= optimization.MinimumConfirmBets);
                Assert.True(row.TuneDistinctRaceDays >= optimization.MinimumBetDays);
                Assert.True(row.ConfirmDistinctRaceDays >= optimization.MinimumConfirmDays);
                Assert.True(row.ConfirmDistinctCourses >= optimization.MinimumCourses);
                Assert.False(string.IsNullOrWhiteSpace(row.ConfirmSelectionSignature));
            });
            // Identical confirm-window wager sets are collapsed before ranking.
            Assert.Equal(
                optimization.Combinations.Count,
                optimization.Combinations
                    .Select(row => row.ConfirmSelectionSignature)
                    .Distinct(StringComparer.Ordinal)
                    .Count());
            for (int i = 1; i < optimization.Combinations.Count; i++)
            {
                Assert.True(
                    optimization.Combinations[i - 1].RobustScore >= optimization.Combinations[i].RobustScore,
                    "Optimizer rows must be ordered by confirm-window robust score.");
            }

            // The optimiser's fast tune evaluator and subset confirm replay
            // must agree with the main simulation engine on the same filters.
            var bestRow = optimization.Combinations[0];
            var engineTuneFilter = bestRow.Filter.Clone();
            engineTuneFilter.FromDate = optimization.TuneStart;
            engineTuneFilter.ToDate = optimization.TuneEnd;
            var engineTune = BettingSimulationEngine.Simulate(
                snapshot,
                engineTuneFilter,
                collectDetails: false);
            Assert.Equal(bestRow.TuneEndingBankroll, engineTune.EndingBankroll);
            Assert.Equal(bestRow.TuneBetCount, engineTune.BetCount);
            Assert.Equal(bestRow.TuneMaxDrawdown, engineTune.MaxDrawdown);
            Assert.Equal(bestRow.BetSelectionSignature.Split("->")[0], engineTune.SelectionSignature);

            var engineConfirmFilter = bestRow.Filter.Clone();
            engineConfirmFilter.FromDate = optimization.ConfirmStart;
            engineConfirmFilter.ToDate = optimization.ConfirmEnd;
            var engineConfirm = BettingSimulationEngine.Simulate(
                snapshot,
                engineConfirmFilter,
                collectDetails: false);
            Assert.Equal(bestRow.ConfirmEndingBankroll, engineConfirm.EndingBankroll);
            Assert.Equal(bestRow.ConfirmBetCount, engineConfirm.BetCount);
            Assert.Equal(bestRow.ConfirmMaxDrawdown, engineConfirm.MaxDrawdown);
            Assert.Equal(bestRow.ConfirmSelectionSignature, engineConfirm.SelectionSignature);
        }

        [Fact]
        public void OptimizerHonoursConfiguredMinimumSampleThresholds()
        {
            var races = new List<SimulatorRunnerRow[]>();
            for (int i = 1; i <= 12; i++)
            {
                races.Add(CreateRace(
                    i,
                    "Flat",
                    8,
                    new DateTime(2024, 1, 1).AddDays(i).ToString("yyyy-MM-dd"),
                    (0.55, 2.5m, i % 2 == 0),
                    (0.25, 4.5m, i % 2 != 0)));
            }

            var snapshot = BuildSnapshot(races.ToArray());
            snapshot.Summary.Key = "optimizer-threshold-test";
            snapshot.Summary.ValidationStart = new DateTime(2024, 1, 2);
            snapshot.Summary.ValidationEnd = new DateTime(2024, 1, 13);
            var baseFilter = DayReportRecommendationService.CreateRequestedFilter(1000m);
            baseFilter.OptimizerMinimumBets = 20;
            baseFilter.OptimizerMinimumConfirmBets = 5;

            var optimization = SimulatorFilterOptimizer.Optimize(snapshot, baseFilter, maxCombinations: 5);

            Assert.Equal(20, optimization.MinimumBets);
            Assert.Equal(5, optimization.MinimumConfirmBets);
            Assert.Empty(optimization.Combinations);
            Assert.False(string.IsNullOrWhiteSpace(optimization.Message));
        }

        [Fact]
        public void OptimizerRanksOnConfirmWindowInsteadOfTuneWindow()
        {
            var races = new List<SimulatorRunnerRow[]>();
            int raceId = 0;
            // Tune window: Jan 1-16. Flat runners win, Jump runners lose.
            for (int day = 1; day <= 16; day++)
            {
                var date = new DateTime(2024, 1, 1).AddDays(day - 1).ToString("yyyy-MM-dd");
                string raceType = day % 2 == 0 ? "Flat" : "Jump";
                bool won = raceType == "Flat";
                races.Add(CreateRace(
                    ++raceId,
                    raceType,
                    8,
                    date,
                    (0.6, 2.5m, won),
                    (0.2, 5m, !won)));
            }

            // Confirm window: Jan 17-23. Jump runners win, Flat runners lose.
            for (int day = 17; day <= 23; day++)
            {
                var date = new DateTime(2024, 1, 1).AddDays(day - 1).ToString("yyyy-MM-dd");
                string raceType = day % 2 == 0 ? "Flat" : "Jump";
                bool won = raceType == "Jump";
                races.Add(CreateRace(
                    ++raceId,
                    raceType,
                    8,
                    date,
                    (0.6, 2.5m, won),
                    (0.2, 5m, !won)));
            }

            var snapshot = BuildSnapshot(races.ToArray());
            snapshot.Summary.Key = "confirm-ranking-test";
            snapshot.Summary.ValidationStart = new DateTime(2024, 1, 1);
            snapshot.Summary.ValidationEnd = new DateTime(2024, 1, 23);
            var baseFilter = DayReportRecommendationService.CreateRequestedFilter(1000m);
            baseFilter.StakeMode = SimulatorStakeMode.Flat;
            baseFilter.FlatStake = 10m;
            baseFilter.StartingBankroll = 1000m;

            var optimization = SimulatorFilterOptimizer.Optimize(snapshot, baseFilter, maxCombinations: 5);

            Assert.NotEmpty(optimization.Combinations);
            var best = optimization.Combinations[0];
            Assert.Equal("Jump", best.Filter.RaceType);
            Assert.True(best.ConfirmProfit > 0m);
            Assert.True(best.ConfirmEndingBankroll > best.TuneEndingBankroll);
            Assert.True(
                optimization.Combinations.Any(row => row.TuneEndingBankroll > best.TuneEndingBankroll),
                "The best confirm filter should not simply be the highest tune-window bankroll.");

            var engineTuneFilter = best.Filter.Clone();
            engineTuneFilter.FromDate = optimization.TuneStart;
            engineTuneFilter.ToDate = optimization.TuneEnd;
            var engineTune = BettingSimulationEngine.Simulate(
                snapshot,
                engineTuneFilter,
                collectDetails: false);
            Assert.Equal(best.TuneEndingBankroll, engineTune.EndingBankroll);
            Assert.Equal(best.TuneBetCount, engineTune.BetCount);
            Assert.Equal(best.TuneMaxDrawdown, engineTune.MaxDrawdown);
        }

        [Fact]
        public void MultiFilterOptimizerReturnsCombinedUnionAndSeparateLegs()
        {
            var races = new List<SimulatorRunnerRow[]>();
            int raceId = 0;
            for (int day = 1; day <= 16; day++)
            {
                var date = new DateTime(2024, 1, 1).AddDays(day - 1).ToString("yyyy-MM-dd");
                string raceType = day % 2 == 0 ? "Flat" : "Jump";
                bool won = raceType == "Flat";
                races.Add(CreateRace(
                    ++raceId,
                    raceType,
                    8,
                    date,
                    (0.6, 2.5m, won),
                    (0.2, 5m, !won)));
            }

            for (int day = 17; day <= 23; day++)
            {
                var date = new DateTime(2024, 1, 1).AddDays(day - 1).ToString("yyyy-MM-dd");
                string raceType = day % 2 == 0 ? "Flat" : "Jump";
                bool won = raceType == "Jump";
                races.Add(CreateRace(
                    ++raceId,
                    raceType,
                    8,
                    date,
                    (0.6, 2.5m, won),
                    (0.2, 5m, !won)));
            }

            var snapshot = BuildSnapshot(races.ToArray());
            snapshot.Summary.Key = "multi-optimizer-test";
            snapshot.Summary.ValidationStart = new DateTime(2024, 1, 1);
            snapshot.Summary.ValidationEnd = new DateTime(2024, 1, 23);
            var baseFilter = DayReportRecommendationService.CreateRequestedFilter(1000m);
            baseFilter.StakeMode = SimulatorStakeMode.Flat;
            baseFilter.FlatStake = 10m;
            baseFilter.StartingBankroll = 1000m;
            baseFilter.OptimizerMultiFilterMode = true;
            baseFilter.OptimizerFilterCount = 2;

            var optimization = SimulatorFilterOptimizer.Optimize(snapshot, baseFilter, maxCombinations: 5);

            Assert.True(optimization.MultiFilterMode);
            Assert.Equal(2, optimization.RequestedFilterCount);
            Assert.True(optimization.ActualFilterCount >= 2);
            Assert.NotEmpty(optimization.Combinations);
            Assert.NotEmpty(optimization.PortfolioLegs);
            var combined = optimization.Combinations[0];
            Assert.True(combined.IsPortfolio);
            Assert.True(combined.Filter.HasPortfolio);
            Assert.Equal(optimization.PortfolioLegs.Count, combined.PortfolioLegs.Count);
            Assert.Equal(optimization.PortfolioLegs.Count, combined.Filter.PortfolioFilters.Count);
            Assert.True(combined.ConfirmBetCount > 0);
            Assert.All(optimization.PortfolioLegs, leg =>
            {
                Assert.False(leg.IsPortfolio);
                Assert.False(leg.Filter.HasPortfolio);
                Assert.False(string.IsNullOrWhiteSpace(leg.Summary));
                Assert.True(leg.TuneBetCount > 0);
            });

            // Replaying the combined portfolio through the engine must match
            // the optimiser's confirm-window union metrics.
            var portfolioReplay = combined.Filter.Clone();
            portfolioReplay.FromDate = optimization.ConfirmStart;
            portfolioReplay.ToDate = optimization.ConfirmEnd;
            var engineConfirm = BettingSimulationEngine.Simulate(
                snapshot,
                portfolioReplay,
                collectDetails: false);
            Assert.Equal(combined.ConfirmEndingBankroll, engineConfirm.EndingBankroll);
            Assert.Equal(combined.ConfirmBetCount, engineConfirm.BetCount);
            Assert.Equal(combined.ConfirmMaxDrawdown, engineConfirm.MaxDrawdown);
            Assert.Equal(combined.ConfirmSelectionSignature, engineConfirm.SelectionSignature);
        }

        [Fact]
        public void PortfolioSimulationDeduplicatesOverlappingSelections()
        {
            var race = CreateRace(
                1,
                "Flat",
                8,
                "2024-01-01",
                (0.6, 2.5m, true),
                (0.2, 5m, false));
            var snapshot = BuildSnapshot(race);
            var single = DayReportRecommendationService.CreateRequestedFilter(1000m);
            single.Surface = "Any";
            single.Going = "Any";
            single.MinDistanceYards = null;
            single.MaxDistanceYards = null;
            single.MinEdgePercent = 0m;
            single.MinProbabilitySpread = 0m;

            var singleResult = BettingSimulationEngine.Simulate(snapshot, single);
            var portfolio = single.Clone();
            portfolio.PortfolioFilters = new List<SimulatorFilterRequest>
            {
                single.Clone(),
                single.Clone()
            };
            var portfolioResult = BettingSimulationEngine.Simulate(snapshot, portfolio);

            Assert.Equal(singleResult.BetCount, portfolioResult.BetCount);
            Assert.Equal(singleResult.EndingBankroll, portfolioResult.EndingBankroll);
            Assert.Equal(singleResult.SelectionSignature, portfolioResult.SelectionSignature);
        }

        [Fact]
        public void SimulationResultTracksDistinctSelectionSignatureDaysAndCourses()
        {
            var first = CreateRace(
                1,
                "Flat",
                8,
                "2024-01-01",
                (0.6, 2.5m, true),
                (0.2, 5m, false));
            var second = CreateRace(
                2,
                "Flat",
                8,
                "2024-01-02",
                (0.6, 2.5m, false),
                (0.2, 5m, true));
            var third = CreateRace(
                3,
                "Flat",
                8,
                "2024-01-03",
                (0.6, 2.5m, true),
                (0.2, 5m, false));
            var allRaces = new[] { first, second, third };
            for (int i = 0; i < allRaces.Length; i++)
            {
                foreach (var runner in allRaces[i])
                {
                    runner.CourseName = i == 2 ? "Second Course" : "Test Course";
                }
            }

            var snapshot = BuildSnapshot(allRaces);
            var filter = DayReportRecommendationService.CreateRequestedFilter(1000m);
            filter.Surface = "Any";
            filter.Going = "Any";
            filter.MinDistanceYards = null;
            filter.MaxDistanceYards = null;
            filter.MinEdgePercent = 0m;
            filter.MinProbabilitySpread = 0m;
            var result = BettingSimulationEngine.Simulate(snapshot, filter);
            var repeat = BettingSimulationEngine.Simulate(snapshot, filter);

            Assert.Equal(3, result.BetCount);
            Assert.Equal(3, result.DistinctBetDays);
            Assert.Equal(2, result.DistinctCourses);
            Assert.False(string.IsNullOrWhiteSpace(result.SelectionSignature));
            Assert.Equal(result.SelectionSignature, repeat.SelectionSignature);
        }

        [Fact]
        public void LaySimulationDerivesLayOddsFromBackPriceAndSettlesLiability()
        {
            var snapshot = BuildSnapshot(CreateRace(
                1,
                "Flat",
                8,
                "2024-01-01",
                (0.15, 5.0m, false),
                (0.85, 1.25m, true)));
            var filter = new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                BetSide = SimulatorBetSide.Lay
            };

            var result = BettingSimulationEngine.Simulate(snapshot, filter);
            var summary = BettingSimulationEngine.Simulate(snapshot, filter, collectDetails: false);

            var bet = Assert.Single(result.Bets);
            Assert.Equal(SimulatorBetSide.Lay, result.BetSide);
            Assert.Equal(SimulatorBetSide.Lay, bet.BetSide);
            Assert.Equal("Horse 1", bet.HorseName);
            // Lay odds are derived from the inverse of the back-implied win
            // probability, which is the back price itself (5.0).
            Assert.Equal(5.0m, bet.DecimalOdds);
            // Effective decimal odds on liability: 1 + 1 / (5 - 1) = 1.25.
            Assert.Equal(1.25m, bet.EffectiveDecimalOdds, 6);
            Assert.Equal(10m, bet.Stake);
            Assert.Equal(2.5m, bet.ExchangeStake);
            Assert.True(bet.Won);
            Assert.Equal(2.5m, bet.Profit);
            Assert.Equal(102.5m, result.EndingBankroll);
            Assert.Equal(1, result.WinCount);
            Assert.Equal(0.25m, result.Roi);
            Assert.Equal(0.625m, result.ExpectedProfit, 6);
            Assert.Equal(0.85d, result.ExpectedWins, 6);
            Assert.Equal(0.2d, bet.MarketProbability, 6);
            Assert.Equal(0.05d, bet.Differential, 6);
            Assert.Equal(0.0625d, bet.Edge, 6);
            Assert.Equal(result.EndingBankroll, summary.EndingBankroll);
            Assert.Equal(result.BetCount, summary.BetCount);
            Assert.Equal(result.WinCount, summary.WinCount);
            Assert.Equal(result.TotalStaked, summary.TotalStaked);
            Assert.Equal(result.MaxDrawdownPercent, summary.MaxDrawdownPercent);
            Assert.Equal(result.Roi, summary.Roi);
            Assert.Equal(result.StrikeRate, summary.StrikeRate);
        }

        [Fact]
        public void LaySimulationLosesFullLiabilityWhenHorseWins()
        {
            var snapshot = BuildSnapshot(CreateRace(
                1,
                "Flat",
                8,
                "2024-01-01",
                (0.15, 5.0m, true),
                (0.85, 1.25m, false)));
            var filter = new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                BetSide = SimulatorBetSide.Lay
            };

            var result = BettingSimulationEngine.Simulate(snapshot, filter);

            var bet = Assert.Single(result.Bets);
            Assert.False(bet.Won);
            Assert.Equal(-10m, bet.Profit);
            Assert.Equal(90m, result.EndingBankroll);
            Assert.Equal(0, result.WinCount);
            Assert.Equal(2.5m, bet.ExchangeStake);
        }

        [Fact]
        public void LayCommissionAndSlippageReduceTheEffectiveLayReturn()
        {
            var snapshot = BuildSnapshot(CreateRace(
                1,
                "Flat",
                8,
                "2024-01-01",
                (0.15, 5.0m, false),
                (0.85, 1.25m, true)));
            var baselineFilter = new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = 0m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                BetSide = SimulatorBetSide.Lay
            };
            baselineFilter.CommissionPercent = 2m;
            var withCommission = BettingSimulationEngine.Simulate(snapshot, baselineFilter);
            var withCommissionAndSlippage = BettingSimulationEngine.Simulate(
                snapshot,
                new SimulatorFilterRequest
                {
                    StartingBankroll = 100m,
                    CommissionPercent = 2m,
                    MinProbabilitySpread = 0m,
                    MinEdgePercent = 0m,
                    StakeMode = SimulatorStakeMode.Flat,
                    FlatStake = 10m,
                    BetSide = SimulatorBetSide.Lay,
                    PriceSlippagePercent = 10m
                });

            var commissionBet = Assert.Single(withCommission.Bets);
            // 1 + (1 - 0.02) / (5 - 1) = 1.245.
            Assert.Equal(1.245m, commissionBet.EffectiveDecimalOdds, 6);
            Assert.Equal(2.45m, commissionBet.Profit, 6);
            Assert.Equal(0.05825d, commissionBet.Edge, 6);

            var slippedBet = Assert.Single(withCommissionAndSlippage.Bets);
            // Worse lay fill raises lay odds: 1 + (5 - 1) * 1.10 = 5.4.
            Assert.Equal(5.4m, slippedBet.DecimalOdds, 6);
            Assert.True(slippedBet.EffectiveDecimalOdds < commissionBet.EffectiveDecimalOdds);
            Assert.True(slippedBet.Profit < commissionBet.Profit);
            Assert.Equal(10m / 4.4m, slippedBet.ExchangeStake, 2);
        }

        [Fact]
        public void OptimizerSupportsLayFiltersAndMatchesEngine()
        {
            var races = new List<SimulatorRunnerRow[]>();
            for (int i = 1; i <= 12; i++)
            {
                races.Add(CreateRace(
                    i,
                    "Flat",
                    8,
                    new DateTime(2024, 1, 1).AddDays(i).ToString("yyyy-MM-dd"),
                    (0.15, 5m, i % 2 == 0),
                    (0.85, 1.25m, i % 2 != 0)));
            }

            var snapshot = BuildSnapshot(races.ToArray());
            snapshot.Summary.Key = "lay-optimizer-test";
            snapshot.Summary.ValidationStart = new DateTime(2024, 1, 2);
            snapshot.Summary.ValidationEnd = new DateTime(2024, 1, 13);
            var baseFilter = DayReportRecommendationService.CreateRequestedFilter(1000m);
            baseFilter.Surface = "Any";
            baseFilter.Going = "Any";
            baseFilter.MinDistanceYards = null;
            baseFilter.MaxDistanceYards = null;
            baseFilter.MinEdgePercent = 0m;
            baseFilter.MinProbabilitySpread = 0m;
            baseFilter.StakeMode = SimulatorStakeMode.Flat;
            baseFilter.FlatStake = 10m;
            baseFilter.BetSide = SimulatorBetSide.Lay;

            var optimization = SimulatorFilterOptimizer.Optimize(snapshot, baseFilter, maxCombinations: 3);

            Assert.NotEmpty(optimization.Combinations);
            Assert.All(optimization.Combinations, row => Assert.Contains("Lay", row.Summary));
            var best = optimization.Combinations[0];
            var confirmFilter = best.Filter.Clone();
            confirmFilter.FromDate = optimization.ConfirmStart;
            confirmFilter.ToDate = optimization.ConfirmEnd;
            var engineConfirm = BettingSimulationEngine.Simulate(
                snapshot,
                confirmFilter,
                collectDetails: false);
            Assert.Equal(best.ConfirmEndingBankroll, engineConfirm.EndingBankroll);
            Assert.Equal(best.ConfirmBetCount, engineConfirm.BetCount);
            Assert.Equal(best.ConfirmMaxDrawdown, engineConfirm.MaxDrawdown);
            Assert.Equal(best.ConfirmSelectionSignature, engineConfirm.SelectionSignature);
        }

        private static BettingSimulationSnapshot BuildSnapshot(params SimulatorRunnerRow[][] races)
        {
            var rows = races.SelectMany(race => race).ToList();
            return new BettingSimulationSnapshot
            {
                Summary = new BettingSimulationSnapshotSummary
                {
                    ValidationStart = new DateTime(2024, 1, 1),
                    ValidationEnd = new DateTime(2024, 1, 31),
                    FirstRaceDate = rows.Where(row => row.RaceDate.HasValue).Select(row => row.RaceDate).Min(),
                    LastRaceDate = rows.Where(row => row.RaceDate.HasValue).Select(row => row.RaceDate).Max(),
                    RunnerCount = rows.Count
                },
                Runners = rows
            };
        }

        private static SimulatorRunnerRow[] CreateRace(
            int raceId,
            string raceType,
            int runnerCount,
            string date,
            params (double Probability, decimal Odds, bool Won)[] runners)
        {
            return CreateRaceDetailed(
                raceId,
                DateTime.Parse(date),
                raceType,
                runnerCount,
                null,
                null,
                null,
                null,
                runners);
        }

        private static SimulatorRunnerRow[] CreateRaceDetailed(
            int raceId,
            DateTime? date,
            string raceType,
            int runnerCount,
            decimal? betfairSp,
            decimal? betfairLastTraded,
            short? distanceYards,
            string? ageRestriction,
            params (double Probability, decimal Odds, bool Won)[] runners)
        {
            return runners
                .Select((runner, index) => new SimulatorRunnerRow
                {
                    RaceId = raceId,
                    RaceDate = date,
                    RaceTitle = $"{raceType} race {raceId}",
                    CourseName = "Test Course",
                    RaceType = raceType,
                    Class = 4,
                    AgeRestriction = ageRestriction,
                    Surface = "Turf",
                    Going = "Good",
                    DistanceYards = distanceYards,
                    RunnerCount = runnerCount,
                    HorseName = $"Horse {index + 1}",
                    FinishPosition = runner.Won ? 1 : 2,
                    DecimalOdds = runner.Odds,
                    BetfairSp = betfairSp,
                    BetfairLastTradedPrice = betfairLastTraded,
                    Probability = runner.Probability,
                    RawProbability = runner.Probability,
                    Won = runner.Won
                })
                .ToArray();
        }
    }
}
