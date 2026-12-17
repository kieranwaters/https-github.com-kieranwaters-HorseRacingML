using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Configuration;
using HorseRacingML.Controllers;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    /// <summary>
    /// Regression tests for the audit fixes: encoding must not silently shift
    /// features, post-race families must not reach live scoring, config
    /// fallbacks must match the shipped appsettings values, cancellation must
    /// reach HTTP/training work, and partial repository fakes must fail loudly.
    /// </summary>
    public class ImprovementRegressionTests
    {
        // ---------- Feature encoding (item 5) ----------

        [Fact]
        public void EncodeFeatureVectorThrowsWhenDimensionMissing()
        {
            var row = new Dictionary<string, object?> { ["A"] = 1.0 };
            var dimensions = new Dictionary<string, int> { ["A"] = 1 };
            var ex = Assert.Throws<InvalidOperationException>(() =>
                HyperparameterTrainer.EncodeFeatureVector(
                    row,
                    new List<string> { "A", "B" },
                    dimensions,
                    new Dictionary<string, Dictionary<string, int>>(),
                    featureCount: 2));
            Assert.Contains("'B'", ex.Message);
        }

        [Fact]
        public void EncodeFeatureVectorThrowsWhenCountMismatches()
        {
            var row = new Dictionary<string, object?> { ["A"] = 1.0 };
            var dimensions = new Dictionary<string, int> { ["A"] = 1 };
            Assert.Throws<InvalidOperationException>(() =>
                HyperparameterTrainer.EncodeFeatureVector(
                    row,
                    new List<string> { "A" },
                    dimensions,
                    new Dictionary<string, Dictionary<string, int>>(),
                    featureCount: 5));
        }

        [Fact]
        public void EncodeFeatureVectorEncodesAlignedValues()
        {
            var row = new Dictionary<string, object?> { ["A"] = 0.5, ["B"] = 2.0 };
            var dimensions = new Dictionary<string, int> { ["A"] = 1, ["B"] = 1 };
            var encoded = HyperparameterTrainer.EncodeFeatureVector(
                row,
                new List<string> { "A", "B" },
                dimensions,
                new Dictionary<string, Dictionary<string, int>>(),
                featureCount: 2);
            Assert.Equal(new[] { 0.5f, 2.0f }, encoded);
        }

        // ---------- Live-availability guard (item 5) ----------

        [Theory]
        [InlineData("WinningTimeMs")]
        [InlineData("WinningTimeSeconds")]
        [InlineData("RaceSpeed")]
        [InlineData("RaceSpeedNow")]
        [InlineData("DistanceBeatenLengths")]
        [InlineData("DistanceBeatenText")]
        [InlineData("FinishPos")]
        [InlineData("RunnerSpeed")]
        [InlineData("SpeedDiff")]
        [InlineData("SpeedRatio")]
        [InlineData("BetfairSP")]
        public void PostRaceFeaturesAreNotLiveAvailable(string key)
        {
            Assert.False(HyperparameterTrainer.IsLiveAvailableFeature(key));
        }

        [Theory]
        [InlineData("AvgSpeedLast5")]        // prior-run speed history
        [InlineData("SpeedSlope")]
        [InlineData("BeatenLengthsAvgLast5")] // prior-run margins
        [InlineData("LastFinishPos")]         // prior run, not current race
        [InlineData("LifetimeWinRate")]
        public void PriorRunFeaturesRemainLiveAvailable(string key)
        {
            Assert.True(HyperparameterTrainer.IsLiveAvailableFeature(key));
        }

        // ---------- Options defaults (item 14) ----------

        [Fact]
        public void OptionsDefaultsMatchShippedAppsettingsValues()
        {
            var empty = new ConfigurationBuilder().Build();

            var betting = BettingOptions.Bind(empty);
            Assert.Equal(0.02m, betting.CommissionRate);

            var training = TrainingOptions.Bind(empty);
            Assert.False(training.LightGbmEnsembleMember);
            Assert.False(training.KeepUnpricedRunners);
            Assert.True(training.RequirePreOffPrice);
            Assert.Equal(42, training.Seed);
            Assert.Equal(128, training.RaceBatchSize);
            Assert.Equal(new DateTime(2017, 1, 1), training.MinimumRaceDate);
            Assert.Equal(3, training.EnsembleSize);
            Assert.Equal("Arithmetic", training.EnsembleCombination);
            Assert.Equal(0.1f, training.AuxiliaryPlaceLossWeight);
        }

        [Fact]
        public void OptionsBindConfiguredValuesOverDefaults()
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Betting:CommissionRate"] = "0.05",
                    ["Training:Seed"] = "7",
                    ["Training:LightGbmEnsembleMember"] = "true",
                })
                .Build();

            Assert.Equal(0.05m, BettingOptions.Bind(config).CommissionRate);
            var training = TrainingOptions.Bind(config);
            Assert.Equal(7, training.Seed);
            Assert.True(training.LightGbmEnsembleMember);
        }

        // ---------- Weather cancellation (item 7) ----------

        private sealed class DelayingHandler : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
        }

        [Fact]
        public void WeatherFetchHonoursCancellationToken()
        {
            using var http = new HttpClient(new DelayingHandler());
            using var client = new OpenMeteoWeatherClient(
                "https://example.invalid/archive",
                "https://example.invalid/forecast",
                timeoutSeconds: 20,
                pastDays: 14,
                forecastDays: 16,
                httpClient: http);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Assert.ThrowsAny<OperationCanceledException>(() =>
                client.GetArchive(
                    courseId: 1,
                    latitude: 51.5,
                    longitude: -0.1,
                    timeZoneId: "Europe/London",
                    startDate: DateTime.Today.AddDays(-2),
                    endDate: DateTime.Today,
                    cancellationToken: cts.Token));
        }

        // ---------- BetfairNavigationService laziness (item 12) ----------

        [Fact]
        public void BetfairNavigationServiceDoesNotLaunchDriverOrThrowOnResolve()
        {
            var empty = new ConfigurationBuilder().Build();
            using var service = new BetfairNavigationService(empty);

            // Credentials are only demanded at the point of use, not at resolve time.
            var ex = Assert.Throws<InvalidOperationException>(() => _ = service.Driver);
            Assert.Contains("not configured", ex.Message);
        }

        // ---------- IRacingRepository loud defaults (item 13) ----------

        private sealed class MinimalRacingRepository : IRacingRepository
        {
            public void InsertRaceScreen(RaceScreen screen) { }
            public void InsertRunnerFlow(RunnerFlow flow) { }
            public int UpsertUpcomingRace(UpcomingRace race) => 0;
            public UpcomingRace? FindUpcomingRace(DateTime raceDate, string? raceTitle, string? venueName) => null;
            public UpcomingRace? GetUpcomingRaceByMarketId(string? marketId) => null;
        }

        [Fact]
        public void PartialRepositoryDefaultsFailLoudlyInsteadOfGuessing()
        {
            // Default interface members are only reachable through the interface type.
            IRacingRepository repo = new MinimalRacingRepository();
            Assert.Throws<NotImplementedException>(() => repo.HasPlacedBet("1.123"));
            Assert.Throws<NotImplementedException>(() => repo.InsertPlacedBet(new PlacedBet()));
            Assert.Throws<NotImplementedException>(() => repo.BackfillRunStyles());
        }

        // ---------- CloneParameter coverage (item 10) ----------

        private static readonly string[] ExpectedTemplateFields =
        {
            nameof(MLParameter.RunDate),
            nameof(MLParameter.EarliestTrainingDate),
            nameof(MLParameter.Units),
            nameof(MLParameter.Dropout),
            nameof(MLParameter.Layers),
            nameof(MLParameter.LearningRate),
            nameof(MLParameter.Epochs),
            nameof(MLParameter.BatchSize),
            nameof(MLParameter.Folds),
            nameof(MLParameter.Fold),
            nameof(MLParameter.Objective),
            nameof(MLParameter.MarketOffsetMode),
            nameof(MLParameter.MarketBlind),
            nameof(MLParameter.BlendModelWeight),
            nameof(MLParameter.BlendMarketWeight),
            nameof(MLParameter.NormalizationMode),
            nameof(MLParameter.FeatureBlocks),
            nameof(MLParameter.RaceBatchSize),
            nameof(MLParameter.WinRateAlpha),
            nameof(MLParameter.WinRateBeta),
            nameof(MLParameter.Seed),
        };

        [Fact]
        public void CloneParameterCopiesTemplateFieldsAndResetsResultFields()
        {
            var method = typeof(HyperparameterController).GetMethod(
                "CloneParameter",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(method);

            var source = new MLParameter
            {
                Id = 77,
                Units = 128,
                Epochs = 9,
                FeatureBlocks = "Pace",
                Seed = 1,
                TrainAccuracy = 0.5,
                ModelArtifact = "weights.json",
            };
            var clone = (MLParameter)method!.Invoke(null, new object[] { source, 42 })!;

            Assert.Equal(42, clone.Seed);
            Assert.Equal(128, clone.Units);
            Assert.Equal(9, clone.Epochs);
            Assert.Equal("Pace", clone.FeatureBlocks);
            Assert.Equal(0, clone.Id);
            Assert.Null(clone.TrainAccuracy);
            Assert.Null(clone.ModelArtifact);
        }

        [Fact]
        public void CloneParameterFieldCoverageIsPinned()
        {
            var allProperties = typeof(MLParameter).GetProperties()
                .Select(property => property.Name)
                .ToHashSet();
            var copied = allProperties.Except(HyperparameterController.CloneExcludedFieldNames).ToHashSet();
            Assert.True(
                copied.SetEquals(ExpectedTemplateFields),
                "Template fields drifted. Copied: " + string.Join(", ", copied.OrderBy(x => x)) +
                " | Expected: " + string.Join(", ", ExpectedTemplateFields.OrderBy(x => x)));
        }

        // ---------- CLI argument parsing (item 9) ----------

        [Fact]
        public void ReadOptionReturnsValueAndDoesNotMistakeNextFlagForValue()
        {
            var args = new[] { "--id", "85", "--output", "report.json" };
            Assert.Equal("85", CliArguments.ReadOption(args, "--id"));
            Assert.Equal("report.json", CliArguments.ReadOption(args, "--output"));

            var dangling = new[] { "--id", "--output", "report.json" };
            Assert.Null(CliArguments.ReadOption(dangling, "--id"));
            Assert.True(CliArguments.HasFlag(dangling, "--output"));
            Assert.False(CliArguments.HasFlag(dangling, "--missing"));
        }
    }
}
