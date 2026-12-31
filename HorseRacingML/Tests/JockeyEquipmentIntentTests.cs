using System;
using System.Collections.Generic;
using System.Reflection;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class JockeyEquipmentIntentTests
    {
        [Fact]
        public void BlockIsOptInAndCatalogKeysAreGated()
        {
            Assert.False(FeatureBlocks.Default.HasFlag(FeatureBlocks.JockeyEquipmentIntent));
            Assert.True(FeatureBlockNames.All.HasFlag(FeatureBlocks.JockeyEquipmentIntent));
            Assert.True(FeatureBlockNames.Parse("all").HasFlag(FeatureBlocks.JockeyEquipmentIntent));
            Assert.Equal(
                FeatureBlocks.JockeyEquipmentIntent,
                FeatureBlockNames.Parse("jockeyintent"));
            Assert.Equal(
                FeatureBlocks.JockeyEquipmentIntent,
                FeatureBlockNames.Parse("equipment"));
            Assert.Equal(
                "JockeyEquipmentIntent",
                FeatureBlockNames.Format(FeatureBlocks.JockeyEquipmentIntent));
            Assert.Contains(FeatureBlocks.JockeyEquipmentIntent, FeatureBlockNames.IndividualBlocks());
            Assert.Equal(26, FeatureBlockCatalog.JockeyEquipmentIntent.Length);

            foreach (var key in FeatureBlockCatalog.JockeyEquipmentIntent)
            {
                Assert.True(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.JockeyEquipmentIntent));
                Assert.False(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.Pace | FeatureBlocks.TrainerForm | FeatureBlocks.PriceData));
                Assert.True(HyperparameterTrainer.IsFeatureInBlock(
                    key,
                    FeatureBlocks.JockeyEquipmentIntent));
                Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
                Assert.False(HyperparameterTrainer.IsMarketFeatureKey(key));
            }
        }

        [Fact]
        public void FeaturesTrackJockeyStyleEquipmentAndTrainerIntentFromPriorRuns()
        {
            var (state, processRace) = CreateState();
            var dayOne = new DateTime(2024, 1, 1);

            // Race 1: jockey 201 leads on horse 1 (trainer 100, blinkers).
            // Horse 2 has the same trainer and no headgear.
            var raceOne = new List<Dictionary<string, object?>>
            {
                Runner(1, 1, 1, dayOne, jockeyId: 201, trainerId: 100, headgear: "Blinkers", earlyPosition: 1),
                Runner(1, 2, 2, dayOne, jockeyId: 202, trainerId: 100, headgear: null, earlyPosition: 2),
                Runner(1, 3, 3, dayOne, jockeyId: 203, trainerId: 101, headgear: null, earlyPosition: 4),
                Runner(1, 4, 4, dayOne, jockeyId: 204, trainerId: 102, headgear: null, earlyPosition: 5)
            };
            processRace.Invoke(state, new object?[] { raceOne, true, true });

            // Current race's own comment/headgear never enter its own features.
            foreach (var row in raceOne)
            {
                Assert.False(Convert.ToBoolean(row["JockeyStyleHasHistory"]));
                Assert.Equal(0, Convert.ToInt32(row["JockeyStyleStarts"]));
                Assert.Equal(0.10f, Convert.ToSingle(row["JockeyStyleFrontRunRate"]), 4);
                Assert.Equal(0.5f, Convert.ToSingle(row["JockeyStyleAvgPaceScore"]), 4);
                Assert.False(Convert.ToBoolean(row["EquipmentIntentChangedFromLast"]));
                Assert.Equal(0, Convert.ToInt32(row["EquipmentIntentTrainerLayoff60Starts"]));
            }
            Assert.True(Convert.ToBoolean(raceOne[0]["EquipmentIntentCurrentNonEmpty"]));
            Assert.False(Convert.ToBoolean(raceOne[0]["EquipmentIntentChangedFromLast"]));

            // Race 2: horse 1 keeps jockey 201 (jockey retained) and drops
            // blinkers; horse 2 gets first-time headgear for trainer 100 and
            // wins. Horse 1's own style/equipment from race 1 is now visible.
            var dayTwo = new DateTime(2024, 1, 2);
            var raceTwo = new List<Dictionary<string, object?>>
            {
                Runner(2, 1, 2, dayTwo, jockeyId: 201, trainerId: 100, headgear: null, earlyPosition: 2),
                Runner(2, 2, 1, dayTwo, jockeyId: 202, trainerId: 100, headgear: "Hood", earlyPosition: 1),
                Runner(2, 5, 3, dayTwo, jockeyId: 205, trainerId: 103, headgear: null, earlyPosition: 4),
                Runner(2, 6, 4, dayTwo, jockeyId: 206, trainerId: 104, headgear: null, earlyPosition: 5)
            };
            processRace.Invoke(state, new object?[] { raceTwo, true, true });

            var horseOne = raceTwo[0];
            Assert.True(Convert.ToBoolean(horseOne["JockeyStyleHasHistory"]));
            Assert.Equal(1, Convert.ToInt32(horseOne["JockeyStyleStarts"]));
            Assert.Equal(3f / 21f, Convert.ToSingle(horseOne["JockeyStyleFrontRunRate"]), 4);
            Assert.Equal(6f / 21f, Convert.ToSingle(horseOne["JockeyStyleProminentRate"]), 4);
            Assert.Equal(2.4f / 21f, Convert.ToSingle(horseOne["JockeyStyleHeldUpRate"]), 4);
            Assert.Equal(11f / 21f, Convert.ToSingle(horseOne["JockeyStyleAvgPaceScore"]), 4);
            Assert.Equal(2f / 11f, Convert.ToSingle(horseOne["JockeyStyleRecentFrontRunRate"]), 4);
            Assert.Equal(0.142857f * 0.325f, Convert.ToSingle(horseOne["JockeyStyleFrontRunInteraction"]), 4);
            Assert.Equal(10f / 21f, Convert.ToSingle(horseOne["JockeyStylePaceMismatch"]), 4);

            Assert.False(Convert.ToBoolean(horseOne["EquipmentIntentCurrentNonEmpty"]));
            Assert.True(Convert.ToBoolean(horseOne["EquipmentIntentChangedFromLast"]));
            Assert.False(Convert.ToBoolean(horseOne["EquipmentIntentAddedFromLast"]));
            Assert.True(Convert.ToBoolean(horseOne["EquipmentIntentRemovedFromLast"]));
            Assert.False(Convert.ToBoolean(horseOne["EquipmentIntentReturning"]));
            Assert.True(Convert.ToBoolean(horseOne["JockeyIntentRetainedFromLast"]));
            Assert.False(Convert.ToBoolean(horseOne["JockeyIntentChangedFromLast"]));

            var horseTwo = raceTwo[1];
            Assert.True(Convert.ToBoolean(horseTwo["EquipmentIntentAddedFromLast"]));
            Assert.True(Convert.ToBoolean(horseTwo["EquipmentIntentChangedFromLast"]));
            Assert.False(Convert.ToBoolean(horseTwo["EquipmentIntentRemovedFromLast"]));

            // Race 3, 72 days later: horse 1 has a 60+ day layoff with trainer
            // 100, and trainer 100 already has one first-headgear winner from
            // race 2. Race-3 features see trainer 100's first-headgear record.
            var dayThree = dayTwo.AddDays(72);
            var raceThree = new List<Dictionary<string, object?>>
            {
                Runner(3, 1, 1, dayThree, jockeyId: 201, trainerId: 100, headgear: "Blinkers", earlyPosition: 1),
                Runner(3, 7, 2, dayThree, jockeyId: 207, trainerId: 105, headgear: null, earlyPosition: 4),
                Runner(3, 8, 3, dayThree, jockeyId: 208, trainerId: 106, headgear: null, earlyPosition: 5),
                Runner(3, 9, 4, dayThree, jockeyId: 209, trainerId: 107, headgear: null, earlyPosition: 4)
            };
            processRace.Invoke(state, new object?[] { raceThree, true, true });
            var thirdHorseOne = raceThree[0];
            Assert.Equal(1, Convert.ToInt32(thirdHorseOne["EquipmentIntentTrainerFirstHeadgearStarts"]));
            Assert.Equal(2f / 11f, Convert.ToSingle(thirdHorseOne["EquipmentIntentTrainerFirstHeadgearWinRate"]), 4);
            Assert.Equal(4f / 11f, Convert.ToSingle(thirdHorseOne["EquipmentIntentTrainerFirstHeadgearPlaceRate"]), 4);
            // Blinkers return after being absent for one run.
            Assert.True(Convert.ToBoolean(thirdHorseOne["EquipmentIntentReturning"]));
            Assert.True(Convert.ToBoolean(thirdHorseOne["EquipmentIntentAddedFromLast"]));

            // Race 4: trainer 100's layoff-60 record from race 3 is now visible,
            // and horse 1 has a new jockey.
            var raceFour = new List<Dictionary<string, object?>>
            {
                Runner(4, 1, 2, dayThree.AddDays(20), jockeyId: 210, trainerId: 100, headgear: "Blinkers", earlyPosition: 4),
                Runner(4, 10, 1, dayThree.AddDays(20), jockeyId: 211, trainerId: 108, headgear: null, earlyPosition: 1),
                Runner(4, 11, 3, dayThree.AddDays(20), jockeyId: 212, trainerId: 109, headgear: null, earlyPosition: 4),
                Runner(4, 12, 4, dayThree.AddDays(20), jockeyId: 213, trainerId: 110, headgear: null, earlyPosition: 5)
            };
            processRace.Invoke(state, new object?[] { raceFour, true, true });
            var fourthHorseOne = raceFour[0];
            Assert.Equal(1, Convert.ToInt32(fourthHorseOne["EquipmentIntentTrainerLayoff60Starts"]));
            Assert.Equal(2f / 11f, Convert.ToSingle(fourthHorseOne["EquipmentIntentTrainerLayoff60WinRate"]), 4);
            Assert.Equal(4f / 11f, Convert.ToSingle(fourthHorseOne["EquipmentIntentTrainerLayoff60PlaceRate"]), 4);
            Assert.False(Convert.ToBoolean(fourthHorseOne["JockeyIntentRetainedFromLast"]));
            Assert.True(Convert.ToBoolean(fourthHorseOne["JockeyIntentChangedFromLast"]));
            // Jockey 210 has no prior ride history.
            Assert.False(Convert.ToBoolean(fourthHorseOne["JockeyStyleHasHistory"]));
        }

        private static (object State, MethodInfo ProcessRace) CreateState()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] = "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(
                        FeatureBlocks.Pace | FeatureBlocks.JockeyEquipmentIntent)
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
            int jockeyId,
            int trainerId,
            string? headgear,
            int earlyPosition)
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
                ["TrainerId"] = trainerId,
                ["JockeyId"] = jockeyId,
                ["SaddleclothNumber"] = horseId,
                ["Draw"] = horseId,
                ["Age"] = 5,
                ["WeightLbs"] = 126,
                ["WeightText"] = "9-0",
                ["OfficialRating"] = 70,
                ["Headgear"] = headgear,
                ["EarlyPosition"] = earlyPosition,
                ["HeldUp"] = false,
                ["Keen"] = false,
                ["SlowStart"] = false,
                ["RunStyleTroubleInRunning"] = false,
                ["RunStyleJumpError"] = false,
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
                ["TrainerName"] = $"Trainer {trainerId}",
                ["JockeyName"] = $"Jockey {jockeyId}",
                ["CourseName"] = "Course 1"
            };
        }
    }
}

