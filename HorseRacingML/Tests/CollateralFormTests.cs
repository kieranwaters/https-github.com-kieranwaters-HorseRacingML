using System;
using System.Collections.Generic;
using System.Reflection;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class CollateralFormTests
    {
        [Fact]
        public void BlockIsInDefaultSchemaAndCatalogKeysAreGated()
        {
            Assert.True(FeatureBlocks.Default.HasFlag(FeatureBlocks.CollateralForm));
            Assert.True(FeatureBlockNames.All.HasFlag(FeatureBlocks.CollateralForm));
            Assert.True(FeatureBlockNames.Parse("all").HasFlag(FeatureBlocks.CollateralForm));
            Assert.Equal(
                FeatureBlocks.CollateralForm,
                FeatureBlockNames.Parse("collateral"));
            Assert.Equal(
                FeatureBlocks.CollateralForm,
                FeatureBlockNames.Parse("racestrength"));
            Assert.Equal(
                "CollateralForm",
                FeatureBlockNames.Format(FeatureBlocks.CollateralForm));
            Assert.Contains(FeatureBlocks.CollateralForm, FeatureBlockNames.IndividualBlocks());

            Assert.Equal(19, FeatureBlockCatalog.CollateralForm.Length);
            foreach (var key in FeatureBlockCatalog.CollateralForm)
            {
                Assert.True(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.CollateralForm));
                Assert.False(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.Pace | FeatureBlocks.FormContext | FeatureBlocks.DeepForm));
                Assert.True(HyperparameterTrainer.IsFeatureInBlock(
                    key,
                    FeatureBlocks.CollateralForm));
                Assert.False(HyperparameterTrainer.IsFeatureInBlock(key, FeatureBlocks.DeepForm));
                Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
                Assert.False(HyperparameterTrainer.IsMarketFeatureKey(key));
            }
        }

        [Fact]
        public void FeaturesUsePriorOpponentsNextRunsWithoutLeakingTheCurrentRace()
        {
            var (state, processRace) = CreateState();
            var dayOne = new DateTime(2024, 1, 1);

            // Race 1: four runners with ratings 90/80/70/60 (field mean 75).
            var raceOne = new List<Dictionary<string, object?>>
            {
                Runner(1, 1, 1, dayOne, rating: 90),
                Runner(1, 2, 2, dayOne, rating: 80),
                Runner(1, 3, 3, dayOne, rating: 70),
                Runner(1, 4, 4, dayOne, rating: 60)
            };
            processRace.Invoke(state, new object?[] { raceOne, true, true });

            foreach (var row in raceOne)
            {
                Assert.False(Convert.ToBoolean(row["CollateralFormHasHistory"]));
                Assert.Equal(0, Convert.ToInt32(row["CollateralFormStarts"]));
                Assert.Equal(0, Convert.ToInt32(row["CollateralFormLastRaceOpponentNextStarts"]));
                Assert.Equal(0.1f, Convert.ToSingle(row["CollateralFormLastRaceOpponentNextWinRate"]), 4);
                Assert.Equal(0.3f, Convert.ToSingle(row["CollateralFormLastRaceOpponentNextPlaceRate"]), 4);
                Assert.Equal(0.5f, Convert.ToSingle(row["CollateralFormLastRaceOpponentNextAvgNorm"]), 4);
            }

            // Race 2: horses 1 and 2 run again before horses 3 and 4 have run.
            // Before this race commits, none of race one's rivals has a next run.
            var dayTwo = new DateTime(2024, 1, 2);
            var raceTwo = new List<Dictionary<string, object?>>
            {
                Runner(2, 1, 1, dayTwo, rating: 92),
                Runner(2, 2, 2, dayTwo, rating: 78),
                Runner(2, 5, 3, dayTwo, rating: 70),
                Runner(2, 6, 4, dayTwo, rating: 60)
            };
            processRace.Invoke(state, new object?[] { raceTwo, true, true });

            var horseOneRaceTwo = raceTwo[0];
            Assert.True(Convert.ToBoolean(horseOneRaceTwo["CollateralFormHasHistory"]));
            Assert.Equal(1, Convert.ToInt32(horseOneRaceTwo["CollateralFormStarts"]));
            Assert.Equal(75f, Convert.ToSingle(horseOneRaceTwo["CollateralFormLastRaceFieldRating"]), 4);
            Assert.Equal(3, Convert.ToInt32(horseOneRaceTwo["CollateralFormLastRaceOpponentCount"]));
            Assert.Equal(0, Convert.ToInt32(horseOneRaceTwo["CollateralFormLastRaceOpponentNextStarts"]));
            Assert.Equal(0f, Convert.ToSingle(horseOneRaceTwo["CollateralFormLastRaceCoverage"]), 4);
            Assert.Equal(0.1f, Convert.ToSingle(horseOneRaceTwo["CollateralFormLastRaceOpponentNextWinRate"]), 4);
            Assert.Equal(0.1f, Convert.ToSingle(horseOneRaceTwo["CollateralFormLast3OpponentNextWinRate"]), 4);

            // Committing race 2 pushes each runner's result into the race-one
            // accumulators of the horses it opposed there.
            var dayThree = new DateTime(2024, 1, 3);
            var raceThree = new List<Dictionary<string, object?>>
            {
                Runner(3, 1, 2, dayThree, rating: 90),
                Runner(3, 2, 1, dayThree, rating: 80),
                Runner(3, 7, 3, dayThree, rating: 70),
                Runner(3, 8, 4, dayThree, rating: 60)
            };
            processRace.Invoke(state, new object?[] { raceThree, true, true });

            // Horse 1's race-one accumulator has received only horse 2's next
            // run: placed second (norm 2/3), rating 78 versus 80 at race one.
            var horseOne = raceThree[0];
            Assert.Equal(2, Convert.ToInt32(horseOne["CollateralFormStarts"]));
            Assert.Equal(75f, Convert.ToSingle(horseOne["CollateralFormLastRaceFieldRating"]), 4);
            Assert.Equal(75f, Convert.ToSingle(horseOne["CollateralFormLast5RaceFieldRating"]), 4);
            Assert.Equal(0, Convert.ToInt32(horseOne["CollateralFormLastRaceOpponentNextStarts"]));
            Assert.Equal(0.090909f, Convert.ToSingle(horseOne["CollateralFormLast3OpponentNextWinRate"]), 4);
            Assert.Equal(0.363636f, Convert.ToSingle(horseOne["CollateralFormLast3OpponentNextPlaceRate"]), 4);
            Assert.Equal(0.515152f, Convert.ToSingle(horseOne["CollateralFormLast3OpponentNextAvgNorm"]), 4);
            Assert.Equal(-0.181818f, Convert.ToSingle(horseOne["CollateralFormLast3OpponentRatingDelta"]), 4);
            Assert.Equal(0.090909f, Convert.ToSingle(horseOne["CollateralFormLast5OpponentNextWinRate"]), 4);
            Assert.Equal(0.515152f, Convert.ToSingle(horseOne["CollateralFormLast5OpponentNextAvgNorm"]), 4);
            Assert.Equal(-0.181818f, Convert.ToSingle(horseOne["CollateralFormLast5OpponentRatingDelta"]), 4);

            // Horse 2's race-one accumulator has received only horse 1's next
            // run: won (norm 1), rating 92 versus 90 at race one.
            var horseTwo = raceThree[1];
            Assert.Equal(2, Convert.ToInt32(horseTwo["CollateralFormStarts"]));
            Assert.Equal(0.181818f, Convert.ToSingle(horseTwo["CollateralFormLast3OpponentNextWinRate"]), 4);
            Assert.Equal(0.363636f, Convert.ToSingle(horseTwo["CollateralFormLast3OpponentNextPlaceRate"]), 4);
            Assert.Equal(0.545455f, Convert.ToSingle(horseTwo["CollateralFormLast3OpponentNextAvgNorm"]), 4);
            Assert.Equal(0.181818f, Convert.ToSingle(horseTwo["CollateralFormLast3OpponentRatingDelta"]), 4);
        }

        private static (object State, MethodInfo ProcessRace) CreateState()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] = "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(FeatureBlocks.CollateralForm)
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
            int finishPos,
            DateTime date,
            decimal rating)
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
                ["Going"] = "Good",
                ["DistanceYards"] = 1760,
                ["DistanceText"] = "1m",
                ["RunnerCount"] = 4,
                ["Status"] = "Result",
                ["WinningTimeMs"] = 100000,
                ["TrainerId"] = 100 + horseId,
                ["JockeyId"] = 200 + horseId,
                ["SaddleclothNumber"] = horseId,
                ["Draw"] = horseId,
                ["Age"] = 5,
                ["WeightLbs"] = 126,
                ["WeightText"] = "9-0",
                ["OfficialRating"] = rating,
                ["FinishPos"] = (short)finishPos,
                ["OutcomeCode"] = null,
                ["DistanceBeatenText"] = finishPos == 1 ? null : "2",
                ["DistanceBeatenLengths"] = finishPos == 1 ? null : 2m,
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
