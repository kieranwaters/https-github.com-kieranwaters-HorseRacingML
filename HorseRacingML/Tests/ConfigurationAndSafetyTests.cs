using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Cli.Commands;
using HorseRacingML.Configuration;
using HorseRacingML.Jobs;
using HorseRacingML.ML;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class ConfigurationAndSafetyTests
    {
        private static IConfiguration LoadAppSettings()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            Assert.True(File.Exists(path), $"Expected appsettings.json at {path}.");
            return new ConfigurationBuilder()
                .AddJsonFile(path, optional: false, reloadOnChange: false)
                .Build();
        }

        private static void AssertSamePublicValues(object expected, object actual, string label)
        {
            var differences = new List<string>();
            foreach (var property in expected.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanRead)
                {
                    continue;
                }

                var expectedValue = property.GetValue(expected);
                var actualValue = property.GetValue(actual);
                if (!Equals(expectedValue, actualValue))
                {
                    differences.Add($"{property.Name}: appsettings={expectedValue ?? "<null>"} defaults={actualValue ?? "<null>"}");
                }
            }

            Assert.True(
                differences.Count == 0,
                $"{label} property defaults drifted from appsettings.json: " + string.Join("; ", differences));
        }

        [Fact]
        public void TrainingOptionsDefaultsMatchAppSettings()
        {
            var config = LoadAppSettings();
            var fromAppSettings = TrainingOptions.Bind(config);
            var defaults = new TrainingOptions();

            AssertSamePublicValues(fromAppSettings, defaults, nameof(TrainingOptions));
            Assert.Equal(FeatureBlocks.Default, FeatureBlockNames.Parse(defaults.FeatureBlocks));
        }

        [Fact]
        public void BettingOptionsDefaultsMatchAppSettings()
        {
            var config = LoadAppSettings();
            var fromAppSettings = BettingOptions.Bind(config);
            var defaults = new BettingOptions();

            AssertSamePublicValues(fromAppSettings, defaults, nameof(BettingOptions));
            Assert.False(defaults.AllowAutomatedBetExecution);
            Assert.False(defaults.EnableSnapshotScheduler);
        }

        [Fact]
        public void ParseAllCoversEveryIndividualFeatureBlock()
        {
            var parsed = FeatureBlockNames.Parse("all");
            Assert.Equal(FeatureBlockNames.All, parsed);
            foreach (var block in FeatureBlockNames.IndividualBlocks())
            {
                Assert.True(
                    parsed.HasFlag(block),
                    $"FeatureBlockNames.Parse(\"all\") is missing {FeatureBlockNames.Format(block)}.");
                Assert.True(
                    FeatureBlockNames.All.HasFlag(block),
                    $"FeatureBlockNames.All is missing {FeatureBlockNames.Format(block)}.");
            }

            Assert.True(parsed.HasFlag(FeatureBlocks.MarketMovementDetail));
        }

        [Fact]
        public void UnknownFeatureBlockNameIsRejected()
        {
            var ex = Assert.Throws<ArgumentException>(() => FeatureBlockNames.Parse("Pace,NotARealBlock"));
            Assert.Contains("NotARealBlock", ex.Message);
        }

        [Fact]
        public void SnapshotSchedulerQueuesDedicatedReportOnlyJobKind()
        {
            Assert.Equal(BackgroundJobKind.MarketSnapshot, MarketSnapshotScheduler.ScheduledJobKind);
            Assert.NotEqual(BackgroundJobKind.AutomateBets, MarketSnapshotScheduler.ScheduledJobKind);
            Assert.Equal(BackgroundJobKind.MarketSnapshot, new MarketSnapshotJobHandler().Kind);
            Assert.Equal(BackgroundJobKind.AutomateBets, new AutomateBetsJobHandler().Kind);
        }

        [Fact]
        public void DayReportRunsAsGeneralLaneBackgroundJob()
        {
            Assert.Equal(BackgroundJobKind.DayReport, new DayReportJobHandler().Kind);
            Assert.False(BackgroundJobQueue.UsesTrainingLane(BackgroundJobKind.DayReport));
            Assert.True(BackgroundJobQueue.UsesTrainingLane(BackgroundJobKind.TrainAI));
            Assert.True(BackgroundJobQueue.UsesTrainingLane(BackgroundJobKind.SimulatorPrepare));
        }

        [Fact]
        public void AutomatedBetExecutionRequiresExplicitOptIn()
        {
            Assert.Throws<InvalidOperationException>(
                () => BetfairNavigationService.EnsureAutomatedBetExecutionAllowed(false));
            BetfairNavigationService.EnsureAutomatedBetExecutionAllowed(true);
        }

        [Fact]
        public void BackgroundJobQueueUsesSeparateTrainingAndGeneralLanes()
        {
            var store = new BackgroundJobStore();
            var queue = new BackgroundJobQueue(store);
            var payload = new Dictionary<string, string?>();

            Assert.True(queue.TryEnqueue(BackgroundJobKind.TrainAI, "train", payload));
            Assert.True(queue.TryEnqueue(BackgroundJobKind.BackfillWeather, "weather", payload));

            Assert.True(queue.TrainingReader.TryRead(out var training));
            Assert.Equal(BackgroundJobKind.TrainAI, training.Kind);
            Assert.True(queue.GeneralReader.TryRead(out var general));
            Assert.Equal(BackgroundJobKind.BackfillWeather, general.Kind);
            Assert.False(queue.TrainingReader.TryRead(out _));
            Assert.False(queue.GeneralReader.TryRead(out _));
        }

        [Fact]
        public void BackgroundJobStorePrunesOldCompletedJobs()
        {
            var store = new BackgroundJobStore();
            for (var i = 0; i < BackgroundJobStore.MaxRetainedJobs + 5; i++)
            {
                var job = store.TryCreate(BackgroundJobKind.BackfillWeather, "job " + i);
                Assert.NotNull(job);
                store.MarkSucceeded(job!.Id, "done");
                store.Release(job.Id);
            }

            Assert.Equal(BackgroundJobStore.MaxRetainedJobs, store.List().Count);
        }

        [Fact]
        public void CliDispatcherMatchesCompoundFlagsAndDoesNotStealOptionFlags()
        {
            var dispatcher = new CliCommandDispatcher(new ICliCommand[]
            {
                new BackfillDrawCommand(),
                new WeatherBackfillCommand(),
                new BackfillRunStylesCommand(),
                new TrainBestCommand(),
                new BenchmarkBestCommand()
            });

            Assert.IsType<WeatherBackfillCommand>(
                dispatcher.Find(new[] { "--backfill-weather", "--from", "2024-01-01" }));
            Assert.IsType<BackfillDrawCommand>(
                dispatcher.Find(new[] { "--backfill-price-data" }));
            Assert.IsType<BackfillDrawCommand>(
                dispatcher.Find(new[] { "--backfill-draw" }));
            Assert.IsType<TrainBestCommand>(
                dispatcher.Find(new[] { "--train-full" }));
            Assert.IsType<BackfillRunStylesCommand>(
                dispatcher.Find(new[] { "--backfill-run-styles" }));
            Assert.Null(dispatcher.Find(new[] { "--from", "2024-01-01" }));
            Assert.Null(dispatcher.Find(new[] { "--output", "report.json" }));
        }

        [Fact]
        public void AllCliCommandsIgnorePureOptionFlags()
        {
            var commandTypes = typeof(ICliCommand).Assembly.GetTypes()
                .Where(type => typeof(ICliCommand).IsAssignableFrom(type) &&
                               !type.IsInterface &&
                               !type.IsAbstract)
                .ToList();
            Assert.True(commandTypes.Count >= 40, $"Expected the extracted CLI commands, found {commandTypes.Count}.");

            foreach (var type in commandTypes)
            {
                var command = (ICliCommand)Activator.CreateInstance(type)!;
                Assert.False(
                    command.Matches(new[] { "--from", "2024-01-01" }),
                    $"{type.Name} must not match the generic --from option.");
                Assert.False(
                    command.Matches(new[] { "--output", "report.json" }),
                    $"{type.Name} must not match the generic --output option.");
            }
        }

        private sealed class SlowHandler : HttpMessageHandler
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
        public async Task WeatherFetchAsyncHonoursCancellationToken()
        {
            using var http = new HttpClient(new SlowHandler());
            using var client = new OpenMeteoWeatherClient(
                "https://example.invalid/archive",
                "https://example.invalid/forecast",
                timeoutSeconds: 20,
                pastDays: 14,
                forecastDays: 16,
                httpClient: http);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                client.GetArchiveAsync(
                    courseId: 1,
                    latitude: 51.5,
                    longitude: -0.1,
                    timeZoneId: "Europe/London",
                    startDate: DateTime.Today.AddDays(-2),
                    endDate: DateTime.Today,
                    cancellationToken: cts.Token));
        }
    }
}
