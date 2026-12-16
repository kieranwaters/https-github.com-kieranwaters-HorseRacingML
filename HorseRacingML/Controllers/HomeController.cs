using HorseRacingML.Configuration;
using HorseRacingML.Jobs;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Data;
using HorseRacingML.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using System.Diagnostics;
using System.Threading.Tasks;
using HorseRacingML.ML;
using System.Globalization;
using System.Linq;

namespace HorseRacingML.Controllers
{
    public class HomeController : Controller
    {
        private readonly ILogger<HomeController> _logger;
        private readonly RacingRepository _repository;
        private readonly ScrapingStatusService _status;
        private readonly BackgroundJobQueue _jobQueue;
        private readonly BackgroundJobStore _jobStore;
        private readonly BettingOptions _bettingOptions;

        public HomeController(
            ILogger<HomeController> logger,
            RacingRepository repository,
            ScrapingStatusService status,
            BackgroundJobQueue jobQueue,
            BackgroundJobStore jobStore,
            IConfiguration configuration)
        {
            _logger = logger;
            _repository = repository;
            _status = status;
            _jobQueue = jobQueue;
            _jobStore = jobStore;
            _bettingOptions = BettingOptions.Bind(configuration);
        }
        public IActionResult CalculateFavouritesAccuracy()
        {
            var (includingJoint, excludingJoint, logLoss) = _repository.GetFavouriteAccuracy();
            var model = new FavouriteAccuracyViewModel
            {
                IncludingJoint = includingJoint,
                ExcludingJoint = excludingJoint,
                LogLoss = logLoss
            };
            return View(model);
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ScrapeRaceResults()
        {
            if (!_jobQueue.TryEnqueue(BackgroundJobKind.ScrapeRaceResults, "Scrape race results", new Dictionary<string, string?>()))
            {
                TempData["Message"] = "A scrape job is already running or queued.";
            }
            else
            {
                TempData["Message"] = "Scraping of recent race results has been queued.";
            }

            return RedirectToAction("Index");
        }

        [HttpGet]
        public IActionResult WeatherStatus([FromServices] WeatherStatusService weather)
        {
            return View(weather.BuildReport());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult BackfillWeather()
        {
            if (!_jobQueue.TryEnqueue(
                    BackgroundJobKind.BackfillWeather,
                    "Backfill weather",
                    new Dictionary<string, string?>()))
            {
                TempData["Message"] = "A weather backfill is already running or queued.";
            }
            else
            {
                TempData["Message"] =
                    "Weather backfill has been queued. It applies course coordinates and downloads " +
                    "Open-Meteo daily weather for every course with race history.";
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult BackfillSectionals()
        {
            if (!_jobQueue.TryEnqueue(
                    BackgroundJobKind.BackfillSectionals,
                    "Backfill sectionals",
                    new Dictionary<string, string?>()))
            {
                TempData["Message"] = "A sectionals backfill is already running or queued.";
            }
            else
            {
                TempData["Message"] =
                    "Sectional backfill has been queued. It downloads Racing TV / RaceiQ furlong " +
                    "splits for every matched British and Irish race from March 2023 onward.";
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult BackfillBreeding()
        {
            if (!_jobQueue.TryEnqueue(
                    BackgroundJobKind.BackfillBreeding,
                    "Backfill breeding",
                    new Dictionary<string, string?>()))
            {
                TempData["Message"] = "A breeding backfill is already running or queued.";
            }
            else
            {
                TempData["Message"] =
                    "Breeding backfill has been queued. It downloads sire, dam and damsire for " +
                    "runners from the Racing TV public racecards.";
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult RefreshWeather()
        {
            return EnqueueWeatherJob(
                WeatherBackfillMode.Refresh,
                "Refresh weather",
                "Weather refresh has been queued. It re-downloads daily weather (including the " +
                "extended variables) even for course-years that already have race rows.");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult PopulateWeatherFeatures()
        {
            return EnqueueWeatherJob(
                WeatherBackfillMode.CacheOnly,
                "Populate weather features",
                "Weather feature rebuild has been queued. It recomputes race features from the " +
                "cached CourseWeatherDaily rows without calling Open-Meteo.");
        }

        private IActionResult EnqueueWeatherJob(
            WeatherBackfillMode mode,
            string displayName,
            string queuedMessage)
        {
            var payload = new Dictionary<string, string?>
            {
                ["mode"] = mode.ToString()
            };

            if (!_jobQueue.TryEnqueue(BackgroundJobKind.BackfillWeather, displayName, payload))
            {
                TempData["Message"] = "A weather job is already running or queued.";
            }
            else
            {
                TempData["Message"] = queuedMessage;
            }

            return RedirectToAction(nameof(WeatherStatus));
        }

        [NonAction]
        public void RunAutomateBetsWork(JobExecutionContext context)
        {
            var betfair = context.Services.GetRequiredService<BetfairNavigationService>();
            var trainer = context.Services.GetRequiredService<HyperparameterTrainer>();
            try
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var recommendations = betfair
                    .LoginAndScrapeOpenRaceTabsAsync(_repository, trainer)
                    .GetAwaiter()
                    .GetResult();
                if (recommendations.Count > 0)
                {
                    var best = recommendations
                        .OrderByDescending(r => r.Differential)
                        .ThenByDescending(r => r.KellyFraction)
                        .First();

                    var horse = string.IsNullOrWhiteSpace(best.HorseName) ? "selection" : best.HorseName;
                    var race = string.IsNullOrWhiteSpace(best.RaceTitle) ? "race" : best.RaceTitle;
                    var venue = string.IsNullOrWhiteSpace(best.VenueName) ? string.Empty : $" at {best.VenueName}";
                    var message = $"Best value bet: {horse}{venue} ({race}).";
                    _status.Update(message);
                    context.Report(message, 100);
                }
                else
                {
                    const string message = "No positive expected value opportunities were found while scanning markets.";
                    _status.Update(message);
                    context.Report(message, 100);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Automated betting failed.");
                _status.Update($"Automated betting failed: {ex.Message}");
                context.Report($"Automated betting failed: {ex.Message}", null);
                throw;
            }
        }

        /// <summary>
        /// One-off/periodic backfill of parsed run styles from historical
        /// comments. Optional maxRows is useful for a smoke test before running
        /// the whole history.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult BackfillRunStyles(int? maxRows = null)
        {
            var payload = new Dictionary<string, string?>();
            if (maxRows.HasValue)
            {
                payload["maxRows"] = maxRows.Value.ToString();
            }

            if (!_jobQueue.TryEnqueue(BackgroundJobKind.BackfillRunStyles, "Backfill run styles", payload))
            {
                TempData["Message"] = "A backfill job is already running or queued.";
            }
            else
            {
                TempData["Message"] = "Run-style backfill has been queued.";
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult AutomateBets()
        {
            if (!_jobQueue.TryEnqueue(BackgroundJobKind.AutomateBets, "Automate bets", new Dictionary<string, string?>()))
            {
                TempData["Message"] = "An automated betting job is already running or queued.";
            }
            else
            {
                TempData["Message"] = "Automated betting has been queued.";
            }

            return RedirectToAction("Index");
        }

        public IActionResult Index()
        {
            ViewData["StatusMessage"] = _status.Message;
            ViewData["Jobs"] = _jobStore.List();
            return View();
        }
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DayReport(
            [FromServices] BetfairNavigationService betfair,
            [FromServices] HyperparameterTrainer trainer,
            [FromServices] BhaRacecardRepository bhaRepository,
            [FromForm] SimulatorFilterRequest? filter,
            bool filterSubmitted = false,
            DayReportMode mode = DayReportMode.AllRaces)
        {
            // Resolve the filter before scraping so the pre-filtered mode can
            // skip feature preparation and AI scoring for ineligible races.
            SimulatorFilterRequest appliedFilter;
            bool usingDefaultFilter = false;
            bool submittedFilter = filterSubmitted && filter is not null;
            if (submittedFilter)
            {
                appliedFilter = filter!;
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
                    appliedFilter = DayReportRecommendationService.CreateRequestedFilter(0m, _bettingOptions);
                    usingDefaultFilter = true;
                }
            }
            else
            {
                appliedFilter = DayReportRecommendationService.CreateRequestedFilter(0m, _bettingOptions);
                usingDefaultFilter = true;
            }

            IReadOnlyList<RacecardSnapshot>? snapshots = null;
            try
            {
                // Load before scraping so the same metadata is used by feature
                // preparation and by the report filter/display.
                snapshots = bhaRepository.GetLatestRacecards(
                    DateTime.Today.AddDays(-1),
                    DateTime.Today.AddDays(2));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not load BHA racecard metadata for the day report.");
            }

            var preFilter = mode == DayReportMode.FilteredRaces ? appliedFilter : null;
            var report = await betfair.LoginAndGenerateDayReportAsync(
                _repository,
                trainer,
                snapshots,
                preFilter);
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

            if (submittedFilter)
            {
                DayReportFilterStore.Save(appliedFilter);
            }

            DayReportRecommendationService.Apply(report, appliedFilter, snapshots);
            report.ReportKey = DayReportStateStore.Save(report, appliedFilter, snapshots);
            _status.Update($"Day report generated at {DateTime.Now:G}.");
            return View(report);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult RecalculateRaceAi(
            [FromServices] HyperparameterTrainer trainer,
            string reportKey,
            string marketId)
        {
            var state = DayReportStateStore.Get(reportKey);
            if (state is null)
            {
                _status.Update("Day report session expired; generate the Day Report again.");
                return RedirectToAction(nameof(Index));
            }

            var race = state.Report.Races.FirstOrDefault(candidate =>
                string.Equals(candidate.MarketId, marketId, StringComparison.OrdinalIgnoreCase));
            if (race is null)
            {
                _status.Update($"Race {marketId} was not found in the saved Day Report.");
                return View("DayReport", state.Report);
            }

            bool updated = DayReportRaceService.RecalculateAiOdds(race, trainer, out var warning);
            if (!updated)
            {
                race.AiWarning = warning;
            }

            DayReportRecommendationService.Apply(state.Report, state.Filter, state.Snapshots);
            _status.Update(updated
                ? $"Recalculated AI odds for {race.RaceTitle ?? race.MarketId} at {DateTime.Now:T}."
                : $"AI recalculation for {race.RaceTitle ?? race.MarketId} failed: {warning}");
            return View("DayReport", state.Report);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReparseRaceOdds(
            [FromServices] BetfairNavigationService betfair,
            [FromServices] HyperparameterTrainer trainer,
            string reportKey,
            string marketId)
        {
            var state = DayReportStateStore.Get(reportKey);
            if (state is null)
            {
                _status.Update("Day report session expired; generate the Day Report again.");
                return RedirectToAction(nameof(Index));
            }

            int raceIndex = state.Report.Races.FindIndex(candidate =>
                string.Equals(candidate.MarketId, marketId, StringComparison.OrdinalIgnoreCase));
            if (raceIndex < 0)
            {
                _status.Update($"Race {marketId} was not found in the saved Day Report.");
                return View("DayReport", state.Report);
            }

            var race = state.Report.Races[raceIndex];
            if (string.IsNullOrWhiteSpace(race.MarketUrl))
            {
                race.AiWarning = "Live odds could not be reparsed because this race has no captured Betfair market URL; regenerate the Day Report.";
                DayReportRecommendationService.Apply(state.Report, state.Filter, state.Snapshots);
                return View("DayReport", state.Report);
            }

            try
            {
                var (updated, bankroll) = await betfair.ReparseRaceLiveOddsAsync(
                    _repository,
                    trainer,
                    race.MarketId,
                    race.MarketUrl,
                    state.Snapshots);
                if (updated is not null)
                {
                    state.Report.Races[raceIndex] = updated;
                    if (bankroll > 0m)
                    {
                        state.Report.Bankroll = bankroll;
                        state.Filter.StartingBankroll = bankroll;
                    }

                    DayReportRecommendationService.Apply(state.Report, state.Filter, state.Snapshots);
                    _status.Update($"Reparsed live odds for {updated.RaceTitle ?? updated.MarketId} at {DateTime.Now:T}.");
                }
                else
                {
                    race.AiWarning = "Live odds could not be reparsed from Betfair; the previous snapshot has been kept.";
                    DayReportRecommendationService.Apply(state.Report, state.Filter, state.Snapshots);
                    _status.Update($"Could not reparse live odds for {race.RaceTitle ?? race.MarketId}.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reparse live odds for market {MarketId}.", marketId);
                race.AiWarning = $"Live odds reparse failed: {ex.Message}";
                DayReportRecommendationService.Apply(state.Report, state.Filter, state.Snapshots);
                _status.Update($"Could not reparse live odds for {race.RaceTitle ?? race.MarketId}: {ex.Message}");
            }

            return View("DayReport", state.Report);
        }

        public IActionResult Privacy()
        {
            return View();
        }
        [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
        public IActionResult Error()
        {
            return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
        }
    }
}