using System;
using System.Collections.Generic;
using System.Reflection;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class MarketAdjustedConnectionsTests
    {
        private const double PriorExpectedWins = 10d;
        private const double RoiPriorStarts = 20d;

        [Fact]
        public void BlockIsInDefaultSchemaAndCatalogKeysAreGated()
        {
            Assert.True(FeatureBlocks.Default.HasFlag(FeatureBlocks.MarketAdjustedConnections));
            Assert.True(FeatureBlockNames.All.HasFlag(FeatureBlocks.MarketAdjustedConnections));
            Assert.True(FeatureBlockNames.Parse("all").HasFlag(FeatureBlocks.MarketAdjustedConnections));
            Assert.Equal(
                FeatureBlocks.MarketAdjustedConnections,
                FeatureBlockNames.Parse("marketadjusted"));
            Assert.Equal(
                FeatureBlocks.MarketAdjustedConnections,
                FeatureBlockNames.Parse("connections"));
            Assert.Equal(
                FeatureBlocks.MarketAdjustedConnections,
                FeatureBlockNames.Parse("ae"));
            Assert.Equal(
                "MarketAdjustedConnections",
                FeatureBlockNames.Format(FeatureBlocks.MarketAdjustedConnections));
            Assert.Contains(
                FeatureBlocks.MarketAdjustedConnections,
                FeatureBlockNames.IndividualBlocks());

            Assert.Equal(44, FeatureBlockCatalog.MarketAdjustedConnections.Length);
            foreach (var key in FeatureBlockCatalog.MarketAdjustedConnections)
            {
                Assert.False(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.Pace | FeatureBlocks.TrainerForm | FeatureBlocks.MarketMovement));
                Assert.True(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.MarketAdjustedConnections));
                Assert.True(HyperparameterTrainer.IsFeatureInBlock(
                    key,
                    FeatureBlocks.MarketAdjustedConnections));
                Assert.False(HyperparameterTrainer.IsFeatureInBlock(key, FeatureBlocks.TrainerForm));
                // Derived from prior market probabilities, so market-blind
                // ensemble members must mask these columns.
                Assert.True(HyperparameterTrainer.IsMarketFeatureKey(key));
                Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
            }
        }

        [Fact]
        public void FeaturesUseOnlyPriorPricedResultsAndBayesianShrinkage()
        {
            var (state, processRace) = CreateState();
            const float winRate = 0.5f;
            float expectedAeOneWin = ShrunkAe(1, winRate);
            float expectedWaeOneWin = ShrunkWae(1, winRate);
            float expectedRoiOneWin = ShrunkRoi(1d / winRate - 1d, 1);

            // Race 1: trainer 100 / jockey 200 win at even money.
            var raceOne = new List<Dictionary<string, object?>>
            {
                Runner(1, 1, 1, 100, 200, new DateTime(2024, 1, 1), anchor: 2.0m),
                Runner(1, 2, 2, 101, 201, new DateTime(2024, 1, 1), anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceOne, true, true });

            // The current race's result cannot enter its own features.
            AssertWindowFeatures(raceOne[0], "MarketAdjustedTrainer", 0, 1f, 0f, 0f);
            AssertWindowFeatures(raceOne[0], "MarketAdjustedJockey", 0, 1f, 0f, 0f);
            AssertWindowFeatures(raceOne[0], "MarketAdjustedTrainerJockey", 0, 1f, 0f, 0f);
            Assert.Equal(1f, Convert.ToSingle(raceOne[0]["MarketAdjustedTrainerCourseAe"]), 4);
            Assert.Equal(1f, Convert.ToSingle(raceOne[0]["MarketAdjustedJockeyGoingAe"]), 4);

            // Race 2: same trainer, different jockey, and the trainer loses.
            var raceTwo = new List<Dictionary<string, object?>>
            {
                Runner(2, 3, 2, 100, 202, new DateTime(2024, 1, 2), anchor: 2.0m),
                Runner(2, 4, 1, 103, 203, new DateTime(2024, 1, 2), anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceTwo, true, true });

            var trainerRow = raceTwo[0];
            AssertWindowFeatures(
                trainerRow,
                "MarketAdjustedTrainer",
                1,
                expectedAeOneWin,
                expectedWaeOneWin,
                expectedRoiOneWin);
            AssertWindowFeatures(trainerRow, "MarketAdjustedJockey", 0, 1f, 0f, 0f);
            AssertWindowFeatures(trainerRow, "MarketAdjustedTrainerJockey", 0, 1f, 0f, 0f);
            Assert.Equal(expectedAeOneWin, Convert.ToSingle(trainerRow["MarketAdjustedTrainerCourseAe"]), 4);
            Assert.Equal(expectedAeOneWin, Convert.ToSingle(trainerRow["MarketAdjustedTrainerGoingAe"]), 4);
            Assert.Equal(expectedAeOneWin, Convert.ToSingle(trainerRow["MarketAdjustedTrainerDistanceAe"]), 4);
            Assert.Equal(expectedAeOneWin, Convert.ToSingle(trainerRow["MarketAdjustedTrainerClassAe"]), 4);

            // Race 3: original trainer/jockey pair. Trainer now has one win
            // and one loss from two even-money starts; the pair and jockey
            // 200 still have only the race-one win.
            var raceThree = new List<Dictionary<string, object?>>
            {
                Runner(3, 5, 1, 100, 200, new DateTime(2024, 1, 3), anchor: 2.0m),
                Runner(3, 6, 2, 104, 204, new DateTime(2024, 1, 3), anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceThree, true, true });

            var thirdRow = raceThree[0];
            AssertWindowFeatures(thirdRow, "MarketAdjustedTrainer", 2, 1f, 0f, 0f);
            AssertWindowFeatures(
                thirdRow,
                "MarketAdjustedJockey",
                1,
                expectedAeOneWin,
                expectedWaeOneWin,
                expectedRoiOneWin);
            AssertWindowFeatures(
                thirdRow,
                "MarketAdjustedTrainerJockey",
                1,
                expectedAeOneWin,
                expectedWaeOneWin,
                expectedRoiOneWin);
            Assert.Equal(1f, Convert.ToSingle(thirdRow["MarketAdjustedTrainerCourseAe"]), 4);
            Assert.Equal(1f, Convert.ToSingle(thirdRow["MarketAdjustedTrainerClassAe"]), 4);
        }

        [Fact]
        public void RollingWindowsExpireIndependently()
        {
            var (state, processRace) = CreateState();

            var raceOne = new List<Dictionary<string, object?>>
            {
                Runner(1, 1, 1, 100, 200, new DateTime(2024, 1, 1), anchor: 2.0m),
                Runner(1, 2, 2, 101, 201, new DateTime(2024, 1, 1), anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceOne, true, true });

            // 91 days later: race one has left the 90-day window but is still
            // inside the 365/1095-day windows.
            var raceTwo = new List<Dictionary<string, object?>>
            {
                Runner(2, 3, 2, 100, 202, new DateTime(2024, 4, 1), anchor: 2.0m),
                Runner(2, 4, 1, 103, 203, new DateTime(2024, 4, 1), anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceTwo, true, true });
            AssertWindowRange(raceTwo[0], "MarketAdjustedTrainer", 90, 0, 1f, 0f, 0f);
            AssertWindowRange(raceTwo[0], "MarketAdjustedTrainer", 365, 1, ShrunkAe(1, 0.5f), ShrunkWae(1, 0.5f), ShrunkRoi(1d, 1));
            AssertWindowRange(raceTwo[0], "MarketAdjustedTrainer", 1095, 1, ShrunkAe(1, 0.5f), ShrunkWae(1, 0.5f), ShrunkRoi(1d, 1));

            // Another 91 days: both earlier starts remain in 365/1095 only.
            var raceThree = new List<Dictionary<string, object?>>
            {
                Runner(3, 5, 2, 100, 203, new DateTime(2024, 7, 1), anchor: 2.0m),
                Runner(3, 6, 1, 104, 204, new DateTime(2024, 7, 1), anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceThree, true, true });
            AssertWindowRange(raceThree[0], "MarketAdjustedTrainer", 90, 0, 1f, 0f, 0f);
            AssertWindowRange(raceThree[0], "MarketAdjustedTrainer", 365, 2, 1f, 0f, 0f);
            AssertWindowRange(raceThree[0], "MarketAdjustedTrainer", 1095, 2, 1f, 0f, 0f);

            // 2025-01-02: race one is now 367 days old, race two 276 days,
            // race three 185 days. 365d keeps losses 2+3; 1095d keeps all
            // three starts (one win, two losses).
            var raceFour = new List<Dictionary<string, object?>>
            {
                Runner(4, 7, 2, 100, 200, new DateTime(2025, 1, 2), anchor: 2.0m),
                Runner(4, 8, 1, 105, 205, new DateTime(2025, 1, 2), anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceFour, true, true });

            var row = raceFour[0];
            AssertWindowRange(row, "MarketAdjustedTrainer", 90, 0, 1f, 0f, 0f);
            AssertWindowRange(
                row,
                "MarketAdjustedTrainer",
                365,
                2,
                ShrunkAe(0, 1f),
                ShrunkWae(0, 1f),
                ShrunkRoi(-2d, 2));
            AssertWindowRange(
                row,
                "MarketAdjustedTrainer",
                1095,
                3,
                ShrunkAe(1, 1.5f),
                ShrunkWae(1, 1.5f),
                ShrunkRoi(-1d, 3));

            // Jockey 200 and the trainer-jockey pair only have race one, now
            // outside 90/365 but inside 1095 days.
            foreach (var prefix in new[] { "MarketAdjustedJockey", "MarketAdjustedTrainerJockey" })
            {
                AssertWindowRange(row, prefix, 90, 0, 1f, 0f, 0f);
                AssertWindowRange(row, prefix, 365, 0, 1f, 0f, 0f);
                AssertWindowRange(
                    row,
                    prefix,
                    1095,
                    1,
                    ShrunkAe(1, 0.5f),
                    ShrunkWae(1, 0.5f),
                    ShrunkRoi(1d, 1));
            }
        }

        [Fact]
        public void SegmentFeaturesUseMatchingContextAndIgnoreIncompleteMarkets()
        {
            var (state, processRace) = CreateState();

            // Partial market book: only one of two runners is priced, so
            // neither runner may update expected wins.
            var partialMarketRace = new List<Dictionary<string, object?>>
            {
                Runner(1, 1, 1, 100, 200, new DateTime(2024, 1, 1), anchor: null),
                Runner(1, 2, 2, 101, 201, new DateTime(2024, 1, 1), anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { partialMarketRace, true, true });

            var raceOne = new List<Dictionary<string, object?>>
            {
                Runner(
                    2, 3, 1, 100, 200, new DateTime(2024, 1, 2),
                    courseId: 1, going: "Good", distanceYards: 1760, classVal: 3, anchor: 2.0m),
                Runner(
                    2, 4, 2, 101, 201, new DateTime(2024, 1, 2),
                    courseId: 1, going: "Good", distanceYards: 1760, classVal: 3, anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceOne, true, true });
            AssertWindowFeatures(raceOne[0], "MarketAdjustedTrainer", 0, 1f, 0f, 0f);

            float expectedAe = ShrunkAe(1, 0.5f);

            // Different course, going, distance band and class: the overall
            // trainer figure applies but none of the split figures match.
            var raceTwo = new List<Dictionary<string, object?>>
            {
                Runner(
                    3, 5, 2, 100, 202, new DateTime(2024, 1, 3),
                    courseId: 2, going: "Soft", distanceYards: 3520, classVal: 4, anchor: 2.0m),
                Runner(
                    3, 6, 1, 103, 203, new DateTime(2024, 1, 3),
                    courseId: 2, going: "Soft", distanceYards: 3520, classVal: 4, anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceTwo, true, true });
            AssertWindowRange(raceTwo[0], "MarketAdjustedTrainer", 365, 1, expectedAe, ShrunkWae(1, 0.5f), ShrunkRoi(1d, 1));
            Assert.Equal(1f, Convert.ToSingle(raceTwo[0]["MarketAdjustedTrainerCourseAe"]), 4);
            Assert.Equal(1f, Convert.ToSingle(raceTwo[0]["MarketAdjustedTrainerGoingAe"]), 4);
            Assert.Equal(1f, Convert.ToSingle(raceTwo[0]["MarketAdjustedTrainerDistanceAe"]), 4);
            Assert.Equal(1f, Convert.ToSingle(raceTwo[0]["MarketAdjustedTrainerClassAe"]), 4);

            // Back at the original context: overall trainer has two starts
            // (A/E 1.0), while each matching split still reflects only the
            // race-one win. Jockey 200 likewise only has its race-one start.
            var raceThree = new List<Dictionary<string, object?>>
            {
                Runner(
                    4, 7, 2, 100, 200, new DateTime(2024, 1, 4),
                    courseId: 1, going: "Good", distanceYards: 1760, classVal: 3, anchor: 2.0m),
                Runner(
                    4, 8, 1, 104, 204, new DateTime(2024, 1, 4),
                    courseId: 1, going: "Good", distanceYards: 1760, classVal: 3, anchor: 2.0m)
            };
            processRace.Invoke(state, new object?[] { raceThree, true, true });
            var thirdRow = raceThree[0];
            AssertWindowFeatures(thirdRow, "MarketAdjustedTrainer", 2, 1f, 0f, 0f);

            Assert.Equal(expectedAe, Convert.ToSingle(thirdRow["MarketAdjustedTrainerCourseAe"]), 4);
            Assert.Equal(expectedAe, Convert.ToSingle(thirdRow["MarketAdjustedTrainerGoingAe"]), 4);
            Assert.Equal(expectedAe, Convert.ToSingle(thirdRow["MarketAdjustedTrainerDistanceAe"]), 4);
            Assert.Equal(expectedAe, Convert.ToSingle(thirdRow["MarketAdjustedTrainerClassAe"]), 4);

            AssertWindowRange(thirdRow, "MarketAdjustedJockey", 365, 1, expectedAe, ShrunkWae(1, 0.5f), ShrunkRoi(1d, 1));
            Assert.Equal(expectedAe, Convert.ToSingle(thirdRow["MarketAdjustedJockeyCourseAe"]), 4);
            Assert.Equal(expectedAe, Convert.ToSingle(thirdRow["MarketAdjustedJockeyGoingAe"]), 4);
            Assert.Equal(expectedAe, Convert.ToSingle(thirdRow["MarketAdjustedJockeyDistanceAe"]), 4);
            Assert.Equal(expectedAe, Convert.ToSingle(thirdRow["MarketAdjustedJockeyClassAe"]), 4);
        }

        private static (object State, MethodInfo ProcessRace) CreateState()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] = "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(FeatureBlocks.MarketAdjustedConnections)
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
            int trainerId,
            int jockeyId,
            DateTime date,
            int courseId = 1,
            string going = "Good",
            int distanceYards = 1760,
            int classVal = 3,
            decimal? anchor = 2.0m)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["RaceId"] = raceId,
                ["HorseId"] = horseId,
                ["CourseId"] = courseId,
                ["RaceDate"] = date.Date.AddHours(13),
                ["ScheduledOff"] = new TimeSpan(13, 0, 0),
                ["ActualOff"] = new TimeSpan(13, 0, 0),
                ["Title"] = "Test Race",
                ["RaceType"] = "Handicap",
                ["Class"] = classVal,
                ["AgeRestriction"] = "3yo+",
                ["Surface"] = "Turf",
                ["Going"] = going,
                ["DistanceYards"] = distanceYards,
                ["DistanceText"] = distanceYards == 1760 ? "1m" : "2m",
                ["RunnerCount"] = 2,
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
                ["MarketAnchorPrice"] = anchor,
                ["Purse"] = 1000m,
                ["HorseName"] = $"Horse {horseId}",
                ["TrainerName"] = $"Trainer {trainerId}",
                ["JockeyName"] = $"Jockey {jockeyId}",
                ["CourseName"] = $"Course {courseId}"
            };
        }

        private static float ShrunkAe(int actualWins, double expectedWins) =>
            (float)((actualWins + PriorExpectedWins) / (expectedWins + PriorExpectedWins));

        private static float ShrunkWae(double actualWins, double expectedWins) =>
            (float)(expectedWins * (actualWins - expectedWins) / (expectedWins + PriorExpectedWins));

        private static float ShrunkRoi(double profit, int starts) =>
            (float)(profit / (starts + RoiPriorStarts));

        private static void AssertWindowFeatures(
            Dictionary<string, object?> row,
            string prefix,
            int expectedStarts,
            float expectedAe,
            float expectedWae,
            float expectedRoi)
        {
            foreach (var suffix in new[] { "90d", "365d", "1095d" })
            {
                Assert.Equal(
                    expectedStarts,
                    Convert.ToInt32(row[$"{prefix}Starts{suffix}"]));
                Assert.Equal(expectedAe, Convert.ToSingle(row[$"{prefix}Ae{suffix}"]), 4);
                Assert.Equal(
                    expectedWae,
                    Convert.ToSingle(row[$"{prefix}WinsAboveExpected{suffix}"]), 4);
                Assert.Equal(expectedRoi, Convert.ToSingle(row[$"{prefix}Roi{suffix}"]), 4);
            }
        }

        private static void AssertWindowRange(
            Dictionary<string, object?> row,
            string prefix,
            int days,
            int expectedStarts,
            float expectedAe,
            float expectedWae,
            float expectedRoi)
        {
            string suffix = $"{days}d";
            Assert.Equal(expectedStarts, Convert.ToInt32(row[$"{prefix}Starts{suffix}"]));
            Assert.Equal(expectedAe, Convert.ToSingle(row[$"{prefix}Ae{suffix}"]), 4);
            Assert.Equal(
                expectedWae,
                Convert.ToSingle(row[$"{prefix}WinsAboveExpected{suffix}"]), 4);
            Assert.Equal(expectedRoi, Convert.ToSingle(row[$"{prefix}Roi{suffix}"]), 4);
        }
    }
}
