using System;
using System.Collections.Generic;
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
            Assert.Equal(2.5m, passedRace.Runners[0].RecommendedStake);
        }

        [Fact]
        public void CreateRequestedFilter_UsesBetfairBankrollWhenPositive()
        {
            Assert.Equal(425.75m, DayReportRecommendationService.CreateRequestedFilter(425.75m).StartingBankroll);
            Assert.Equal(
                DayReportRecommendationService.DefaultStartingBankroll,
                DayReportRecommendationService.CreateRequestedFilter(0m).StartingBankroll);
        }
    }
}
