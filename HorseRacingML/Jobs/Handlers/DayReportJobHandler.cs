using System;
using System.Text.Json;
using System.Threading.Tasks;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.Models;
using HorseRacingML.ML;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Jobs
{
    /// <summary>
    /// Runs the Day Report scrape/scoring off the HTTP request thread. The
    /// report is stored in <see cref="DayReportStateStore"/> under the job id so
    /// the waiting page can redirect to the result once the job succeeds.
    /// </summary>
    public sealed class DayReportJobHandler : IBackgroundJobHandler
    {
        public BackgroundJobKind Kind => BackgroundJobKind.DayReport;

        public async Task ExecuteAsync(JobExecutionContext context)
        {
            var repository = context.Services.GetRequiredService<RacingRepository>();
            var trainer = context.Services.GetRequiredService<HyperparameterTrainer>();
            var betfair = context.Services.GetRequiredService<BetfairNavigationService>();
            var bhaRepository = context.Services.GetRequiredService<BhaRacecardRepository>();
            var status = context.Services.GetRequiredService<ScrapingStatusService>();
            var configuration = context.Services.GetRequiredService<IConfiguration>();
            var logger = context.Services.GetRequiredService<ILogger<DayReportJobHandler>>();
            var bettingOptions = BettingOptions.Bind(configuration);

            var mode = DayReportMode.AllRaces;
            if (context.Payload.TryGetValue("mode", out var modeText) &&
                Enum.TryParse<DayReportMode>(modeText, ignoreCase: true, out var parsedMode))
            {
                mode = parsedMode;
            }

            SimulatorFilterRequest? submittedFilter = null;
            if (context.Payload.TryGetValue("filterJson", out var filterJson) &&
                !string.IsNullOrWhiteSpace(filterJson))
            {
                try
                {
                    submittedFilter = JsonSerializer.Deserialize<SimulatorFilterRequest>(filterJson);
                }
                catch (JsonException ex)
                {
                    logger.LogWarning(ex, "Could not deserialize the Day Report filter payload; using defaults.");
                }
            }

            var submittedFilterFlag =
                context.Payload.TryGetValue("filterSubmitted", out var submittedText) &&
                bool.TryParse(submittedText, out var parsedSubmitted) &&
                parsedSubmitted;

            try
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                SimulatorFilterRequest appliedFilter;
                bool usingDefaultFilter = false;
                bool submitted = submittedFilterFlag && submittedFilter is not null;
                if (submitted)
                {
                    appliedFilter = submittedFilter!;
                }
                else if (mode == DayReportMode.FilteredRaces)
                {
                    var savedFilter = DayReportFilterStore.Load();
                    if (savedFilter is not null)
                    {
                        appliedFilter = savedFilter;
                    }
                    else
                    {
                        appliedFilter = DayReportRecommendationService.CreateRequestedFilter(0m, bettingOptions);
                        usingDefaultFilter = true;
                    }
                }
                else
                {
                    appliedFilter = DayReportRecommendationService.CreateRequestedFilter(0m, bettingOptions);
                    usingDefaultFilter = true;
                }

                IReadOnlyList<RacecardSnapshot>? snapshots = null;
                try
                {
                    snapshots = bhaRepository.GetLatestRacecards(
                        DateTime.Today.AddDays(-1),
                        DateTime.Today.AddDays(2));
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not load BHA racecard metadata for the day report.");
                }

                context.Report("Logging in to Betfair and scanning open race markets...", 10);
                var preFilter = mode == DayReportMode.FilteredRaces ? appliedFilter : null;
                var report = await betfair.LoginAndGenerateDayReportAsync(
                    repository,
                    trainer,
                    snapshots,
                    preFilter,
                    context.CancellationToken).ConfigureAwait(false);
                report.Mode = mode;

                // Stakes are always sized from the Betfair main-account balance
                // parsed during login when it was available.
                if (report.Bankroll > 0m)
                {
                    appliedFilter.StartingBankroll = report.Bankroll;
                }
                else if (usingDefaultFilter || appliedFilter.StartingBankroll <= 0m)
                {
                    appliedFilter.StartingBankroll = DayReportRecommendationService.DefaultStartingBankroll;
                }

                if (submitted)
                {
                    DayReportFilterStore.Save(appliedFilter);
                }

                DayReportRecommendationService.Apply(report, appliedFilter, snapshots);
                report.ReportKey = context.Record.Id.ToString("N");
                DayReportStateStore.Save(report, appliedFilter, snapshots);
                status.Update($"Day report generated at {DateTime.Now:G}.");
                context.Report($"Day report generated with {report.Races.Count} race(s).", 100);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Background Day Report failed.");
                status.Update($"Day report failed: {ex.Message}");
                context.Report($"Day report failed: {ex.Message}", null);
                throw;
            }
        }
    }
}
