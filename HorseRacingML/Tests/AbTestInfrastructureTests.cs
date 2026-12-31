using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Configuration;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class AbTestInfrastructureTests
    {
        [Fact]
        public void RaceSoftmax_WithLayerNormResidualAndCosine_RoundTripsThroughRuntime()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] =
                        "Data Source=.\\SQLEXPRESS;Initial Catalog=HorseRacingML;Integrated Security=True;TrustServerCertificate=True",
                    ["Training:Objective"] = "RaceSoftmax",
                    ["Training:UseMarketOffset"] = "false",
                    ["Training:MarketBlind"] = "false",
                    ["Training:RaceBatchSize"] = "2",
                    ["Training:LayerNormalization"] = "true",
                    ["Training:ResidualConnections"] = "true",
                    ["Training:LearningRateSchedule"] = "cosine",
                    ["Training:Epochs"] = "3",
                    ["Weather:Enabled"] = "false"
                })
                .Build();
            var trainer = new HyperparameterTrainer(config);
            var races = BuildRaces();
            var dataset = new HyperparameterTrainer.TrainingDataset(
                races,
                races.Skip(2).ToList(),
                new List<string> { "F1", "F2" },
                new Dictionary<string, int> { ["F1"] = 1, ["F2"] = 1 },
                new Dictionary<string, Dictionary<string, int>>(),
                new NormalizationParameters
                {
                    Mean = new[] { 0f, 0f },
                    StdDev = new[] { 1f, 1f }
                });
            var parameter = new MLParameter
            {
                Units = 8,
                Layers = 2,
                Dropout = 0.1,
                LearningRate = 0.01,
                Epochs = 3,
                BatchSize = 10,
                RaceBatchSize = 2,
                Folds = 1,
                Objective = "RaceSoftmax",
                MarketBlind = false,
                Seed = 42,
                FeatureBlocks = "None"
            };

            var result = trainer.Train(
                parameter,
                0,
                1,
                dataset,
                persistWeights: false,
                earlyStopOnValidation: true);

            Assert.NotNull(result.Model);
            Assert.True(result.Model!.LayerNormalization);
            Assert.True(result.Model.ResidualConnections);
            Assert.Equal("cosine", result.Model.LearningRateSchedule);
            Assert.All(result.Model.HiddenLayers, layer =>
            {
                Assert.NotNull(layer.NormGamma);
                Assert.NotNull(layer.NormBeta);
            });
            Assert.True(double.IsFinite(result.ValidationRaceLogLoss));
            var runtime = TrainedModelRuntime.FromModel(result.Model, out var status);
            Assert.NotNull(runtime);
            Assert.True(runtime!.TryPredictEncodedRace(
                dataset.ValidationRaces[0].Runners,
                out var probabilities));
            Assert.Equal(2, probabilities.Length);
            Assert.Equal(1d, probabilities.Sum(), 6);
        }

        [Fact]
        public void LightGbmCalibration_ImprovesOverCompressedRawScores()
        {
            var rawScores = new List<float>();
            var raceIds = new List<int>();
            var labels = new List<float>();
            var examples = new List<HyperparameterTrainer.RunnerExample>();
            for (int race = 1; race <= 200; race++)
            {
                for (int runner = 0; runner < 4; runner++)
                {
                    bool winner = runner == 0;
                    rawScores.Add(0.01f * (3 - runner)); // tiny ranker score spread
                    raceIds.Add(race);
                    labels.Add(winner ? 1f : 0f);
                    examples.Add(new HyperparameterTrainer.RunnerExample(
                        race,
                        new[] { 0f, 0f },
                        winner ? 1f : 0f,
                        runner,
                        $"H{runner}",
                        winner ? 2m : 5m,
                        marketLogit: 0f,
                        hasMarketPrice: true,
                        marketProbability: winner ? 0.5f : 0.5f / 3f,
                        marketLogProbability: winner ? 0f : (float)Math.Log(0.3)));
                }
            }

            var rawMetrics = RaceMetrics.Compute(
                raceIds,
                rawScores.Select(score => MathF.Exp(score)).ToList(),
                labels);
            var calibration = LightGbmCalibration.Fit(
                rawScores,
                raceIds,
                labels,
                examples,
                fitMarketWeight: true);
            var calibrated = LightGbmCalibration.Apply(
                rawScores,
                raceIds,
                examples,
                calibration);
            var calibratedMetrics = RaceMetrics.Compute(raceIds, calibrated, labels);

            Assert.True(calibratedMetrics.RaceLogLoss < rawMetrics.RaceLogLoss);
            Assert.True(calibration.Temperature > 0d);
            Assert.True(double.IsFinite(calibration.RaceLogLoss));
        }

        [Fact]
        public void UncertaintyAdjustment_ShrinksProbabilityAndLowersEdge()
        {
            var row = new SimulatorRunnerRow
            {
                RaceId = 1,
                RaceDate = new DateTime(2024, 1, 1),
                HorseName = "Runner",
                RunnerCount = 2,
                DecimalOdds = 3m,
                Probability = 0.6,
                RawProbability = 0.6,
                MarketProbability = 0.4,
                MemberProbabilityStdDev = 0.08,
                Won = true
            };
            var race = new SimulatorRace
            {
                RaceId = 1,
                RaceDate = new DateTime(2024, 1, 1),
                RunnerCount = 2,
                Runners = new List<SimulatorRunnerRow>
                {
                    row,
                    new()
                    {
                        RaceId = 1,
                        RaceDate = new DateTime(2024, 1, 1),
                        HorseName = "Other",
                        RunnerCount = 2,
                        DecimalOdds = 1.8m,
                        Probability = 0.4,
                        RawProbability = 0.4,
                        Won = false
                    }
                }
            };
            var snapshot = new BettingSimulationSnapshot
            {
                Races = new List<SimulatorRace> { race },
                Runners = race.Runners
            };
            SimulatorFilterRequest Filter(decimal shrink, decimal z) => new()
            {
                StartingBankroll = 100m,
                CommissionPercent = 0m,
                MinProbabilitySpread = 0m,
                MinEdgePercent = -100m,
                StakeMode = SimulatorStakeMode.Flat,
                FlatStake = 10m,
                UncertaintyShrinkScale = shrink,
                UncertaintyZScore = z
            };

            var baseline = BettingSimulationEngine.Simulate(snapshot, Filter(0m, 0m));
            var shrunk = BettingSimulationEngine.Simulate(snapshot, Filter(1m, 0m));
            var lower = BettingSimulationEngine.Simulate(snapshot, Filter(1m, 0.5m));

            Assert.Single(baseline.Bets);
            Assert.Single(shrunk.Bets);
            Assert.Single(lower.Bets);
            Assert.Equal(0.6d, baseline.Bets[0].AdjustedProbability, 6);
            Assert.True(shrunk.Bets[0].AdjustedProbability < baseline.Bets[0].AdjustedProbability);
            Assert.True(lower.Bets[0].AdjustedProbability < shrunk.Bets[0].AdjustedProbability);
            Assert.True(lower.Bets[0].Edge < shrunk.Bets[0].Edge);
        }

        private static List<HyperparameterTrainer.RaceExample> BuildRaces()
        {
            var races = new List<HyperparameterTrainer.RaceExample>();
            for (int r = 1; r <= 4; r++)
            {
                var runners = new List<HyperparameterTrainer.RunnerExample>
                {
                    new(r, new[] { 1f, 0.2f }, 1f, r * 2, $"W{r}", 2m, finishPosition: 1, fieldSize: 2),
                    new(r, new[] { 0f, 0.8f }, 0f, r * 2 + 1, $"L{r}", 4m, finishPosition: 2, fieldSize: 2)
                };
                races.Add(new HyperparameterTrainer.RaceExample(
                    r,
                    new DateTime(2025, 1, r),
                    runners));
            }
            return races;
        }
    }
}
