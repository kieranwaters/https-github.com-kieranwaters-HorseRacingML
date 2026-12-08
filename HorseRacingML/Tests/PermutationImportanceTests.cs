using System.Collections.Generic;
using System.Linq;
using HorseRacingML.ML;
using HorseRacingML.Models;
using Xunit;

namespace HorseRacingML.Tests
{
    public class PermutationImportanceTests
    {
        [Fact]
        public void InMemoryRaceSoftmaxModelCanBeScoredFromEncodedRunners()
        {
            var model = new TrainedModel
            {
                Objective = "RaceSoftmax",
                Temperature = 1f,
                MarketOffsetScale = 0f,
                MarketOffsetMode = "LogProb",
                BlendModelWeight = 1f,
                BlendMarketWeight = 0f,
                Metadata = new FeatureMetadata
                {
                    Keys = new List<string> { "A", "B" },
                    FeatureDimensions = new Dictionary<string, int>
                    {
                        ["A"] = 1,
                        ["B"] = 1
                    }
                },
                Normalization = new NormalizationParameters
                {
                    Mean = new[] { 0f, 0f },
                    StdDev = new[] { 1f, 1f }
                },
                HiddenLayers = new List<LayerWeights>
                {
                    new()
                    {
                        Weights = new[] { new[] { 1f }, new[] { 0f } },
                        Bias = new[] { 0f }
                    }
                },
                OutputLayer = new LayerWeights
                {
                    Weights = new[] { new[] { 1f } },
                    Bias = new[] { 0f }
                }
            };

            var runtime = TrainedModelRuntime.FromModel(model);
            var runners = new[]
            {
                new HyperparameterTrainer.RunnerExample(
                    1,
                    new[] { 1f, 0f },
                    1f,
                    horseId: 10,
                    horseName: "Leader",
                    startingPriceDecimal: 2m),
                new HyperparameterTrainer.RunnerExample(
                    1,
                    new[] { 0f, 0f },
                    0f,
                    horseId: 11,
                    horseName: "Follower",
                    startingPriceDecimal: 4m)
            };

            Assert.True(runtime.TryPredictEncodedRace(runners, out var probabilities));
            Assert.Equal(2, probabilities.Length);
            Assert.True(probabilities[0] > probabilities[1]);
            Assert.Equal(1d, probabilities.Sum(), 6);
        }

        [Fact]
        public void PairedAggregatesUseTheBaselineFromTheSameSeed()
        {
            var candidates = new List<FeatureBlockDevSweep.CandidateReport>
            {
                new() { Block = "Baseline", Seed = 42, DevRaceLogLoss = 1.00 },
                new() { Block = "NoDeepForm", Seed = 42, DevRaceLogLoss = 0.99 },
                new() { Block = "Baseline", Seed = 43, DevRaceLogLoss = 1.10 },
                new() { Block = "NoDeepForm", Seed = 43, DevRaceLogLoss = 1.08 },
                new() { Block = "Baseline", Seed = 44, DevRaceLogLoss = 0.90 },
                new() { Block = "NoDeepForm", Seed = 44, DevRaceLogLoss = 0.91 }
            };

            var aggregate = Assert.Single(FeatureBlockDevSweep.BuildAggregates(candidates));
            Assert.Equal("NoDeepForm", aggregate.Candidate);
            Assert.Equal(3, aggregate.SeedCount);
            Assert.Equal(new[] { 42, 43, 44 }, aggregate.Seeds);
            Assert.Equal(-0.01, aggregate.SeedDeltas[0].DeltaRaceLogLoss, 6);
            Assert.Equal(-0.02, aggregate.SeedDeltas[1].DeltaRaceLogLoss, 6);
            Assert.Equal(0.01, aggregate.SeedDeltas[2].DeltaRaceLogLoss, 6);
            Assert.Equal(-0.0066667, aggregate.PairedDeltaMean, 6);
            Assert.Equal(0.0152753, aggregate.PairedDeltaStdDev, 6);
            Assert.Equal(-0.02, aggregate.PairedDeltaMin, 6);
            Assert.Equal(0.01, aggregate.PairedDeltaMax, 6);
        }
    }
}
