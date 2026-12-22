using System.Collections.Generic;
using HorseRacingML.ML;
using Xunit;

namespace HorseRacingML.Tests
{
    public class ClosingPriceDistillationTests
    {
        [Fact]
        public void ClosingPriceTargets_NormaliseStartingPriceBook()
        {
            var runners = new List<HyperparameterTrainer.RunnerExample>
            {
                new(1, new[] { 0f }, 1f, 1, "A", 2m),
                new(1, new[] { 1f }, 0f, 2, "B", 4m)
            };

            Assert.True(HyperparameterTrainer.TryBuildClosingPriceTargets(runners, out var targets));
            Assert.Equal(2, targets.Length);
            Assert.Equal(2f / 3f, targets[0], 6);
            Assert.Equal(1f / 3f, targets[1], 6);
        }

        [Fact]
        public void ClosingPriceTargets_SkipRacesWithMissingStartingPrice()
        {
            var runners = new List<HyperparameterTrainer.RunnerExample>
            {
                new(1, new[] { 0f }, 1f, 1, "A", 2m),
                new(1, new[] { 1f }, 0f, 2, "B", null)
            };

            Assert.False(HyperparameterTrainer.TryBuildClosingPriceTargets(runners, out var targets));
            Assert.Empty(targets);
        }
    }
}
