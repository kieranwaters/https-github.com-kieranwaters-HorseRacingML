using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Captures live Betfair order-book snapshots around T-60/30/15/5 for the
    /// today's race tabs. Controlled by BetfairBookCapture:Enabled and opt-in
    /// in the sense that it requires configured Betfair credentials; it never
    /// places bets.
    /// </summary>
    public sealed class BetfairBookCaptureScheduler : BackgroundService
    {
        private readonly BetfairBookCaptureService _service;
        private readonly IConfiguration _configuration;
        private readonly ILogger<BetfairBookCaptureScheduler> _logger;

        public BetfairBookCaptureScheduler(
            BetfairBookCaptureService service,
            IConfiguration configuration,
            ILogger<BetfairBookCaptureScheduler> logger)
        {
            _service = service ?? throw new ArgumentNullException(nameof(service));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!(_configuration.GetValue<bool?>("BetfairBookCapture:Enabled") ?? false))
            {
                return;
            }

            int intervalMinutes = Math.Clamp(
                _configuration.GetValue<int?>("BetfairBookCapture:IntervalMinutes") ?? 5,
                1,
                60);
            int startHour = Math.Clamp(
                _configuration.GetValue<int?>("BetfairBookCapture:StartHour") ?? 8,
                0,
                23);
            int endHour = Math.Clamp(
                _configuration.GetValue<int?>("BetfairBookCapture:EndHour") ?? 23,
                startHour + 1,
                24);
            int toleranceMinutes = Math.Clamp(
                _configuration.GetValue<int?>("BetfairBookCapture:ToleranceMinutes") ?? 3,
                1,
                15);
            string windowsConfig = _configuration.GetValue<string>("BetfairBookCapture:Windows") ?? "60,30,15,5";
            var windows = windowsConfig
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(token => int.TryParse(token, out var value) ? value : 0)
                .Where(value => value > 0)
                .Distinct()
                .OrderByDescending(value => value)
                .ToArray();

            // Do not block host startup or race the home page with a browser
            // login/scrape. The first capture runs after the web app is up.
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
                    DateTime now = DateTime.Now;
                    if (now.Hour >= startHour && now.Hour < endHour)
                    {
                        var summary = await _service.CaptureAsync(
                            windows,
                            toleranceMinutes,
                            includeAllUpcoming: false,
                            log: null,
                            cancellationToken: stoppingToken).ConfigureAwait(false);
                        if (summary.MarketsCaptured > 0 || summary.Warnings > 0)
                        {
                            _logger.LogInformation(
                                "Betfair book capture at {Time:HH:mm}: {Markets} markets, {Snapshots} new snapshots, {Warnings} warning(s).",
                                now,
                                summary.MarketsCaptured,
                                summary.MarketBookSnapshotsInserted,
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
                    _logger.LogWarning(ex, "Betfair book capture failed.");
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
