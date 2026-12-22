using System;
using System.Collections.Generic;
using System.Reflection;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class TripAdjustedPerformanceTests
    {
        [Fact]
        public void BlockIsOptInAndCatalogKeysAreGated()
        {
            Assert.False(FeatureBlocks.Default.HasFlag(FeatureBlocks.TripAdjustedPerformance));
            Assert.True(FeatureBlockNames.All.HasFlag(FeatureBlocks.TripAdjustedPerformance));
            Assert.True(FeatureBlockNames.Parse("all").HasFlag(FeatureBlocks.TripAdjustedPerformance));
            Assert.Equal(
                FeatureBlocks.TripAdjustedPerformance,
                FeatureBlockNames.Parse("performance"));
            Assert.Equal(
                FeatureBlocks.TripAdjustedPerformance,
                FeatureBlockNames.Parse("trip"));
            Assert.Equal(
                "TripAdjustedPerformance",
                FeatureBlockNames.Format(FeatureBlocks.TripAdjustedPerformance));
            Assert.Contains(
                FeatureBlocks.TripAdjustedPerformance,
                FeatureBlockNames.IndividualBlocks());

            Assert.Equal(12, FeatureBlockCatalog.TripAdjustedPerformance.Length);
            foreach (var key in FeatureBlockCatalog.TripAdjustedPerformance)
            {
                Assert.True(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.TripAdjustedPerformance));
                Assert.False(HyperparameterTrainer.IsFeatureEnabled(
                    key,
                    FeatureBlocks.Pace | FeatureBlocks.TrainerForm | FeatureBlocks.FormContext));
                Assert.True(HyperparameterTrainer.IsFeatureInBlock(
                    key,
                    FeatureBlocks.TripAdjustedPerformance));
                Assert.False(HyperparameterTrainer.IsFeatureInBlock(key, FeatureBlocks.FormContext));
                Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
                Assert.False(HyperparameterTrainer.IsMarketFeatureKey(key));
            }
        }

        [Fact]
        public void RatingAppliesTripContextAdjustmentsAndExcludesNonFinishers()
        {
            float? adjusted = HyperparameterTrainer.ComputeTripAdjustedPerformanceRating(
                finish: 2,
                runnerCount: 5,
                normFinish: 0.75f,
                beatenLengths: 10f,
                beatenLengthsKnown: true,
                distanceYards: 1760f,
                hasSectional: false,
                sectionalLast3FPercentile: 0f,
                sectionalFinishSpeedPct: 0f,
                sectionalClosingPositionNorm: 0f,
                troubleInRunning: true,
                jumpError: true,
                slowStart: true,
                keen: true,
                earlyPosition: EarlyPosition.Pressed,
                heldUp: false,
                contestedRacePace: true,
                goingOrdinal: 4,
                classVal: 1,
                weightMissing: false,
                weightDiffFromMean: 10f,
                drawMissing: false,
                drawBias: -0.1f);

            // 0.75 base - 0.05 margin + 0.06 hard-luck trouble + 0.025 jump
            // + 0.015 slow start - 0.015 keen + 0.025 contested pace
            // - 0.016 soft going + 0.03 class 1 + 0.02 top weight + 0.025
            // overcoming an unfavourable draw = 0.869.
            Assert.NotNull(adjusted);
            Assert.Equal(0.869f, adjusted!.Value, 3);

            float? sectional = HyperparameterTrainer.ComputeTripAdjustedPerformanceRating(
                finish: 3,
                runnerCount: 4,
                normFinish: 1f / 3f,
                beatenLengths: 0f,
                beatenLengthsKnown: false,
                distanceYards: 1760f,
                hasSectional: true,
                sectionalLast3FPercentile: 0.9f,
                sectionalFinishSpeedPct: 108f,
                sectionalClosingPositionNorm: 0.9f,
                troubleInRunning: false,
                jumpError: false,
                slowStart: false,
                keen: false,
                earlyPosition: EarlyPosition.Midfield,
                heldUp: false,
                contestedRacePace: false,
                goingOrdinal: 2,
                classVal: 3,
                weightMissing: true,
                weightDiffFromMean: 0f,
                drawMissing: true,
                drawBias: 0f);

            // 1/3 base + 0.048 percentile + 0.012 finishing speed + 0.016
            // closing position = 0.40933.
            Assert.NotNull(sectional);
            Assert.Equal(0.40933f, sectional!.Value, 4);

            Assert.Null(HyperparameterTrainer.ComputeTripAdjustedPerformanceRating(
                finish: null,
                runnerCount: 4,
                normFinish: 0f,
                beatenLengths: 0f,
                beatenLengthsKnown: false,
                distanceYards: 1760f,
                hasSectional: true,
                sectionalLast3FPercentile: 1f,
                sectionalFinishSpeedPct: 110f,
                sectionalClosingPositionNorm: 1f,
                troubleInRunning: true,
                jumpError: false,
                slowStart: false,
                keen: false,
                earlyPosition: EarlyPosition.Rear,
                heldUp: true,
                contestedRacePace: false,
                goingOrdinal: 2,
                classVal: 3,
                weightMissing: false,
                weightDiffFromMean: 0f,
                drawMissing: false,
                drawBias: 0f));

            float? clipped = HyperparameterTrainer.ComputeTripAdjustedPerformanceRating(
                finish: 1,
                runnerCount: 4,
                normFinish: 1f,
                beatenLengths: 0f,
                beatenLengthsKnown: true,
                distanceYards: 1760f,
                hasSectional: true,
                sectionalLast3FPercentile: 0.9f,
                sectionalFinishSpeedPct: 108f,
                sectionalClosingPositionNorm: 0.9f,
                troubleInRunning: false,
                jumpError: false,
                slowStart: false,
                keen: false,
                earlyPosition: EarlyPosition.Led,
                heldUp: false,
                contestedRacePace: true,
                goingOrdinal: 2,
                classVal: 1,
                weightMissing: false,
                weightDiffFromMean: 10f,
                drawMissing: false,
                drawBias: -0.1f);
            Assert.Equal(1f, clipped);
        }

        [Fact]
        public void FeaturesUseOnlyPriorCompletedRatingsAndBuildRollingSummaries()
        {
            var (state, processRace) = CreateState();

            // Race 1 (4 runners): winner, second beaten 4l, third with a
            // strong sectional profile, and a non-finisher.
            var raceOne = new List<Dictionary<string, object?>>
            {
                Runner(1, 1, 1, new DateTime(2024, 1, 1), beatenLengths: null),
                Runner(1, 2, 2, new DateTime(2024, 1, 1), beatenLengths: 4m),
                Runner(1, 3, 3, new DateTime(2024, 1, 1), beatenLengths: 8m, strongSectionals: true),
                Runner(1, 4, null, new DateTime(2024, 1, 1), beatenLengths: null)
            };
            processRace.Invoke(state, new object?[] { raceOne, true, true });

            // The current race's result, beaten margin, sectionals and
            // non-finish must not enter its own feature vector.
            foreach (var row in raceOne)
            {
                Assert.False(Convert.ToBoolean(row["TripAdjustedPerformanceHasHistory"]));
                Assert.Equal(0, Convert.ToInt32(row["TripAdjustedPerformanceStarts"]));
                Assert.Equal(0.5f, Convert.ToSingle(row["TripAdjustedPerformanceLast"]), 4);
                Assert.Equal(0.5f, Convert.ToSingle(row["TripAdjustedPerformanceAvgLast5"]), 4);
                Assert.Equal(0.5f, Convert.ToSingle(row["TripAdjustedPerformanceConsistencyLast5"]), 4);
            }

            // Expected ratings for race one.
            float winnerRating = 1f;
            float secondRating = 2f / 3f - 0.02f;
            float thirdRating = 1f / 3f - 0.04f + 0.048f + 0.012f + 0.016f;

            // Race 2: same four horses at a longer distance (16f), so beaten
            // lengths are spread over more furlongs. The non-finisher from
            // race one now gets its first completed rating.
            var raceTwoDate = new DateTime(2024, 1, 2);
            var raceTwo = new List<Dictionary<string, object?>>
            {
                Runner(2, 1, 3, raceTwoDate, beatenLengths: 8m, distanceYards: 3520),
                Runner(2, 2, 1, raceTwoDate, beatenLengths: null, distanceYards: 3520),
                Runner(2, 3, 2, raceTwoDate, beatenLengths: 4m, distanceYards: 3520),
                Runner(2, 4, 4, raceTwoDate, beatenLengths: 12m, distanceYards: 3520)
            };
            processRace.Invoke(state, new object?[] { raceTwo, true, true });

            var horseOneAfterOne = raceTwo[0];
            Assert.True(Convert.ToBoolean(horseOneAfterOne["TripAdjustedPerformanceHasHistory"]));
            Assert.Equal(1, Convert.ToInt32(horseOneAfterOne["TripAdjustedPerformanceStarts"]));
            Assert.Equal(winnerRating, Convert.ToSingle(horseOneAfterOne["TripAdjustedPerformanceLast"]), 4);
            Assert.Equal(winnerRating, Convert.ToSingle(horseOneAfterOne["TripAdjustedPerformanceAvgLast3"]), 4);
            Assert.Equal(winnerRating, Convert.ToSingle(horseOneAfterOne["TripAdjustedPerformanceAvgLast10"]), 4);
            Assert.Equal(winnerRating, Convert.ToSingle(horseOneAfterOne["TripAdjustedPerformanceBestLast5"]), 4);
            Assert.Equal(winnerRating, Convert.ToSingle(horseOneAfterOne["TripAdjustedPerformanceWorstLast5"]), 4);
            Assert.Equal(1f, Convert.ToSingle(horseOneAfterOne["TripAdjustedPerformanceConsistencyLast5"]), 4);

            var horseTwoAfterOne = raceTwo[1];
            Assert.Equal(1, Convert.ToInt32(horseTwoAfterOne["TripAdjustedPerformanceStarts"]));
            Assert.Equal(secondRating, Convert.ToSingle(horseTwoAfterOne["TripAdjustedPerformanceLast"]), 4);

            var horseThreeAfterOne = raceTwo[2];
            Assert.Equal(thirdRating, Convert.ToSingle(horseThreeAfterOne["TripAdjustedPerformanceLast"]), 4);

            var horseFourAfterOne = raceTwo[3];
            Assert.False(Convert.ToBoolean(horseFourAfterOne["TripAdjustedPerformanceHasHistory"]));
            Assert.Equal(0, Convert.ToInt32(horseFourAfterOne["TripAdjustedPerformanceStarts"]));
            Assert.Equal(0.5f, Convert.ToSingle(horseFourAfterOne["TripAdjustedPerformanceLast"]), 4);

            // Race 3 inspects the two-run histories before committing its own
            // results.
            var raceThree = new List<Dictionary<string, object?>>
            {
                Runner(3, 1, 2, new DateTime(2024, 1, 3), beatenLengths: 2m, distanceYards: 3520),
                Runner(3, 2, 3, new DateTime(2024, 1, 3), beatenLengths: 4m, distanceYards: 3520),
                Runner(3, 3, 4, new DateTime(2024, 1, 3), beatenLengths: 8m, distanceYards: 3520),
                Runner(3, 4, 1, new DateTime(2024, 1, 3), beatenLengths: null, distanceYards: 3520)
            };
            processRace.Invoke(state, new object?[] { raceThree, true, true });

            // Horse 1 ratings: race one 1.0; race two 1/3 - margin penalty
            // 0.02 = 0.313333.
            float horseOneRaceTwo = 1f / 3f - 0.02f;
            float horseOneAvg = (winnerRating + horseOneRaceTwo) / 2f;
            float horseOneSd = Math.Abs(winnerRating - horseOneAvg);
            var rowOne = raceThree[0];
            Assert.Equal(2, Convert.ToInt32(rowOne["TripAdjustedPerformanceStarts"]));
            Assert.Equal(horseOneRaceTwo, Convert.ToSingle(rowOne["TripAdjustedPerformanceLast"]), 4);
            Assert.Equal(horseOneAvg, Convert.ToSingle(rowOne["TripAdjustedPerformanceAvgLast3"]), 4);
            Assert.Equal(horseOneAvg, Convert.ToSingle(rowOne["TripAdjustedPerformanceAvgLast5"]), 4);
            Assert.Equal(winnerRating, Convert.ToSingle(rowOne["TripAdjustedPerformanceBestLast3"]), 4);
            Assert.Equal(winnerRating, Convert.ToSingle(rowOne["TripAdjustedPerformanceBestLast5"]), 4);
            Assert.Equal(horseOneRaceTwo, Convert.ToSingle(rowOne["TripAdjustedPerformanceWorstLast5"]), 4);
            Assert.Equal(horseOneRaceTwo - winnerRating, Convert.ToSingle(rowOne["TripAdjustedPerformanceTrendLast5"]), 4);
            Assert.Equal(1f - 2f * horseOneSd, Convert.ToSingle(rowOne["TripAdjustedPerformanceConsistencyLast5"]), 4);
            Assert.Equal(horseOneRaceTwo - horseOneAvg, Convert.ToSingle(rowOne["TripAdjustedPerformanceLastMinusAvgLast5"]), 4);

            // Horse 2 ratings: race one 0.646667; race two winner 1.0.
            float horseTwoSecond = 1f - secondRating;
            float horseTwoAvg = (secondRating + winnerRating) / 2f;
            float horseTwoSd = Math.Abs(winnerRating - horseTwoAvg);
            var rowTwo = raceThree[1];
            Assert.Equal(2, Convert.ToInt32(rowTwo["TripAdjustedPerformanceStarts"]));
            Assert.Equal(winnerRating, Convert.ToSingle(rowTwo["TripAdjustedPerformanceLast"]), 4);
            Assert.Equal(horseTwoAvg, Convert.ToSingle(rowTwo["TripAdjustedPerformanceAvgLast3"]), 4);
            Assert.Equal(secondRating, Convert.ToSingle(rowTwo["TripAdjustedPerformanceWorstLast5"]), 4);
            Assert.Equal(horseTwoSecond, Convert.ToSingle(rowTwo["TripAdjustedPerformanceTrendLast5"]), 4);
            Assert.Equal(1f - 2f * horseTwoSd, Convert.ToSingle(rowTwo["TripAdjustedPerformanceConsistencyLast5"]), 4);

            // Horse 4's only completed run was a last-place finish beaten
            // 12l at 16f: base 0 - 0.03 margin, clipped at 0.
            var rowFour = raceThree[3];
            Assert.Equal(1, Convert.ToInt32(rowFour["TripAdjustedPerformanceStarts"]));
            Assert.Equal(0f, Convert.ToSingle(rowFour["TripAdjustedPerformanceLast"]), 4);
        }

        private static (object State, MethodInfo ProcessRace) CreateState()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] = "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(FeatureBlocks.TripAdjustedPerformance)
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
            int? finishPos,
            DateTime date,
            decimal? beatenLengths,
            bool strongSectionals = false,
            int distanceYards = 1760)
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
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
                ["DistanceYards"] = distanceYards,
                ["DistanceText"] = distanceYards == 1760 ? "1m" : "2m",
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
                ["OfficialRating"] = 70,
                ["FinishPos"] = finishPos.HasValue ? (short)finishPos.Value : null,
                ["OutcomeCode"] = finishPos.HasValue ? null : "PU",
                ["DistanceBeatenText"] = null,
                ["DistanceBeatenLengths"] = beatenLengths,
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

            if (strongSectionals)
            {
                row["CurrentSectionalCount"] = 6;
                row["CurrentSectionalLast3FPercentile"] = 0.9f;
                row["CurrentSectionalFinishSpeedPct"] = 108f;
                row["CurrentSectionalClosingPositionNorm"] = 0.9f;
                row["CurrentSectionalLast3FSeconds"] = 34.5f;
                row["CurrentSectionalEarlyPositionNorm"] = 0.5f;
                row["CurrentSectionalPaceStyle"] = 0.4f;
            }

            return row;
        }
    }
}
