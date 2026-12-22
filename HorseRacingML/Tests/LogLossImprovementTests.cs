using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    /// <summary>
    /// Regression tests for the log-loss improvements: coherent per-race
    /// market source, tie-safe ranks, genuine opening ranks, known-only
    /// rating history, completed-only form averages, missing-draw
    /// exclusion, and all-member ensemble weighting.
    /// </summary>
    public class LogLossImprovementTests
    {
        private static (object State, MethodInfo ProcessRace) CreateState()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] = "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(FeatureBlocks.Default | FeatureBlocks.FormContext)
                })
                .Build();
            var trainer = new HyperparameterTrainer(configuration);
            var stateType = typeof(HyperparameterTrainer).GetNestedType(
                "FeatureEngineeringState", BindingFlags.NonPublic);
            Assert.NotNull(stateType);
            var state = Activator.CreateInstance(
                stateType!,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null,
                args: new object?[] { trainer, null },
                culture: null);
            Assert.NotNull(state);
            var processRace = stateType!.GetMethod(
                "ProcessRace", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(processRace);
            return (state!, processRace!);
        }

        private static void Process(object state, MethodInfo processRace, List<Dictionary<string, object?>> race)
        {
            processRace.Invoke(state, new object?[] { race, true, true });
        }

        private static Dictionary<string, object?> CreateRunner(
            int raceId, int horseId, short? finishPos, int day, int runnerCount = 2)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["RaceId"] = raceId,
                ["HorseId"] = horseId,
                ["CourseId"] = 1,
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
                ["RunnerCount"] = runnerCount,
                ["Status"] = "Result",
                ["WinningTimeMs"] = 100000,
                ["TrainerId"] = 10 + horseId,
                ["JockeyId"] = 20 + horseId,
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
                ["SP_Fraction"] = null,
                ["SP_Decimal"] = 2.0m,
                ["FavTag"] = null,
                ["OpeningFraction"] = null,
                ["TouchedHighFraction"] = null,
                ["TouchedLowFraction"] = null,
                ["Purse"] = 1000m,
                ["HorseName"] = $"Horse {horseId}",
                ["TrainerName"] = "Trainer",
                ["JockeyName"] = "Jockey",
                ["CourseName"] = "Course"
            };
        }

        [Fact]
        public void PartialAnchorBookFallsBackToCoherentOpeningBook()
        {
            var (state, processRace) = CreateState();
            var race = new List<Dictionary<string, object?>>
            {
                CreateRunner(1, 1, 1, 1, runnerCount: 3),
                CreateRunner(1, 2, 2, 1, runnerCount: 3),
                CreateRunner(1, 3, 3, 1, runnerCount: 3)
            };
            // Only one runner has an anchor price; the coherent choice is
            // the complete opening book, not a mixed anchor/opening book.
            race[0]["MarketAnchorPrice"] = 2.0f;
            race[0]["OpeningFraction"] = "4/1"; // 5.0
            race[1]["OpeningFraction"] = "2/1"; // 3.0
            race[2]["OpeningFraction"] = "1/1"; // 2.0

            Process(state, processRace, race);

            Assert.Equal(3f, Convert.ToSingle(race[0]["MarketPriceSourceCode"]));
            Assert.True(Convert.ToBoolean(race[0]["MarketPriceSourceOpening"]));
            Assert.Equal(1f / 3f, Convert.ToSingle(race[0]["MarketAnchorCoverage"]), 3);
            Assert.Equal(1f, Convert.ToSingle(race[0]["MarketOpeningCoverage"]), 3);
            double overround = 1d / 5 + 1d / 3 + 1d / 2;
            Assert.Equal((float)(0.2 / overround), Convert.ToSingle(race[0]["MarketImpliedProb"]), 3);
            Assert.Equal((float)(0.5 / overround), Convert.ToSingle(race[2]["MarketImpliedProb"]), 3);
        }

        [Fact]
        public void TiedMarketPricesShareFavouriteAndRank()
        {
            var (state, processRace) = CreateState();
            var race = new List<Dictionary<string, object?>>
            {
                CreateRunner(1, 1, 1, 1, runnerCount: 3),
                CreateRunner(1, 2, 2, 1, runnerCount: 3),
                CreateRunner(1, 3, 3, 1, runnerCount: 3)
            };
            foreach (var row in race)
            {
                row["OpeningFraction"] = "1/1";
            }

            Process(state, processRace, race);

            foreach (var row in race)
            {
                Assert.True(Convert.ToBoolean(row["IsFavourite"]));
                Assert.Equal(1, Convert.ToInt32(row["MarketProbRank"]));
                Assert.Equal(1f / 3f, Convert.ToSingle(row["MarketProbRankRelative"]), 3);
                Assert.Equal(0f, Convert.ToSingle(row["MarketProbGapToNext"]), 3);
                // All-equal form feature: average rank, not row-order ranks.
                Assert.Equal(2f / 3f, Convert.ToSingle(row["WinRateLast5RankRelative"]), 3);
            }
        }

        [Fact]
        public void OpeningRankIsComputedFromOpeningBookNotAnchorBook()
        {
            var (state, processRace) = CreateState();
            var race = new List<Dictionary<string, object?>>
            {
                CreateRunner(1, 1, 1, 1, runnerCount: 3),
                CreateRunner(1, 2, 2, 1, runnerCount: 3),
                CreateRunner(1, 3, 3, 1, runnerCount: 3)
            };
            // Opening favourite is runner 0; anchor favourite is runner 2.
            race[0]["OpeningFraction"] = "1/1";
            race[1]["OpeningFraction"] = "2/1";
            race[2]["OpeningFraction"] = "4/1";
            race[0]["MarketAnchorPrice"] = 5.0f;
            race[1]["MarketAnchorPrice"] = 3.0f;
            race[2]["MarketAnchorPrice"] = 2.0f;

            Process(state, processRace, race);

            // Anchor book ranks runner 0 last; opening book ranks it first.
            Assert.Equal(3, Convert.ToInt32(race[0]["MarketProbRank"]));
            Assert.Equal(1f / 3f, Convert.ToSingle(race[0]["MarketMoveOpeningRankRelative"]), 3);
            Assert.Equal(1f, Convert.ToSingle(race[2]["MarketMoveOpeningRankRelative"]), 3);
        }

        [Fact]
        public void MissingRatingDoesNotBecomeRatingHistory()
        {
            var (state, processRace) = CreateState();
            var raceOne = new List<Dictionary<string, object?>>
            {
                CreateRunner(1, 1, 2, 1),
                CreateRunner(1, 2, 1, 1)
            };
            raceOne[0]["OfficialRating"] = null;
            Process(state, processRace, raceOne);

            var raceTwo = new List<Dictionary<string, object?>>
            {
                CreateRunner(2, 1, 1, 2),
                CreateRunner(2, 3, 2, 2)
            };
            raceTwo[0]["OfficialRating"] = 80;
            Process(state, processRace, raceTwo);

            var horseOne = raceTwo[0];
            Assert.False(Convert.ToBoolean(horseOne["HasRatingHistory"]));
            Assert.Equal(0, Convert.ToInt32(horseOne["KnownRatingHistoryStarts"]));
            Assert.Equal(0f, Convert.ToSingle(horseOne["AvgRatingLast1"]), 3);
            Assert.Equal(0f, Convert.ToSingle(horseOne["RatingChangeFromLast"]), 3);
        }

        [Fact]
        public void NonFinisherDoesNotEnterCompletedPositionAverages()
        {
            var (state, processRace) = CreateState();
            var raceOne = new List<Dictionary<string, object?>>
            {
                CreateRunner(1, 1, null, 1),
                CreateRunner(1, 2, 1, 1)
            };
            Process(state, processRace, raceOne);

            var raceTwo = new List<Dictionary<string, object?>>
            {
                CreateRunner(2, 1, 1, 2),
                CreateRunner(2, 3, 2, 2)
            };
            Process(state, processRace, raceTwo);

            var horseOne = raceTwo[0];
            Assert.Equal(1, Convert.ToInt32(horseOne["CareerStarts"]));
            Assert.Equal(0, Convert.ToInt32(horseOne["FormCompletedStarts"]));
            Assert.Equal(0.5f, Convert.ToSingle(horseOne["AvgNormPosLast1"]), 3);
            Assert.Equal(0.5f, Convert.ToSingle(horseOne["GoingAvgNorm"]), 3);
        }

        [Fact]
        public void MissingDrawsDoNotEnterDrawBiasPools()
        {
            var (state, processRace) = CreateState();
            var raceOne = new List<Dictionary<string, object?>>
            {
                CreateRunner(1, 1, 1, 1),
                CreateRunner(1, 2, 2, 1)
            };
            foreach (var row in raceOne)
            {
                row["Draw"] = null;
            }

            Process(state, processRace, raceOne);
            Assert.Equal(0.5f, Convert.ToSingle(raceOne[0]["RelativeDraw"]), 3);
            Assert.Equal(0f, Convert.ToSingle(raceOne[0]["DrawBias"]), 3);

            var raceTwo = new List<Dictionary<string, object?>>
            {
                CreateRunner(2, 1, 1, 2),
                CreateRunner(2, 3, 2, 2)
            };
            Process(state, processRace, raceTwo);

            // No known-draw history exists yet, so the bias stays neutral
            // instead of picking up a pooled draw-0 signal.
            Assert.Equal(0f, Convert.ToSingle(raceTwo[0]["DrawBias"]), 3);
        }

        [Fact]
        public void WeightedEnsembleUsesEveryMember()
        {
            var observationType = typeof(EnsembleCombinationEvaluator).GetNestedType(
                "Observation", BindingFlags.NonPublic);
            Assert.NotNull(observationType);
            static double[] Logs(params double[] probabilities) =>
                probabilities.Select(p => Math.Log(p)).ToArray();

            object MakeObservation(double[][] memberProbabilities)
            {
                var observation = Activator.CreateInstance(
                    observationType!,
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    binder: null,
                    args: null,
                    culture: null)!;
                observationType!.GetProperty("MemberProbabilities")!.SetValue(observation, memberProbabilities);
                observationType.GetProperty("MemberLogs")!.SetValue(
                    observation,
                    memberProbabilities.Select(Logs).ToArray());
                observationType.GetProperty("Labels")!.SetValue(observation, new double[] { 0d, 1d });
                return observation;
            }

            var observationsType = typeof(List<>).MakeGenericType(observationType!);
            var observations = (System.Collections.IList)Activator.CreateInstance(observationsType)!;
            observations.Add(MakeObservation(new[]
            {
                new[] { 0.80, 0.20 },
                new[] { 0.20, 0.80 },
                new[] { 0.05, 0.95 }
            }));
            var evaluate = typeof(EnsembleCombinationEvaluator).GetMethod(
                "Evaluate", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(evaluate);
            var metrics = evaluate!.Invoke(
                null,
                new object?[]
                {
                    observations,
                    new List<int> { 0, 1, 2 },
                    true,
                    0.5,
                    false
                });
            Assert.NotNull(metrics);
            var metricsType = metrics!.GetType();
            // With only the first two members the combination ties; the
            // third member must tip the pick to runner 1 (the winner).
            Assert.Equal(1.0, Convert.ToDouble(metricsType.GetProperty("Top1Accuracy")!.GetValue(metrics)), 3);
        }
    }
}
