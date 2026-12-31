using System;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Data;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Periodically captures Irish racecards, official going notes and IHRB
    /// ground reports prospectively. Controlled by HriRacecardCapture:Enabled.
    /// </summary>
    public sealed class HriRacecardSnapshotScheduler : BackgroundService
    {
        private readonly HriRacecardIngestionService _ingestion;
        private readonly IConfiguration _configuration;
        private readonly ILogger<HriRacecardSnapshotScheduler> _logger;

        public HriRacecardSnapshotScheduler(
            HriRacecardIngestionService ingestion,
            IConfiguration configuration,
            ILogger<HriRacecardSnapshotScheduler> logger)
        {
            _ingestion = ingestion ?? throw new ArgumentNullException(nameof(ingestion));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!(_configuration.GetValue<bool?>("HriRacecardCapture:Enabled") ?? true))
            {
                return;
            }

            int intervalMinutes = Math.Clamp(
                _configuration.GetValue<int?>("HriRacecardCapture:IntervalMinutes") ?? 30,
                5,
                1440);
            int daysAhead = Math.Clamp(
                _configuration.GetValue<int?>("HriRacecardCapture:DaysAhead") ?? 1,
                0,
                7);
            int startHour = Math.Clamp(
                _configuration.GetValue<int?>("HriRacecardCapture:StartHour") ?? 7,
                0,
                23);
            int endHour = Math.Clamp(
                _configuration.GetValue<int?>("HriRacecardCapture:EndHour") ?? 23,
                startHour + 1,
                24);

            // Let the web host start and serve the home page before the first
            // racecard/ground-report capture begins.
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
                    DateTime nowLocal = DateTime.Now;
                    if (nowLocal.Hour >= startHour && nowLocal.Hour < endHour)
                    {
                        var summary = await _ingestion.CaptureDateRangeAsync(
                            nowLocal.Date,
                            nowLocal.Date.AddDays(daysAhead),
                            maxDays: null,
                            skipStartedRaces: true,
                            includeGroundReports: true,
                            groundReportsOnly: false,
                            log: null,
                            cancellationToken: stoppingToken).ConfigureAwait(false);
                        _logger.LogInformation(
                            "HRI racecard capture at {Time:HH:mm}: {Racecards} new racecard version(s), " +
                            "{Conditions} condition version(s), {Ground} ground updates read, {Warnings} warning(s).",
                            nowLocal,
                            summary.RacecardSnapshotsInserted,
                            summary.ConditionSnapshotsInserted,
                            summary.GroundUpdatesRead,
                            summary.Warnings);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "HRI racecard/ground report capture failed.");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
