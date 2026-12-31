using System;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Scraping;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Periodically captures today's and upcoming BHA racecards so late
    /// declarations, going updates and non-runners are preserved as timestamped
    /// versions. Disabled unless RacecardCapture:Enabled is true.
    /// </summary>
    public sealed class BhaRacecardSnapshotScheduler : BackgroundService
    {
        private readonly BhaRacecardIngestionService _ingestion;
        private readonly IConfiguration _configuration;
        private readonly ILogger<BhaRacecardSnapshotScheduler> _logger;

        public BhaRacecardSnapshotScheduler(
            BhaRacecardIngestionService ingestion,
            IConfiguration configuration,
            ILogger<BhaRacecardSnapshotScheduler> logger)
        {
            _ingestion = ingestion ?? throw new ArgumentNullException(nameof(ingestion));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!(_configuration.GetValue<bool?>("RacecardCapture:Enabled") ?? false))
            {
                return;
            }

            int intervalMinutes = Math.Clamp(
                _configuration.GetValue<int?>("RacecardCapture:IntervalMinutes") ?? 30,
                5,
                1440);
            int daysAhead = Math.Clamp(
                _configuration.GetValue<int?>("RacecardCapture:DaysAhead") ?? 1,
                0,
                7);
            int startHour = Math.Clamp(
                _configuration.GetValue<int?>("RacecardCapture:StartHour") ?? 7,
                0,
                23);
            int endHour = Math.Clamp(
                _configuration.GetValue<int?>("RacecardCapture:EndHour") ?? 23,
                startHour + 1,
                24);

            // Let the web host start and serve the home page before the first
            // racecard capture begins.
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    DateTime ukNow = BhaRacecardParser.ToUkLocal(DateTime.UtcNow);
                    if (ukNow.Hour >= startHour && ukNow.Hour < endHour)
                    {
                        DateTime today = ukNow.Date;
                        var summary = await _ingestion.CaptureDateRangeAsync(
                            today,
                            today.AddDays(daysAhead),
                            maxDays: null,
                            skipStartedRaces: true,
                            log: null,
                            cancellationToken: stoppingToken).ConfigureAwait(false);
                        // Scheduler uses the full card path; fixtures-only is a CLI backfill option.
                        _logger.LogInformation(
                            "BHA racecard capture at {Time:HH:mm}: {Racecards} new racecard version(s), " +
                            "{Conditions} condition version(s), {Warnings} warning(s).",
                            ukNow,
                            summary.RacecardSnapshotsInserted,
                            summary.ConditionSnapshotsInserted,
                            summary.Warnings);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "BHA racecard snapshot capture failed.");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), stoppingToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
