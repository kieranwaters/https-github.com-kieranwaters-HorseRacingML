using System.Text.Json;
using HorseRacingML.Cli;
using HorseRacingML.Cli.Commands;
using HorseRacingML.Controllers;
using HorseRacingML.Data;
using HorseRacingML.Jobs;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var builder = WebApplication.CreateBuilder(args);

// Keep a small diagnostic log outside the repo. ASP.NET logs normally go to
// the console, which is lost when a long-running training request kills the
// process or the terminal is closed.
static void AppendDiagnosticLog(string message)
{
    try
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HorseRacingML",
            "logs");
        Directory.CreateDirectory(directory);
        File.AppendAllText(
            Path.Combine(directory, $"app-{DateTime.UtcNow:yyyyMMdd}.log"),
            $"{DateTime.UtcNow:O} {message}{Environment.NewLine}");
    }
    catch
    {
        // Diagnostics must never take the app down.
    }
}

AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
    AppendDiagnosticLog($"Unhandled exception: {eventArgs.ExceptionObject}");
TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
{
    AppendDiagnosticLog($"Unobserved task exception: {eventArgs.Exception}");
    eventArgs.SetObserved();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    AppendDiagnosticLog("Process exiting.");

var connectionString = builder.Configuration.GetConnectionString("HorseRacingDb")
    ?? throw new InvalidOperationException("Connection string 'HorseRacingDb' is not configured.");

// Create the local database and its schema on first run so the app does not
// depend on a database that was set up by hand outside of source control.
// This runs before every CLI command below (it previously sat mid-file, so
// commands above it silently assumed the database already existed).
DatabaseBootstrapper.EnsureDatabase(connectionString);

// Add services to the container.
builder.Services.AddControllersWithViews();

// Strongly-typed configuration validated at startup. Services that still
// take IConfiguration bind through the same POCOs (TrainingOptions.Bind
// etc.), so there is one source of defaults for both paths.
builder.Services.AddOptions<HorseRacingML.Configuration.TrainingOptions>()
    .BindConfiguration("Training")
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<HorseRacingML.Configuration.BettingOptions>()
    .BindConfiguration("Betting")
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<HorseRacingML.Configuration.WeatherOptions>()
    .BindConfiguration("Weather")
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Register the repository so parsed data can be inserted into the database
builder.Services.AddScoped(_ => new RacingRepository(connectionString));

// TensorFlow trainer for running models on the GPU
builder.Services.AddSingleton<HyperparameterTrainer>();
builder.Services.AddSingleton<BettingSimulatorStore>();
builder.Services.AddScoped<SimulatorSnapshotService>();
builder.Services.AddSingleton<BetfairNavigationService>();
builder.Services.AddTransient<RaceResultsScraper>();
builder.Services.AddSingleton<ScrapingStatusService>();
builder.Services.AddHostedService<MarketSnapshotScheduler>();

// Weather ingestion. The client and repository are singletons because the
// backfill is long-running and the daily rows are cached in SQL Server.
builder.Services.AddSingleton(_ => new WeatherRepository(connectionString));
builder.Services.AddSingleton(_ => new OpenMeteoWeatherClient(builder.Configuration));
builder.Services.AddSingleton<WeatherBackfillService>();
builder.Services.AddSingleton<WeatherStatusService>();

// Racing TV sectionals and breeding. The client serialises and rate-limits
// requests, so a single singleton can safely serve both backfills.
builder.Services.AddSingleton(_ => new RacingTvRepository(connectionString));
builder.Services.AddSingleton(_ => new RacingTvClient(builder.Configuration));
builder.Services.AddSingleton<RacingTvBackfillService>();
builder.Services.AddSingleton<RacingTvStatusService>();

// BHA racecard snapshots, official going/course conditions, non-runners and
// canonical horse source identities. The scheduler is controlled by
// RacecardCapture:Enabled.
builder.Services.AddSingleton(_ => new BhaRacecardClient(builder.Configuration));
builder.Services.AddSingleton(_ => new BhaRacecardRepository(connectionString));
builder.Services.AddSingleton<BhaRacecardIngestionService>();
builder.Services.AddHostedService<BhaRacecardSnapshotScheduler>();

// Irish racecards, official going and IHRB ground reports. The scheduler is
// controlled by HriRacecardCapture:Enabled and writes into the same snapshot
// tables as the BHA feed with Source='HRI'/'IHRB'.
builder.Services.AddSingleton(_ => new HriRacecardClient(builder.Configuration));
builder.Services.AddSingleton<HriRacecardIngestionService>();
builder.Services.AddHostedService<HriRacecardSnapshotScheduler>();

// Multi-bookmaker odds panel + Timeform ratings snapshots (Sporting Life
// racecards) and ordered Betfair book/liquidity snapshots.
builder.Services.AddSingleton(_ => new MarketDataRepository(connectionString));
builder.Services.AddSingleton(_ => new SportingLifeRacecardClient(builder.Configuration));
builder.Services.AddSingleton<OddsPanelIngestionService>();
builder.Services.AddHostedService<OddsPanelSnapshotScheduler>();
builder.Services.AddSingleton<BetfairBookCaptureService>();
builder.Services.AddHostedService<BetfairBookCaptureScheduler>();

// Background job pipeline. Jobs run outside the HTTP request path and are
// protected against duplicate concurrent submissions by kind.
builder.Services.AddSingleton<BackgroundJobStore>();
builder.Services.AddSingleton<BackgroundJobQueue>();
builder.Services.AddScoped<IBackgroundJobHandler, ScrapeRaceResultsJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, BackfillRunStylesJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, BackfillWeatherJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, BackfillSectionalsJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, BackfillBreedingJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, TrainAIJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, CustomTrainingJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, SimulatorPrepareJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, AutomateBetsJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, MarketSnapshotJobHandler>();
builder.Services.AddScoped<IBackgroundJobHandler, DayReportJobHandler>();
builder.Services.AddScoped<MarketAutomationService>();
builder.Services.AddScoped<TrainingOrchestrationService>();
builder.Services.AddHostedService<BackgroundJobWorker>();

// CLI command handlers (each flag branch is a class behind the dispatcher).
builder.Services.AddSingleton<ICliCommand, BenchmarkBestCommand>();
builder.Services.AddSingleton<ICliCommand, TrainBestCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkBlocksCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkLightgbmCommand>();
builder.Services.AddSingleton<ICliCommand, TunePaceCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillRunStylesCommand>();
builder.Services.AddSingleton<ICliCommand, ClvReportCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillResultsCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillDrawCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillMarketMovementCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillDistanceBeatenCommand>();
builder.Services.AddSingleton<ICliCommand, BetfairHistoricalProbeCommand>();
builder.Services.AddSingleton<ICliCommand, DownloadBetfairHistoricalCommand>();
builder.Services.AddSingleton<ICliCommand, ImportHriCommand>();
builder.Services.AddSingleton<ICliCommand, ImportOverseasFormCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillHriPedigreeCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillHriMetadataCommand>();
builder.Services.AddSingleton<ICliCommand, ImportBetfairHistoricalCommand>();
builder.Services.AddSingleton<ICliCommand, RacingtvStatusCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillSectionalsCommand>();
builder.Services.AddSingleton<ICliCommand, BackfillAtrSectionalsCommand>();
builder.Services.AddSingleton<ICliCommand, SyncBhaRacecardsCommand>();
builder.Services.AddSingleton<ICliCommand, ImportBhaStewardsCommand>();
builder.Services.AddSingleton<ICliCommand, ImportTattersallsSalesCommand>();
builder.Services.AddSingleton<ICliCommand, ScrapePre1988Command>();
builder.Services.AddSingleton<ICliCommand, CleanPre1988Command>();
builder.Services.AddSingleton<ICliCommand, BenchmarkPre1988AbCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkPre1988MlpAbCommand>();
builder.Services.AddSingleton<ICliCommand, BhaRacecardStatusCommand>();
builder.Services.AddSingleton<ICliCommand, SyncHriRacecardsCommand>();
builder.Services.AddSingleton<ICliCommand, SyncOddsPanelCommand>();
builder.Services.AddSingleton<ICliCommand, ProbeBetfairBookCommand>();
builder.Services.AddSingleton<ICliCommand, CaptureBetfairBooksCommand>();
builder.Services.AddSingleton<ICliCommand, ProbeBetfairPlansCommand>();
builder.Services.AddSingleton<ICliCommand, ImportExternalDataCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkStackerCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkBenterCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkModelArchitectureCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkBettingAbCommand>();
builder.Services.AddSingleton<ICliCommand, WeatherStatusCommand>();
builder.Services.AddSingleton<ICliCommand, WeatherBackfillCommand>();
builder.Services.AddSingleton<ICliCommand, EvaluateEnsembleCombinationCommand>();
builder.Services.AddSingleton<ICliCommand, ApplyFieldCalibrationCommand>();
builder.Services.AddSingleton<ICliCommand, ApplyRankBucketCalibrationCommand>();
builder.Services.AddSingleton<ICliCommand, ApplyModelRankBucketCalibrationCommand>();
builder.Services.AddSingleton<ICliCommand, ApplyMarketCalibrationCommand>();
builder.Services.AddSingleton<ICliCommand, ApplySimulatorCalibrationCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkCalibrationCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkSeedCalibrationCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkMultiseedEnsembleCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkMarketBlendCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkEpochSweepCommand>();
builder.Services.AddSingleton<ICliCommand, SweepRegularizationDevCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkFeatureBlocksDevCommand>();
builder.Services.AddSingleton<ICliCommand, StoreFeatureBlockReportCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkPairwiseCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkSuggestionsCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkDeepFmCommand>();
builder.Services.AddSingleton<ICliCommand, BlendEvaluateCommand>();
builder.Services.AddSingleton<ICliCommand, BenchmarkTailRiskCommand>();
builder.Services.AddSingleton<ICliCommand, TrainEnsembleCommand>();
builder.Services.AddSingleton<ICliCommand, RetrainFullEnsembleCommand>();
builder.Services.AddSingleton<ICliCommand, PrepareSimulatorCommand>();
builder.Services.AddSingleton<CliCommandDispatcher>();

var app = builder.Build();

var cliDispatcher = app.Services.GetRequiredService<CliCommandDispatcher>();
var cliCommand = cliDispatcher.Find(args);
if (cliCommand is not null)
{
    var cliContext = new CliCommandContext
    {
        Configuration = builder.Configuration,
        Services = app.Services,
        ConnectionString = connectionString
    };
    var cliExitCode = await cliCommand.ExecuteAsync(cliContext, args);
    if (cliExitCode != 0)
    {
        Environment.ExitCode = cliExitCode;
    }
    return;
}

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();

app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
