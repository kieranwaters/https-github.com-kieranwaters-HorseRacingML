using System;
using System.Linq;
using System.Threading.Tasks;
using HorseRacingML.Data;
using HorseRacingML.Jobs;
using HorseRacingML.ML;
using HorseRacingML.Scraping;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Runs the two Betfair market-scan job kinds through explicit execution
    /// modes: automated betting (destructive, requires the config opt-in) and
    /// market snapshots (report-only, never clicks bet buttons).
    /// </summary>
    public sealed class MarketAutomationService
    {
        private readonly RacingRepository _repository;
        private readonly HyperparameterTrainer _trainer;
        private readonly BetfairNavigationService _betfair;
        private readonly ScrapingStatusService _status;
        private readonly ILogger<MarketAutomationService> _logger;

        public MarketAutomationService(
            RacingRepository repository,
            HyperparameterTrainer trainer,
            BetfairNavigationService betfair,
            ScrapingStatusService status,
            ILogger<MarketAutomationService> logger)
        {
            _repository = repository;
            _trainer = trainer;
            _betfair = betfair;
            _status = status;
            _logger = logger;
        }

        public Task RunAutomatedBetsAsync(JobExecutionContext context)
            => RunAsync(context, executeBets: true);

        public Task RunMarketSnapshotAsync(JobExecutionContext context)
            => RunAsync(context, executeBets: false);

        private async Task RunAsync(JobExecutionContext context, bool executeBets)
        {
            try
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var recommendations = executeBets
                    ? await _betfair.LoginAndPlaceBackBetsAsync(
                        _repository,
                        _trainer,
                        bhaSnapshots: null,
                        cancellationToken: context.CancellationToken).ConfigureAwait(false)
                    : await _betfair.LoginAndScanOpenRaceTabsAsync(
                        _repository,
                        _trainer,
                        bhaSnapshots: null,
                        cancellationToken: context.CancellationToken).ConfigureAwait(false);

                string message;
                if (recommendations.Count > 0)
                {
                    var best = recommendations
                        .OrderByDescending(r => r.Differential)
                        .ThenByDescending(r => r.KellyFraction)
                        .First();

                    var horse = string.IsNullOrWhiteSpace(best.HorseName) ? "selection" : best.HorseName;
                    var race = string.IsNullOrWhiteSpace(best.RaceTitle) ? "race" : best.RaceTitle;
                    var venue = string.IsNullOrWhiteSpace(best.VenueName) ? string.Empty : $" at {best.VenueName}";
                    message = executeBets
                        ? $"Best value bet: {horse}{venue} ({race})."
                        : $"Market snapshot complete: best value candidate {horse}{venue} ({race}); no bets placed.";
                }
                else
                {
                    message = executeBets
                        ? "No positive expected value opportunities were found while scanning markets."
                        : "Market snapshot complete: no positive expected value opportunities were found; no bets placed.";
                }

                _status.Update(message);
                context.Report(message, 100);
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    executeBets ? "Automated betting failed." : "Market snapshot scan failed.");
                var failure = executeBets
                    ? $"Automated betting failed: {ex.Message}"
                    : $"Market snapshot failed: {ex.Message}";
                _status.Update(failure);
                context.Report(failure, null);
                throw;
            }
        }
    }
}
