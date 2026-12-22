using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Captures the multi-bookmaker odds panel and Timeform ratings around
    /// the T-60/30/15/5 pre-off windows. Controlled by
    /// OddsPanelCapture:Enabled (default true).
    /// </summary>
    public sealed class OddsPanelSnapshotScheduler : BackgroundService
    {
        private readonly OddsPanelIngestionService _ingestion;
        private readonly IConfiguration _configuration;
        private readonly ILogger<OddsPanelSnapshotScheduler> _logger;

        public OddsPanelSnapshotScheduler(
            OddsPanelIngestionService ingestion,
            IConfiguration configuration,
            ILogger<OddsPanelSnapshotScheduler> logger)
        {
            _ingestion = ingestion ?? throw new ArgumentNullException(nameof(ingestion));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!(_configuration.GetValue<bool?>("OddsPanelCapture:Enabled") ?? true))
            {
                return;
            }

            int intervalMinutes = Math.Clamp(
                _configuration.GetValue<int?>("OddsPanelCapture:IntervalMinutes") ?? 5,
                1,
                60);
            int startHour = Math.Clamp(
                _configuration.GetValue<int?>("OddsPanelCapture:StartHour") ?? 8,
                0,
                23);
            int endHour = Math.Clamp(
                _configuration.GetValue<int?>("OddsPanelCapture:EndHour") ?? 23,
                startHour + 1,
                24);
            int toleranceMinutes = Math.Clamp(
                _configuration.GetValue<int?>("OddsPanelCapture:ToleranceMinutes") ?? 3,
                1,
                15);
            string windowsConfig = _configuration.GetValue<string>("OddsPanelCapture:Windows") ?? "60,30,15,5";
            var windows = windowsConfig
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(token => int.TryParse(token, out var value) ? value : 0)
                .Where(value => value > 0)
                .Distinct()
                .OrderByDescending(value => value)
                .ToArray();

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    DateTime now = DateTime.Now;
                    if (now.Hour >= startHour && now.Hour < endHour)
                    {
                        var summary = await _ingestion.CaptureUpcomingAsync(
                            windows,
                            toleranceMinutes,
                            includeAllUpcoming: false,
                            log: null,
                            cancellationToken: stoppingToken).ConfigureAwait(false);
                        if (summary.RacesCaptured > 0 || summary.Warnings > 0)
                        {
                            _logger.LogInformation(
                                "Odds panel capture at {Time:HH:mm}: {Races} races, {Odds} new odds rows, " +
                                "{Ratings} new rating rows, {Warnings} warning(s).",
                                now,
                                summary.RacesCaptured,
                                summary.OddsRowsInserted,
                                summary.RatingRowsInserted,
                                summary.Warnings);
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Odds panel capture failed.");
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
