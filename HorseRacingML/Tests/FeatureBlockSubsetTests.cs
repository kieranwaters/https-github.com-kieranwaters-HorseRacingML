using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.ML;
using Xunit;

namespace HorseRacingML.Tests
{
    public class FeatureBlockSubsetTests
    {
        [Fact]
        public void MatchingSchemaReusesTheEncodedDataset()
        {
            var source = CreateDataset(new[] { "A", "B" }, new[] { 1f, 2f });

            var subset = FeatureBlockBenchmark.SubsetFeatures(source, new[] { "A", "B" });

            Assert.Same(source, subset);
        }

        [Fact]
        public void ForcedCopyStillDuplicatesEvenWhenSchemaMatches()
        {
            var source = CreateDataset(new[] { "A", "B" }, new[] { 1f, 2f });

            var subset = FeatureBlockBenchmark.SubsetFeatures(
                source,
                new[] { "A", "B" },
                allowSharedSource: false);

            Assert.NotSame(source, subset);
            Assert.Equal(new[] { 1f, 2f }, subset.Races[0].Runners[0].Features);
        }

        [Fact]
        public void ProjectionCopiesOnlyTheRequestedColumns()
        {
            var source = CreateDataset(new[] { "A", "B" }, new[] { 1f, 2f });

            var subset = FeatureBlockBenchmark.SubsetFeatures(source, new[] { "B" });

            Assert.NotSame(source, subset);
            Assert.Equal(1, subset.FeatureCount);
            Assert.Equal(new[] { 2f }, subset.Races[0].Runners[0].Features);
        }

        [Fact]
        public void ProjectionViewSharesTheSourceRaceAndFeatureVectors()
        {
            var source = CreateDataset(new[] { "A", "B" }, new[] { 1f, 2f });

            var subset = FeatureBlockBenchmark.SubsetFeatures(
                source,
                new[] { "B" },
                allowProjection: true);

            Assert.NotSame(source, subset);
            Assert.Same(source.Races[0], subset.Races[0]);
            Assert.Equal(new[] { 1 }, subset.FeatureIndices);
            Assert.Equal(1, subset.FeatureCount);
            Assert.Equal(new[] { 1f, 2f }, subset.Races[0].Runners[0].Features);
        }

        [Fact]
        public void SplitDatasetPreservesTheFeatureProjection()
        {
            var source = CreateDataset(new[] { "A", "B" }, new[] { 1f, 2f });
            var subset = FeatureBlockBenchmark.SubsetFeatures(
                source,
                new[] { "B" },
                allowProjection: true);

            var split = HyperparameterTrainer.SplitDataset(
                subset,
                new HashSet<int> { 1 },
                new HashSet<int>());

            Assert.Same(subset.FeatureIndices, split.FeatureIndices);
        }

        private static HyperparameterTrainer.TrainingDataset CreateDataset(
            string[] keys,
            float[] features)
        {
            var dimensions = keys.ToDictionary(key => key, _ => 1);
            var runner = new HyperparameterTrainer.RunnerExample(
                raceId: 1,
                features: features,
                label: 1f,
                horseId: 1,
                horseName: "Horse",
                startingPriceDecimal: null);
            var race = new HyperparameterTrainer.RaceExample(
                raceId: 1,
                raceDate: new DateTime(2024, 1, 1),
                runners: new List<HyperparameterTrainer.RunnerExample> { runner });

            return new HyperparameterTrainer.TrainingDataset(
                new List<HyperparameterTrainer.RaceExample> { race },
                new List<HyperparameterTrainer.RaceExample>(),
                keys.ToList(),
                dimensions,
                new Dictionary<string, Dictionary<string, int>>(),
                new NormalizationParameters
                {
                    Mean = new float[keys.Length],
                    StdDev = Enumerable.Repeat(1f, keys.Length).ToArray()
                });
        }
    }
}
