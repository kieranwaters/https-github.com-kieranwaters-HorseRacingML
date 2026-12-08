using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.ML;
using HorseRacingML.Models;
using Xunit;

namespace HorseRacingML.Tests
{
    public class FeatureBlockReportStoreTests
    {
        [Fact]
        public void ReportRowsKeepSeedAndDroppedFeatureProvenance()
        {
            var experiment = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var template = new MLParameter
            {
                Units = 128,
                Layers = 2,
                Dropout = 0.15,
                LearningRate = 0.0007,
                Epochs = 10,
                BatchSize = 500,
                RaceBatchSize = 64,
                Objective = "RaceSoftmax",
                MarketOffsetMode = "LogProb",
                TrainingStartDate = new DateTime(1988, 1, 1)
            };
            var report = new FeatureBlockDevSweep.Report
            {
                DevStart = new DateTime(2021, 2, 23),
                DevEnd = new DateTime(2023, 12, 26),
                TrainRaces = 302785,
                DevRaces = 37892,
                TrainRows = 3508511,
                Seeds = new List<int> { 43, 44, 45 },
                ActiveBlocks = "Pace,TrainerForm",
                Candidates = new List<FeatureBlockDevSweep.CandidateReport>
                {
                    new()
                    {
                        Block = "Baseline",
                        Seed = 43,
                        FeatureKeyCount = 576,
                        FeatureCount = 1047,
                        DevRaceLogLoss = 1.7777,
                        DevTop1Accuracy = 0.3374,
                        DevTop3Accuracy = 0.6800,
                        DevRunnerLogLoss = 0.2824,
                        DevBrier = 0.0825,
                        BestEpoch = 9,
                        Temperature = 1.02,
                        RaceCount = 37718,
                        RunnerCount = 354791
                    },
                    new()
                    {
                        Block = "Drop30",
                        Seed = 43,
                        FeatureKeyCount = 546,
                        FeatureCount = 1007,
                        DroppedFeatures = new List<string> { "RaceContextCourseDistance", "LayoffNormalized_good" },
                        DevRaceLogLoss = 1.7771,
                        DevTop1Accuracy = 0.3378,
                        DevTop3Accuracy = 0.6802,
                        DevRunnerLogLoss = 0.2823,
                        DevBrier = 0.0824,
                        BestEpoch = 8,
                        Temperature = 1.01,
                        RaceCount = 37718,
                        RunnerCount = 354791
                    }
                }
            };

            var rows = FeatureBlockReportStore.BuildParameters(template, report, experiment).ToList();

            Assert.Equal(2, rows.Count);
            Assert.All(rows, row => Assert.Equal(experiment, row.ExperimentKey));
            Assert.Equal("Baseline", rows[0].SelectedOn);
            Assert.Null(rows[0].DroppedFeatures);
            Assert.Equal("Ablation", rows[1].SelectedOn);
            Assert.Equal(
                "RaceContextCourseDistance,LayoffNormalized_good",
                rows[1].DroppedFeatures);
            Assert.Equal(576, rows[0].FeatureKeyCount);
            Assert.Equal(1007, rows[1].FeatureCount);
            Assert.Equal(354791, rows[0].DevRowCount);
            Assert.Equal(new DateTime(2021, 2, 22), rows[0].TrainingEndDate);
        }

        [Fact]
        public void SingleSeedReportWithoutCandidateSeedUsesReportSeed()
        {
            var template = new MLParameter { Seed = 42 };
            var report = new FeatureBlockDevSweep.Report
            {
                DevStart = new DateTime(2021, 2, 23),
                DevEnd = new DateTime(2023, 12, 26),
                Seed = 45,
                Seeds = new List<int> { 45 },
                ActiveBlocks = "Pace",
                Candidates = new List<FeatureBlockDevSweep.CandidateReport>
                {
                    new()
                    {
                        Block = "Baseline",
                        FeatureKeyCount = 1,
                        FeatureCount = 1,
                        DevRaceLogLoss = 1.7,
                        DevTop1Accuracy = 0.3,
                        DevTop3Accuracy = 0.6,
                        DevRunnerLogLoss = 0.28,
                        DevBrier = 0.08,
                        RaceCount = 1,
                        RunnerCount = 1
                    }
                }
            };

            var rows = FeatureBlockReportStore.BuildParameters(
                template,
                report,
                Guid.NewGuid()).ToList();
            Assert.Single(rows);

            Assert.Equal(45, rows[0].Seed);
        }
    }
}
