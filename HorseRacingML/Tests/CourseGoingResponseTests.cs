using System;
using System.Collections.Generic;
using System.Reflection;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class CourseGoingResponseTests
    {
        [Fact]
        public void BlockIsInDefaultSchemaAndCatalogKeysAreGated()
        {
            Assert.True(FeatureBlocks.Default.HasFlag(FeatureBlocks.CourseGoingResponse));
            Assert.True(FeatureBlockNames.All.HasFlag(FeatureBlocks.CourseGoingResponse));
            Assert.True(FeatureBlockNames.Parse("all").HasFlag(FeatureBlocks.CourseGoingResponse));
            Assert.Equal(
                FeatureBlocks.CourseGoingResponse,
                FeatureBlockNames.Parse("goingresponse"));
            Assert.Equal(
                FeatureBlocks.CourseGoingResponse,
                FeatureBlockNames.Parse("coursegoing"));
            Assert.Equal(
                "CourseGoingResponse",
                FeatureBlockNames.Format(FeatureBlocks.CourseGoingResponse));
            Assert.Contains(FeatureBlocks.CourseGoingResponse, FeatureBlockNames.IndividualBlocks());
            Assert.Equal(11, FeatureBlockCatalog.CourseGoingResponse.Length);

            foreach (var key in FeatureBlockCatalog.CourseGoingResponse)
            {
                Assert.True(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.CourseGoingResponse));
                Assert.False(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.WeatherBalance | FeatureBlocks.WeatherExtended));
                Assert.True(HyperparameterTrainer.IsFeatureInBlock(
                    key,
                    FeatureBlocks.CourseGoingResponse));
                Assert.False(HyperparameterTrainer.IsFeatureInBlock(key, FeatureBlocks.WeatherBalance));
                Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
                Assert.False(HyperparameterTrainer.IsMarketFeatureKey(key));
            }
        }

        [Fact]
        public void FeaturesLearnCourseSpecificGoingResidualsFromPriorRacesOnly()
        {
            var (state, processRace) = CreateState();

            var raceOne = new List<Dictionary<string, object?>>
            {
                Runner(1, 1, new DateTime(2024, 1, 1), going: "Good", weatherGoing: 3f),
                Runner(1, 2, new DateTime(2024, 1, 1), going: "Good", weatherGoing: 3f)
            };
            processRace.Invoke(state, new object?[] { raceOne, true, true });

            // Neutral before any course history, but the current race's own
            // official-vs-weather values are still available pre-race.
            var first = raceOne[0];
            Assert.False(Convert.ToBoolean(first["CourseGoingResponseHasHistory"]));
            Assert.Equal(0, Convert.ToInt32(first["CourseGoingResponseStarts"]));
            Assert.Equal(0f, Convert.ToSingle(first["CourseGoingResponseMeanResidual"]), 4);
            Assert.Equal(0f, Convert.ToSingle(first["CourseGoingResponseSurprise"]), 4);
            Assert.Equal(1f, Convert.ToSingle(first["CourseGoingResponseSlope"]), 4);
            Assert.Equal(3f, Convert.ToSingle(first["CourseGoingResponsePredictedGoing"]), 4);
            Assert.Equal(0f, Convert.ToSingle(first["CourseGoingResponseCurrentMissing"]), 4);

            // Race 2: official Good (2), weather-implied Good (2). The prior
            // race at this course had official 2 vs weather 3 (residual -1).
            var raceTwo = new List<Dictionary<string, object?>>
            {
                Runner(2, 3, new DateTime(2024, 1, 2), going: "Good", weatherGoing: 2f),
                Runner(2, 4, new DateTime(2024, 1, 2), going: "Good", weatherGoing: 2f)
            };
            processRace.Invoke(state, new object?[] { raceTwo, true, true });

            var second = raceTwo[0];
            Assert.True(Convert.ToBoolean(second["CourseGoingResponseHasHistory"]));
            Assert.Equal(1, Convert.ToInt32(second["CourseGoingResponseStarts"]));
            Assert.Equal(-0.166667f, Convert.ToSingle(second["CourseGoingResponseMeanResidual"]), 4);
            Assert.Equal(-1f, Convert.ToSingle(second["CourseGoingResponseRecent3Residual"]), 4);
            Assert.Equal(0f, Convert.ToSingle(second["CourseGoingResponseResidualStdDev"]), 4);
            Assert.Equal(-1f, Convert.ToSingle(second["CourseGoingResponseLastResidual"]), 4);
            Assert.Equal(0.166667f, Convert.ToSingle(second["CourseGoingResponseSurprise"]), 4);
            Assert.Equal(1f, Convert.ToSingle(second["CourseGoingResponseSlope"]), 4);
            Assert.Equal(1f, Convert.ToSingle(second["CourseGoingResponsePredictedGoing"]), 4);
            Assert.Equal(1f, Convert.ToSingle(second["CourseGoingResponseSlopeSurprise"]), 4);

            // Race 3: official Soft (4), weather-implied Good to Soft (3).
            // History now has two observations: (weather 3, official 2) and
            // (weather 2, official 2).
            var raceThree = new List<Dictionary<string, object?>>
            {
                Runner(3, 5, new DateTime(2024, 1, 3), going: "Soft", weatherGoing: 3f),
                Runner(3, 6, new DateTime(2024, 1, 3), going: "Soft", weatherGoing: 3f)
            };
            processRace.Invoke(state, new object?[] { raceThree, true, true });

            var third = raceThree[0];
            Assert.Equal(2, Convert.ToInt32(third["CourseGoingResponseStarts"]));
            Assert.Equal(-0.142857f, Convert.ToSingle(third["CourseGoingResponseMeanResidual"]), 4);
            Assert.Equal(-0.5f, Convert.ToSingle(third["CourseGoingResponseRecent3Residual"]), 4);
            Assert.Equal(0.5f, Convert.ToSingle(third["CourseGoingResponseResidualStdDev"]), 4);
            Assert.Equal(0f, Convert.ToSingle(third["CourseGoingResponseLastResidual"]), 4);
            Assert.Equal(1.142857f, Convert.ToSingle(third["CourseGoingResponseSurprise"]), 4);
            Assert.Equal(0.833333f, Convert.ToSingle(third["CourseGoingResponseSlope"]), 4);
            Assert.Equal(2.416667f, Convert.ToSingle(third["CourseGoingResponsePredictedGoing"]), 4);
            Assert.Equal(1.583333f, Convert.ToSingle(third["CourseGoingResponseSlopeSurprise"]), 4);
            Assert.Equal(0f, Convert.ToSingle(third["CourseGoingResponseCurrentMissing"]), 4);
        }

        private static (object State, MethodInfo ProcessRace) CreateState()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] = "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(FeatureBlocks.CourseGoingResponse)
                })
                .Build();

            var trainer = new HyperparameterTrainer(configuration);
            var stateType = typeof(HyperparameterTrainer).GetNestedType(
                "FeatureEngineeringState",
                BindingFlags.NonPublic);
            Assert.NotNull(stateType);
            var state = Activator.CreateInstance(
                stateType!,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                args: new object?[] { trainer, null },
                culture: null);
            Assert.NotNull(state);
            var processRace = stateType!.GetMethod(
                "ProcessRace",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(processRace);
            return (state!, processRace!);
        }

        private static Dictionary<string, object?> Runner(
            int raceId,
            int horseId,
            DateTime date,
            string going,
            float? weatherGoing)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["RaceId"] = raceId,
                ["HorseId"] = horseId,
                ["CourseId"] = 1,
                ["RaceDate"] = date.Date.AddHours(13),
                ["ScheduledOff"] = new TimeSpan(13, 0, 0),
                ["ActualOff"] = new TimeSpan(13, 0, 0),
                ["Title"] = "Test Race",
                ["RaceType"] = "Handicap",
                ["Class"] = 3,
                ["AgeRestriction"] = "3yo+",
                ["Surface"] = "Turf",
                ["Going"] = going,
                ["WeatherGoingIndex"] = weatherGoing,
                ["DistanceYards"] = 1760,
                ["DistanceText"] = "1m",
                ["RunnerCount"] = 2,
                ["Status"] = "Result",
                ["WinningTimeMs"] = 100000,
                ["TrainerId"] = 100 + horseId,
                ["JockeyId"] = 200 + horseId,
                ["SaddleclothNumber"] = horseId,
                ["Draw"] = horseId,
                ["Age"] = 5,
                ["WeightLbs"] = 126,
                ["WeightText"] = "9-0",
                ["OfficialRating"] = 70,
                ["FinishPos"] = (short)(horseId % 2 == 0 ? 2 : 1),
                ["OutcomeCode"] = null,
                ["DistanceBeatenText"] = horseId % 2 == 0 ? "2" : null,
                ["DistanceBeatenLengths"] = horseId % 2 == 0 ? 2m : null,
                ["SP_Fraction"] = null,
                ["SP_Decimal"] = null,
                ["FavTag"] = null,
                ["OpeningFraction"] = null,
                ["TouchedHighFraction"] = null,
                ["TouchedLowFraction"] = null,
                ["MarketAnchorPrice"] = null,
                ["Purse"] = 1000m,
                ["HorseName"] = $"Horse {horseId}",
                ["TrainerName"] = $"Trainer {horseId}",
                ["JockeyName"] = $"Jockey {horseId}",
                ["CourseName"] = "Course 1"
            };
        }
    }
}
