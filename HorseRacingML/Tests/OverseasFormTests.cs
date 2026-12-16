using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class OverseasFormTests
    {
        [Fact]
        public void OverseasFormBlockIsOptInAndParsedByName()
        {
            Assert.False(FeatureBlocks.Default.HasFlag(FeatureBlocks.OverseasForm));
            Assert.True(FeatureBlockNames.Parse("overseas").HasFlag(FeatureBlocks.OverseasForm));
            Assert.True(FeatureBlockNames.Parse("all").HasFlag(FeatureBlocks.OverseasForm));
            Assert.Contains("OverseasForm", FeatureBlockNames.Format(FeatureBlocks.OverseasForm));
            Assert.True(FeatureBlockNames.Parse("Pace,OverseasForm").HasFlag(FeatureBlocks.OverseasForm));

            Assert.False(HyperparameterTrainer.IsFeatureEnabled(
                "OverseasHasHistory",
                FeatureBlocks.Pace));
            Assert.True(HyperparameterTrainer.IsFeatureEnabled(
                "OverseasHasHistory",
                FeatureBlocks.OverseasForm));
            Assert.True(HyperparameterTrainer.IsFeatureInBlock(
                "OverseasAvgNormPosRankRelative",
                FeatureBlocks.OverseasForm));
            Assert.True(HyperparameterTrainer.IsLiveAvailableFeature("OverseasStarts"));
            Assert.All(
                FeatureBlockCatalog.OverseasForm,
                key => Assert.True(HyperparameterTrainer.IsFeatureEnabled(key, FeatureBlocks.OverseasForm)));
        }

        [Fact]
        public void CsvParserNormalisesRowsAndRejectsDomesticOrNonRunnerRows()
        {
            const string csv =
                "horse_name,race_date,country,course_name,surface,going,distance_metres,finish_pos,runner_count,race_type,source_race_id,source_runner_id\n" +
                "\"Quaviste (FR)\",2024-05-01,FR,\"ParisLongchamp, France\",Turf,\"Good to Soft\",2000,1st,8,Flat,r1,run1\n" +
                "\"Sea The Stars\",01/06/2024,IRE,Curragh,Turf,Good,2000,2,5,Flat,r2,run2\n" +
                "\"Fell Horse\",2024-04-01,USA,Belmont,Dirt,Fast,1600,PU,6,Flat,r3,run3\n" +
                "\"Non Runner\",2024-04-02,FR,Paris,Turf,Good,2000,NR,6,Flat,r4,run4\n";

            var parsed = OverseasFormCsv.Parse(new StringReader(csv), "TestSource");

            Assert.Equal(4, parsed.DataRowsRead);
            Assert.Equal(2, parsed.Rows.Count);
            Assert.Equal(1, parsed.SkippedRows);
            Assert.Single(parsed.Errors);
            Assert.Contains("UK/Irish", parsed.Errors[0]);

            var first = parsed.Rows[0];
            Assert.Equal("Quaviste (FR)", first.HorseName);
            Assert.Equal("TestSource", first.Source);
            Assert.Equal("FR", first.Country);
            Assert.Equal(new DateTime(2024, 5, 1), first.RaceDate);
            Assert.Equal("ParisLongchamp, France", first.CourseName);
            Assert.Equal("turf", first.Surface);
            Assert.Equal("good to soft", first.Going);
            Assert.Equal(2187, first.DistanceYards);
            Assert.Equal((byte?)1, first.FinishPos);
            Assert.Equal((byte?)8, first.RunnerCount);
            Assert.Equal("flat", first.RaceType);
            Assert.Equal("r1", first.SourceRaceId);
            Assert.Equal("run1", first.SourceRunnerId);

            var second = parsed.Rows[1];
            Assert.Null(second.FinishPos);
            Assert.Equal("PU", second.OutcomeCode);
            Assert.Equal("dirt", second.Surface);
            Assert.Equal(1750, second.DistanceYards);
        }

        [Fact]
        public void CsvParserReportsMissingRequiredFieldsAndAcceptsOrdinaryFinish()
        {
            const string csv =
                "horse_name,race_date,country\n" +
                ",2024-05-01,FR\n" +
                "Horse One,not-a-date,FR\n" +
                "Horse Two,2024-05-01,GBR\n";

            var parsed = OverseasFormCsv.Parse(new StringReader(csv));

            Assert.Equal(3, parsed.DataRowsRead);
            Assert.Empty(parsed.Rows);
            Assert.Equal(3, parsed.Errors.Count);
            Assert.Contains(parsed.Errors, error => error.Contains("horse_name or horse_id"));
            Assert.Contains(parsed.Errors, error => error.Contains("race_date"));
            Assert.Contains(parsed.Errors, error => error.Contains("UK/Irish"));
        }

        [Fact]
        public void ImportKeyIsStableAndChangesWithRunnerIdentity()
        {
            var row = new OverseasRunnerResult
            {
                HorseId = 7,
                Source = "RacingPost",
                SourceRaceId = "race-1",
                SourceRunnerId = "runner-1",
                Country = "FR",
                RaceDate = new DateTime(2024, 5, 1),
                CourseName = "ParisLongchamp",
                FinishPos = 1
            };

            string key = OverseasFormCsvImporter.BuildImportKey(row);
            Assert.Equal(64, key.Length);
            Assert.Equal(key, OverseasFormCsvImporter.BuildImportKey(row));

            row.FinishPos = 2;
            Assert.Equal(key, OverseasFormCsvImporter.BuildImportKey(row));

            row.SourceRunnerId = "runner-2";
            Assert.NotEqual(key, OverseasFormCsvImporter.BuildImportKey(row));

            var natural = new OverseasRunnerResult
            {
                HorseId = 7,
                Source = "RacingPost",
                Country = "FR",
                RaceDate = new DateTime(2024, 5, 1),
                CourseName = "ParisLongchamp",
                FinishPos = 1
            };
            string naturalKey = OverseasFormCsvImporter.BuildImportKey(natural);
            natural.FinishPos = 3;
            Assert.NotEqual(naturalKey, OverseasFormCsvImporter.BuildImportKey(natural));
        }

        [Fact]
        public void FeatureBuilderUsesOnlyStrictlyEarlierOverseasRunsForUkIrishTargets()
        {
            var history = new List<OverseasFormEntry>
            {
                new()
                {
                    RaceDate = new DateTime(2024, 5, 1),
                    Country = "FR",
                    Surface = "Turf",
                    Going = "Good",
                    DistanceYards = 2000,
                    FinishPos = 1,
                    RunnerCount = 8,
                    RaceType = "flat"
                },
                new()
                {
                    RaceDate = new DateTime(2024, 5, 15),
                    Country = "FR",
                    Surface = "Turf",
                    Going = "Good to Soft",
                    DistanceYards = 2200,
                    FinishPos = 3,
                    RunnerCount = 10,
                    RaceType = "flat"
                },
                new()
                {
                    RaceDate = new DateTime(2024, 5, 20),
                    Country = "USA",
                    Surface = "Dirt",
                    Going = "Good",
                    DistanceYards = 1600,
                    FinishPos = 2,
                    RunnerCount = 4,
                    RaceType = "flat"
                },
                new()
                {
                    RaceDate = new DateTime(2024, 6, 1),
                    Country = "FR",
                    Surface = "Turf",
                    Going = "Good",
                    DistanceYards = 2000,
                    FinishPos = 1,
                    RunnerCount = 8,
                    RaceType = "flat"
                },
                new()
                {
                    RaceDate = new DateTime(2024, 6, 2),
                    Country = "FR",
                    Surface = "Turf",
                    Going = "Good",
                    DistanceYards = 2000,
                    FinishPos = 1,
                    RunnerCount = 8,
                    RaceType = "flat"
                }
            };
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

            OverseasFormFeatureBuilder.AddFeatures(
                row,
                history,
                new DateTime(2024, 6, 1),
                "Turf",
                WeatherFeatureCalculator.GoingIndex("Good"),
                "Middle",
                "flat",
                targetIsUkOrIrish: true,
                winRateAlpha: 1f,
                winRateBeta: 9f);

            Assert.True(Convert.ToBoolean(row["OverseasHasHistory"]));
            Assert.Equal(3, Convert.ToInt32(row["OverseasStarts"]));
            Assert.Equal(3, Convert.ToInt32(row["OverseasCompletedStarts"]));
            Assert.Equal(1, Convert.ToInt32(row["OverseasWins"]));
            Assert.Equal(2f / 12f, Convert.ToSingle(row["OverseasWinRate"]), 4);
            Assert.Equal(0.8148148f, Convert.ToSingle(row["OverseasAvgNormPos"]), 4);
            Assert.Equal(2, Convert.ToInt32(row["OverseasSurfaceStarts"]));
            Assert.Equal(2f / 11f, Convert.ToSingle(row["OverseasSurfaceWinRate"]), 4);
            Assert.Equal(2, Convert.ToInt32(row["OverseasDistanceStarts"]));
            Assert.Equal(3, Convert.ToInt32(row["OverseasSimilarGoingStarts"]));
            Assert.Equal(3, Convert.ToInt32(row["OverseasRaceTypeStarts"]));
            Assert.Equal(2f / 12f, Convert.ToSingle(row["OverseasWinRateLast3"]), 4);
            Assert.Equal((float)(new DateTime(2024, 6, 1) - new DateTime(2024, 5, 20)).TotalDays,
                Convert.ToSingle(row["OverseasDaysSinceLastRun"]), 3);

            var nonUkRow = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            OverseasFormFeatureBuilder.AddFeatures(
                nonUkRow,
                history,
                new DateTime(2024, 6, 1),
                "Turf",
                WeatherFeatureCalculator.GoingIndex("Good"),
                "Middle",
                "flat",
                targetIsUkOrIrish: false,
                winRateAlpha: 1f,
                winRateBeta: 9f);

            Assert.False(Convert.ToBoolean(nonUkRow["OverseasHasHistory"]));
            Assert.Equal(0, Convert.ToInt32(nonUkRow["OverseasStarts"]));
            Assert.Equal(1f / 9f, Convert.ToSingle(nonUkRow["OverseasWinRate"]), 4);
        }

        [Fact]
        public void FeatureStateAddsOverseasHistoryAndFieldRelativeFeatures()
        {
            var history = new Dictionary<int, List<OverseasFormEntry>>
            {
                [1] = new List<OverseasFormEntry>
                {
                    new()
                    {
                        RaceDate = new DateTime(2024, 4, 1),
                        Country = "FR",
                        Surface = "Turf",
                        Going = "Good",
                        DistanceYards = 2000,
                        FinishPos = 1,
                        RunnerCount = 4,
                        RaceType = "flat"
                    }
                },
                [2] = new List<OverseasFormEntry>
                {
                    new()
                    {
                        RaceDate = new DateTime(2024, 4, 10),
                        Country = "GER",
                        Surface = "Turf",
                        Going = "Good",
                        DistanceYards = 2000,
                        FinishPos = 2,
                        RunnerCount = 4,
                        RaceType = "flat"
                    }
                }
            };

            var (state, processRace) = CreateState(FeatureBlocks.Pace | FeatureBlocks.OverseasForm, history);
            var race = new List<Dictionary<string, object?>>
            {
                CreateRunner(raceId: 10, horseId: 1, finishPos: 1),
                CreateRunner(raceId: 10, horseId: 2, finishPos: 2)
            };

            processRace.Invoke(state, new object?[] { race, true, true });

            var winner = race[0];
            var second = race[1];
            Assert.True(Convert.ToBoolean(winner["OverseasHasHistory"]));
            Assert.Equal(1, Convert.ToInt32(winner["OverseasStarts"]));
            Assert.Equal(0.2f, Convert.ToSingle(winner["OverseasWinRate"]), 4);
            Assert.Equal(2, Convert.ToInt32(winner["OverseasFieldKnownCount"]));
            Assert.Equal(0.5f, Convert.ToSingle(winner["OverseasAvgNormPosRankRelative"]), 4);
            Assert.Equal(1.0f, Convert.ToSingle(second["OverseasAvgNormPosRankRelative"]), 4);
            Assert.Equal(1f / 6f, Convert.ToSingle(winner["OverseasAvgNormPosMinusFieldMean"]), 4);
            Assert.Equal(-1f / 6f, Convert.ToSingle(second["OverseasAvgNormPosMinusFieldMean"]), 4);
            Assert.False(winner.ContainsKey("CourseCountry"));
        }

        [Fact]
        public void ExpectedCalibrationErrorMeasuresBinnedProbabilityGap()
        {
            double ece = RaceMetrics.ComputeExpectedCalibrationError(
                new[] { 1, 1, 2, 2 },
                new[] { 0.5f, 0.5f, 0.9f, 0.1f },
                new[] { 1f, 0f, 1f, 0f },
                binCount: 10);

            Assert.Equal(0.05, ece, 6);
        }

        private static (object State, MethodInfo ProcessRace) CreateState(
            FeatureBlocks blocks,
            IReadOnlyDictionary<int, List<OverseasFormEntry>> history)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] =
                        "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(blocks)
                })
                .Build();

            var trainer = new HyperparameterTrainer(configuration);
            var stateType = typeof(HyperparameterTrainer).GetNestedType(
                "FeatureEngineeringState",
                BindingFlags.NonPublic);
            Assert.NotNull(stateType);

            var ctor = stateType!.GetConstructors(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .Single(candidate => candidate.GetParameters().Length == 3);
            var state = ctor.Invoke(new object?[] { trainer, null, history });
            Assert.NotNull(state);

            var processRace = stateType.GetMethod(
                "ProcessRace",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(processRace);
            return (state!, processRace!);
        }

        private static Dictionary<string, object?> CreateRunner(
            int raceId,
            int horseId,
            int finishPos)
        {
            return new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["RaceId"] = raceId,
                ["HorseId"] = horseId,
                ["CourseId"] = 1,
                ["CourseName"] = "Ascot",
                ["CourseCountry"] = "GB",
                ["RaceDate"] = new DateTime(2024, 6, 1, 13, 0, 0),
                ["ScheduledOff"] = new TimeSpan(13, 0, 0),
                ["ActualOff"] = new TimeSpan(13, 0, 0),
                ["Title"] = "Test Race",
                ["RaceType"] = "Flat",
                ["Class"] = 3,
                ["AgeRestriction"] = "3yo+",
                ["Surface"] = "Turf",
                ["Going"] = "Good",
                ["DistanceYards"] = 2000,
                ["DistanceText"] = "1m 2f",
                ["RunnerCount"] = 2,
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
                ["FinishPos"] = (short)finishPos,
                ["OutcomeCode"] = null,
                ["DistanceBeatenText"] = finishPos == 1 ? null : "2",
                ["DistanceBeatenLengths"] = finishPos == 1 ? null : 2m,
                ["SP_Fraction"] = null,
                ["SP_Decimal"] = 4.0m,
                ["FavTag"] = null,
                ["OpeningFraction"] = horseId == 1 ? "3/1" : "5/1",
                ["TouchedHighFraction"] = null,
                ["TouchedLowFraction"] = null,
                ["Purse"] = 1000m,
                ["HorseName"] = $"Horse {horseId}",
                ["TrainerName"] = "Trainer",
                ["JockeyName"] = "Jockey"
            };
        }
    }
}
