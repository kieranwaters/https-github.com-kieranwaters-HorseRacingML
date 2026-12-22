using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class TrainingPerformanceTests
    {
        [Fact]
        public void ExternalSnapshotLoadersAreOnlyRequiredByTheirEnabledBlocks()
        {
            Assert.False(ExternalMarketFeatureLookup.RequiresMarketBookSnapshots(FeatureBlocks.Pace));
            Assert.False(ExternalMarketFeatureLookup.RequiresBookmakerOddsSnapshots(FeatureBlocks.Pace));
            Assert.False(ExternalMarketFeatureLookup.RequiresRunnerRatingSnapshots(FeatureBlocks.Pace));

            Assert.True(ExternalMarketFeatureLookup.RequiresMarketBookSnapshots(FeatureBlocks.MarketBook));
            Assert.True(ExternalMarketFeatureLookup.RequiresMarketBookSnapshots(FeatureBlocks.MarketLiquidity));
            Assert.True(ExternalMarketFeatureLookup.RequiresBookmakerOddsSnapshots(FeatureBlocks.BookmakerOddsPanel));
            Assert.True(ExternalMarketFeatureLookup.RequiresRunnerRatingSnapshots(FeatureBlocks.IndependentRatings));
        }

        [Fact]
        public void DisabledBlocksSkipFeatureCalculationAndBlockSpecificState()
        {
            var (state, processRace) = CreateState(FeatureBlocks.Pace);

            var raceOne = CreateRace(raceId: 1, day: 1);
            processRace.Invoke(state, new object?[] { raceOne, true, true });

            var raceTwo = CreateRace(raceId: 2, day: 2);
            processRace.Invoke(state, new object?[] { raceTwo, true, true });

            var runner = raceTwo[0];
            Assert.DoesNotContain("FormLastRunNonFinisher", runner.Keys);
            Assert.DoesNotContain("TroubleHasHistory", runner.Keys);
            Assert.DoesNotContain("DeepFormH2HWins", runner.Keys);
            Assert.DoesNotContain("MarketAdjustedTrainerAe90d", runner.Keys);
            Assert.Equal(0, GetCollectionCount(state, "_headToHead"));
            Assert.Equal(0, GetCollectionCount(state, "_trainerMarketSkill"));
        }

        [Fact]
        public void FullSchemaStateStillBuildsAllBlocksForLiveCompatibility()
        {
            var (state, processRace) = CreateFullSchemaState();

            var raceOne = CreateRace(raceId: 1, day: 1);
            processRace.Invoke(state, new object?[] { raceOne, true, true });

            var raceTwo = CreateRace(raceId: 2, day: 2);
            processRace.Invoke(state, new object?[] { raceTwo, true, true });

            var runner = raceTwo[0];
            Assert.Contains("FormLastRunNonFinisher", runner.Keys);
            Assert.Contains("TroubleHasHistory", runner.Keys);
            Assert.Contains("DeepFormH2HWins", runner.Keys);
            Assert.Contains("MarketAdjustedTrainerAe90d", runner.Keys);
        }

        [Fact]
        public void SpoolSkipsDisabledBlockColumnsButKeepsCoreAndEncoderColumns()
        {
            var spoolType = typeof(HyperparameterTrainer).GetNestedType(
                "PreparedRaceSpool",
                BindingFlags.NonPublic);
            Assert.NotNull(spoolType);
            var spool = Activator.CreateInstance(
                spoolType!,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                args: new object?[] { FeatureBlocks.Pace | FeatureBlocks.MarketMovement },
                culture: null);
            Assert.NotNull(spool);
            try
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["CareerStarts"] = 2,
                    ["FinishPos"] = (short)1,
                    ["MarketMoveLowMissing"] = false,
                    ["FormLastRunNonFinisher"] = false,
                    ["DeepFormH2HWins"] = 1,
                    ["TrainerWinRate"] = 0.2f
                };
                var race = new HyperparameterTrainer.TrainingDataset.PreparedDataset.PreparedRace(
                    1,
                    new List<Dictionary<string, object?>> { row });

                spoolType!.GetMethod("WriteRace")!.Invoke(spool, new object?[] { race });
                var races = (IEnumerable)spoolType.GetMethod("ReadRaces")!.Invoke(spool, null)!;
                HyperparameterTrainer.TrainingDataset.PreparedDataset.PreparedRace? replayed = null;
                foreach (var item in races)
                {
                    replayed = (HyperparameterTrainer.TrainingDataset.PreparedDataset.PreparedRace)item;
                }

                Assert.NotNull(replayed);
                var replayedRow = replayed!.Rows[0];
                Assert.True(replayedRow.ContainsKey("CareerStarts"));
                Assert.True(replayedRow.ContainsKey("FinishPos"));
                Assert.True(replayedRow.ContainsKey("MarketMoveLowMissing"));
                Assert.False(replayedRow.ContainsKey("FormLastRunNonFinisher"));
                Assert.False(replayedRow.ContainsKey("DeepFormH2HWins"));
                Assert.False(replayedRow.ContainsKey("TrainerWinRate"));
            }
            finally
            {
                (spool as IDisposable)?.Dispose();
            }
        }

        private static int GetCollectionCount(object state, string fieldName)
        {
            var field = state.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            return (int)field!.FieldType.GetProperty("Count")!.GetValue(field.GetValue(state))!;
        }

        private static (object State, MethodInfo ProcessRace) CreateState(FeatureBlocks blocks)
        {
            var trainer = CreateTrainer(blocks);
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

        private static (object State, MethodInfo ProcessRace) CreateFullSchemaState()
        {
            var trainer = CreateTrainer(FeatureBlocks.Pace);
            var stateType = typeof(HyperparameterTrainer).GetNestedType(
                "FeatureEngineeringState",
                BindingFlags.NonPublic);
            Assert.NotNull(stateType);
            var ctor = stateType!.GetConstructors(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(candidate => candidate.GetParameters().Length == 5);
            var state = ctor.Invoke(new object?[]
            {
                trainer,
                null,
                null,
                null,
                FeatureBlockNames.All
            });
            Assert.NotNull(state);
            var processRace = stateType.GetMethod(
                "ProcessRace",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(processRace);
            return (state!, processRace!);
        }

        private static HyperparameterTrainer CreateTrainer(FeatureBlocks blocks)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] =
                        "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(blocks)
                })
                .Build();
            return new HyperparameterTrainer(configuration);
        }

        private static List<Dictionary<string, object?>> CreateRace(int raceId, int day)
        {
            return new List<Dictionary<string, object?>>
            {
                CreateRunner(raceId, horseId: 1, finishPos: 1, day: day),
                CreateRunner(raceId, horseId: 2, finishPos: 2, day: day)
            };
        }

        private static Dictionary<string, object?> CreateRunner(
            int raceId,
            int horseId,
            short finishPos,
            int day)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["RaceId"] = raceId,
                ["HorseId"] = horseId,
                ["CourseId"] = 1,
                ["HorseName"] = $"Horse {horseId}",
                ["CourseName"] = "Ascot",
                ["CourseCountry"] = "GB",
                ["RaceDate"] = new DateTime(2024, 1, day, 13, 0, 0),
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
                ["FinishPos"] = finishPos,
                ["OutcomeCode"] = null,
                ["DistanceBeatenText"] = finishPos == 1 ? null : "2",
                ["DistanceBeatenLengths"] = finishPos == 1 ? null : 2m,
                ["Comment"] = finishPos == 1
                    ? "Led, ridden out"
                    : "Hampered approaching 2f out, stayed on",
                ["SP_Fraction"] = null,
                ["SP_Decimal"] = 4.0m,
                ["OpeningFraction"] = horseId == 1 ? "3/1" : "5/1",
                ["TouchedHighFraction"] = null,
                ["TouchedLowFraction"] = null,
                ["MarketAnchorPrice"] = 2.0m,
                ["Purse"] = 1000m
            };
        }
    }
}
