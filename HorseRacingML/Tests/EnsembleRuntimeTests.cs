using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.ML;
using Xunit;

namespace HorseRacingML.Tests
{
    public class EnsembleRuntimeTests
    {
        [Fact]
        public void EnsembleRuntime_AveragesMemberProbabilitiesInLogSpace()
        {
            var member1 = BuildModel(weight: 1f);
            var member2 = BuildModel(weight: 2f);
            var ensemble = BuildModel(weight: 1f);
            ensemble.Members = new List<TrainedModel> { member1, member2 };
            ensemble.FeatureSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(ensemble.Metadata);

            var runtime = TrainedModelRuntime.FromModel(ensemble, out var status);
            Assert.NotNull(runtime);
            Assert.True(runtime!.IsEnsemble);
            Assert.Equal(2, runtime.MemberCount);

            var rows = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["X"] = 0f },
                new Dictionary<string, object?> { ["X"] = 1f }
            };

            Assert.True(runtime.TryPredictRace(rows, out var probabilities));
            Assert.Equal(2, probabilities.Length);
            Assert.True(probabilities[1] > probabilities[0]);
            Assert.Equal(1.0, probabilities.Sum(), 6);

            // Member 1: softmax([0, 1]); member 2: softmax([0, 2]).
            // The ensemble averages log probabilities and renormalises.
            double p0 = Math.Sqrt((1.0 / (1.0 + Math.Exp(1.0))) * (1.0 / (1.0 + Math.Exp(2.0))));
            double p1 = Math.Sqrt((Math.Exp(1.0) / (1.0 + Math.Exp(1.0))) * (Math.Exp(2.0) / (1.0 + Math.Exp(2.0))));
            double sum = p0 + p1;
            Assert.Equal(p0 / sum, probabilities[0], 5);
            Assert.Equal(p1 / sum, probabilities[1], 5);
        }

        [Fact]
        public void EnsembleRuntime_AveragesMemberProbabilitiesArithmeticallyWhenConfigured()
        {
            var member1 = BuildModel(weight: 1f);
            var member2 = BuildModel(weight: 2f);
            var ensemble = BuildModel(weight: 1f);
            ensemble.Members = new List<TrainedModel> { member1, member2 };
            ensemble.EnsembleCombination = TrainedModel.ArithmeticEnsembleCombination;
            ensemble.FeatureSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(ensemble.Metadata);

            var runtime = TrainedModelRuntime.FromModel(ensemble, out var status);
            Assert.NotNull(runtime);
            Assert.True(runtime!.IsEnsemble);

            var rows = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["X"] = 0f },
                new Dictionary<string, object?> { ["X"] = 1f }
            };

            Assert.True(runtime.TryPredictRace(rows, out var probabilities));
            Assert.Equal(2, probabilities.Length);
            Assert.Equal(1.0, probabilities.Sum(), 6);

            // Member 1: softmax([0, 1]); member 2: softmax([0, 2]).
            double m1p0 = 1.0 / (1.0 + Math.Exp(1.0));
            double m1p1 = Math.Exp(1.0) / (1.0 + Math.Exp(1.0));
            double m2p0 = 1.0 / (1.0 + Math.Exp(2.0));
            double m2p1 = Math.Exp(2.0) / (1.0 + Math.Exp(2.0));
            double p0 = (m1p0 + m2p0) / 2.0;
            double p1 = (m1p1 + m2p1) / 2.0;
            double sum = p0 + p1;
            Assert.Equal(p0 / sum, probabilities[0], 5);
            Assert.Equal(p1 / sum, probabilities[1], 5);

            var encodedRunners = new List<HyperparameterTrainer.RunnerExample>
            {
                new(1, new[] { 0f }, 0f, 1, "A", 2m),
                new(1, new[] { 1f }, 1f, 2, "B", 3m)
            };
            Assert.True(runtime.TryPredictEncodedRace(encodedRunners, out var encoded));
            Assert.Equal(probabilities[0], encoded[0], 6);
            Assert.Equal(probabilities[1], encoded[1], 6);
        }

        [Fact]
        public void EnsembleArtifact_RoundTripsWithoutSerializationCycle()
        {
            var member1 = BuildModel(weight: 1f);
            var member2 = BuildModel(weight: 2f);
            var container = new TrainedModel
            {
                Objective = "RaceSoftmax",
                Metadata = member1.Metadata,
                Normalization = member1.Normalization,
                Members = new List<TrainedModel> { member1, member2 },
                TrainedUtc = DateTime.UtcNow
            };
            container.FeatureSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(container.Metadata);

            string json = System.Text.Json.JsonSerializer.Serialize(container);
            var loaded = System.Text.Json.JsonSerializer.Deserialize<TrainedModel>(json);
            Assert.NotNull(loaded);

            var runtime = TrainedModelRuntime.FromModel(loaded!, out var status);
            Assert.NotNull(runtime);
            Assert.True(runtime!.IsEnsemble);
            Assert.Equal(2, runtime.MemberCount);

            var rows = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["X"] = 0.5f },
                new Dictionary<string, object?> { ["X"] = 1.5f }
            };
            Assert.True(runtime.TryPredictRace(rows, out var probabilities));
            Assert.Equal(1.0, probabilities.Sum(), 6);
        }

        [Fact]
        public void EncodedInferenceMatchesRawInference()
        {
            var model = BuildModel(weight: 1f);
            var runtime = TrainedModelRuntime.FromModel(model, out var status);
            Assert.NotNull(runtime);

            var rows = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["X"] = 0f },
                new Dictionary<string, object?> { ["X"] = 1f }
            };
            Assert.True(runtime!.TryPredictRace(rows, out var raw));

            var examples = new List<HyperparameterTrainer.RunnerExample>
            {
                new(1, new[] { 0f }, 0f, 1, "A", 2m),
                new(1, new[] { 1f }, 1f, 2, "B", 3m)
            };
            Assert.True(runtime.MatchesFeatureSchema(
                new List<string> { "X" },
                new Dictionary<string, int> { ["X"] = 1 }));
            Assert.True(runtime.TryPredictEncodedRace(examples, out var encoded));
            Assert.Equal(raw[0], encoded[0], 6);
            Assert.Equal(raw[1], encoded[1], 6);
            Assert.False(runtime.MatchesFeatureSchema(
                new List<string> { "Y" },
                new Dictionary<string, int> { ["Y"] = 1 }));
        }

        [Fact]
        public void FieldCalibration_ChangesAndRenormalisesProbabilities()
        {
            var model = BuildModel(weight: 1f);
            model.FieldCalibration = new List<FieldCalibrationBucket>
            {
                new() { MaxFieldSize = 8, Intercept = 0.1, Slope = 1.2 },
                new() { MaxFieldSize = int.MaxValue, Intercept = 0.1, Slope = 1.2 }
            };
            var runtime = TrainedModelRuntime.FromModel(model, out var status);
            Assert.NotNull(runtime);

            var rows = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["X"] = 0f },
                new Dictionary<string, object?> { ["X"] = 1f }
            };
            Assert.True(runtime!.TryPredictRace(rows, out var calibrated));
            Assert.Equal(1.0, calibrated.Sum(), 6);
            Assert.NotEqual(0.5, calibrated[0], 3);
            Assert.True(calibrated[1] > calibrated[0]);
        }

        [Fact]
        public void BaseExponent_DefaultsToPoint94()
        {
            // Artifacts saved before the property existed deserialize with
            // this default, which is the point: the softening is base
            // behaviour, not a per-artifact calibration step.
            Assert.Equal(0.94f, new TrainedModel().ProbabilityExponent);
        }

        [Fact]
        public void BaseExponent_SoftensSingleModelAndPreservesRanking()
        {
            var model = BuildModel(weight: 1f);
            model.ProbabilityExponent = 0.94f;
            var runtime = TrainedModelRuntime.FromModel(model, out var status);
            Assert.NotNull(runtime);
            Assert.Equal(0.94d, runtime!.ProbabilityExponent, 6);

            var rows = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["X"] = 0f },
                new Dictionary<string, object?> { ["X"] = 1f }
            };

            Assert.True(runtime.TryPredictRace(rows, out var probabilities));

            // Raw softmax([0, 1]) raised to 0.94 and renormalised.
            double raw0 = 1.0 / (1.0 + Math.Exp(1.0));
            double raw1 = Math.Exp(1.0) / (1.0 + Math.Exp(1.0));
            double soft0 = Math.Pow(raw0, 0.94d);
            double soft1 = Math.Pow(raw1, 0.94d);
            Assert.Equal(soft0 / (soft0 + soft1), probabilities[0], 5);
            Assert.Equal(soft1 / (soft0 + soft1), probabilities[1], 5);
            Assert.Equal(1.0, probabilities.Sum(), 6);
            Assert.True(probabilities[1] > probabilities[0]);
            Assert.True(probabilities[1] < raw1);
        }

        [Fact]
        public void BaseExponent_EnsembleAppliesOnceNotPerMember()
        {
            var member1 = BuildModel(weight: 1f);
            var member2 = BuildModel(weight: 2f);
            // Member exponents must be ignored while scored as members;
            // otherwise the softening would compound per member.
            member1.ProbabilityExponent = 0.5f;
            member2.ProbabilityExponent = 0.5f;
            var ensemble = BuildModel(weight: 1f);
            ensemble.ProbabilityExponent = 0.94f;
            ensemble.Members = new List<TrainedModel> { member1, member2 };
            ensemble.FeatureSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(ensemble.Metadata);

            var runtime = TrainedModelRuntime.FromModel(ensemble, out var status);
            Assert.NotNull(runtime);

            var rows = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["X"] = 0f },
                new Dictionary<string, object?> { ["X"] = 1f }
            };

            Assert.True(runtime!.TryPredictRace(rows, out var probabilities));

            // Unsoftened geometric mean, then a single p^0.94 renormalisation.
            double p0 = Math.Sqrt((1.0 / (1.0 + Math.Exp(1.0))) * (1.0 / (1.0 + Math.Exp(2.0))));
            double p1 = Math.Sqrt((Math.Exp(1.0) / (1.0 + Math.Exp(1.0))) * (Math.Exp(2.0) / (1.0 + Math.Exp(2.0))));
            double sum = p0 + p1;
            double soft0 = Math.Pow(p0 / sum, 0.94d);
            double soft1 = Math.Pow(p1 / sum, 0.94d);
            Assert.Equal(soft0 / (soft0 + soft1), probabilities[0], 5);
            Assert.Equal(soft1 / (soft0 + soft1), probabilities[1], 5);
        }

        [Fact]
        public void FullHistoryRetrainPlan_PreservesMemberSeedsTemperaturesAndFrozenEpochs()
        {
            var member44 = BuildModel(weight: 1f);
            member44.Temperature = 1.02f;
            var member43 = BuildModel(weight: 1f);
            member43.Temperature = 1f;
            var member42 = BuildModel(weight: 1f);
            member42.Temperature = 0.97f;
            var source = new TrainedModel
            {
                Objective = "RaceSoftmax",
                EnsembleCombination = TrainedModel.ArithmeticEnsembleCombination,
                Members = new List<TrainedModel> { member44, member43, member42 }
            };
            var sourceRow = new HorseRacingML.Models.MLParameter
            {
                Seed = 44,
                BestEpoch = 1,
                Epochs = 2,
                DevTemperature = 1.0
            };

            var plan = FullHistoryEnsembleRetrainer.BuildMemberPlan(
                source,
                sourceRow,
                new HorseRacingML.Configuration.TrainingOptions(),
                epochsOverride: null,
                seedsOverride: null,
                temperaturesOverride: null);

            Assert.Equal(3, plan.Count);
            Assert.Equal(new[] { 44, 43, 42 }, plan.Select(member => member.Seed));
            Assert.Equal(new[] { 1.02f, 1f, 0.97f }, plan.Select(member => member.Temperature));
            Assert.All(plan, member => Assert.Equal(2, member.Epochs));
        }

        private static TrainedModel BuildModel(float weight)
        {
            return new TrainedModel
            {
                HiddenLayers = new List<LayerWeights>(),
                OutputLayer = new LayerWeights
                {
                    Weights = new[] { new[] { weight } },
                    Bias = new[] { 0f }
                },
                Temperature = 1f,
                Objective = "RaceSoftmax",
                MarketOffsetScale = 0f,
                MarketOffsetMode = "LogProb",
                MarketBlind = true,
                BlendModelWeight = 1f,
                BlendMarketWeight = 0f,
                // Existing tests assert the unsoftened probabilities; the
                // base exponent tests below opt back in explicitly.
                ProbabilityExponent = 1f,
                NormalizationMode = "PerRaceSoftmax",
                Metadata = new FeatureMetadata
                {
                    Keys = new List<string> { "X" },
                    FeatureDimensions = new Dictionary<string, int> { ["X"] = 1 },
                    StringMaps = new Dictionary<string, Dictionary<string, int>>()
                },
                Normalization = new NormalizationParameters
                {
                    Mean = new[] { 0f },
                    StdDev = new[] { 1f }
                },
                TrainedUtc = DateTime.UtcNow
            };
        }
    }
}
