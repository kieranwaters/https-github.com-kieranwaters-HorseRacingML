using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Periodically runs a report-only market scan during racing hours so
    /// RunnerFlow receives pre-off price snapshots. It queues the dedicated
    /// <see cref="BackgroundJobKind.MarketSnapshot"/> job kind, which never
    /// places bets; it only records flows and reports value opportunities.
    /// Disabled by default because it needs Betfair credentials and Chrome.
    /// </summary>
    public sealed class MarketSnapshotScheduler : BackgroundService
    {
        private readonly BackgroundJobQueue _queue;
        private readonly IConfiguration _configuration;
        private readonly ILogger<MarketSnapshotScheduler> _logger;

        public MarketSnapshotScheduler(
            BackgroundJobQueue queue,
            IConfiguration configuration,
            ILogger<MarketSnapshotScheduler> logger)
        {
            _queue = queue;
            _configuration = configuration;
            _logger = logger;
        }

        internal static BackgroundJobKind ScheduledJobKind => BackgroundJobKind.MarketSnapshot;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!(_configuration.GetValue<bool?>("Betting:EnableSnapshotScheduler") ?? false))
            {
                return;
            }

            int intervalMinutes = Math.Clamp(
                _configuration.GetValue<int?>("Betting:SnapshotIntervalMinutes") ?? 10,
                1,
                120);
            int startHour = Math.Clamp(
                _configuration.GetValue<int?>("Betting:SnapshotStartHour") ?? 11,
                0,
                23);
            int endHour = Math.Clamp(
                _configuration.GetValue<int?>("Betting:SnapshotEndHour") ?? 22,
                startHour + 1,
                24);

            // Do not queue a market scan before the web host is accepting
            // requests.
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
                    var now = DateTime.Now;
                    if (now.Hour >= startHour && now.Hour < endHour)
                    {
                        var queued = _queue.TryEnqueue(
                            ScheduledJobKind,
                            "Market snapshot",
                            new Dictionary<string, string?>());
                        if (queued)
                        {
                            _logger.LogInformation(
                                "Queued market snapshot scan at {Time:HH:mm}.",
                                now);
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Market snapshot scheduler failed to queue a scan.");
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
