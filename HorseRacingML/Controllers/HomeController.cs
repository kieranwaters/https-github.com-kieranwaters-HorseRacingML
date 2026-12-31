using HorseRacingML.Configuration;
using HorseRacingML.Jobs;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Data;
using HorseRacingML.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using System.Diagnostics;
using System.Text.Json;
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
        public IActionResult DayReport(
            [FromForm] SimulatorFilterRequest? filter,
            bool filterSubmitted = false,
            DayReportMode mode = DayReportMode.AllRaces)
        {
            // The Selenium scan can take minutes, so it runs on the background
            // job worker and the browser polls the job status page.
            var payload = new Dictionary<string, string?>
            {
                ["mode"] = mode.ToString(),
                ["filterSubmitted"] = filterSubmitted.ToString(),
                ["filterJson"] = filter is null ? string.Empty : JsonSerializer.Serialize(filter)
            };

            if (!_jobQueue.TryEnqueue(BackgroundJobKind.DayReport, "Day Report", payload))
            {
                TempData["Message"] = "A Day Report is already being generated or queued.";
                return RedirectToAction(nameof(Index));
            }

            var job = _jobStore.List()
                .FirstOrDefault(candidate => candidate.Kind == BackgroundJobKind.DayReport);
            return View("DayReportPending", job?.Id.ToString("N") ?? string.Empty);
        }

        [HttpGet]
        public IActionResult DayReportResult(string reportKey)
        {
            var state = DayReportStateStore.Get(reportKey);
            if (state is null)
            {
                _status.Update("Day report session expired; generate the Day Report again.");
                return RedirectToAction(nameof(Index));
            }

            return View("DayReport", state.Report);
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

            lock (state.SyncRoot)
            {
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

            int raceIndex;
            string? raceMarketId;
            string? raceMarketUrl;
            string? raceTitle;
            lock (state.SyncRoot)
            {
                raceIndex = state.Report.Races.FindIndex(candidate =>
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

                raceMarketId = race.MarketId;
                raceMarketUrl = race.MarketUrl;
                raceTitle = race.RaceTitle ?? race.MarketId;
            }

            try
            {
                var (updated, bankroll) = await betfair.ReparseRaceLiveOddsAsync(
                    _repository,
                    trainer,
                    raceMarketId,
                    raceMarketUrl,
                    state.Snapshots,
                    HttpContext.RequestAborted);
                lock (state.SyncRoot)
                {
                    if (updated is not null)
                    {
                        if (raceIndex < state.Report.Races.Count)
                        {
                            state.Report.Races[raceIndex] = updated;
                        }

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
                        if (raceIndex < state.Report.Races.Count)
                        {
                            state.Report.Races[raceIndex].AiWarning =
                                "Live odds could not be reparsed from Betfair; the previous snapshot has been kept.";
                        }

                        DayReportRecommendationService.Apply(state.Report, state.Filter, state.Snapshots);
                        _status.Update($"Could not reparse live odds for {raceTitle}.");
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to reparse live odds for market {MarketId}.", marketId);
                lock (state.SyncRoot)
                {
                    if (raceIndex < state.Report.Races.Count)
                    {
                        state.Report.Races[raceIndex].AiWarning = $"Live odds reparse failed: {ex.Message}";
                    }

                    DayReportRecommendationService.Apply(state.Report, state.Filter, state.Snapshots);
                    _status.Update($"Could not reparse live odds for {raceTitle}: {ex.Message}");
                }
            }

            return View("DayReport", state.Report);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> PrepareBetfairBackBet(
            [FromServices] BetfairNavigationService betfair,
            string reportKey,
            string marketId,
            string? selectionId,
            string? horseName,
            SimulatorBetSide betSide = SimulatorBetSide.Back,
            bool allSelections = false)
        {
            var state = DayReportStateStore.Get(reportKey);
            if (state is null)
            {
                _status.Update("Day report session expired; generate the Day Report again.");
                return RedirectToAction(nameof(Index));
            }

            if (betSide != SimulatorBetSide.Back && betSide != SimulatorBetSide.Lay)
            {
                return DayReportWithMessage(
                    state,
                    "Choose either Back or Lay to prefill a Betfair bet.",
                    isError: true);
            }

            RaceDayReport? race;
            string? marketUrl;
            var items = new List<BetfairBetSlipItem>();
            string? errorMessage = null;
            lock (state.SyncRoot)
            {
                race = state.Report.Races.FirstOrDefault(candidate =>
                    string.Equals(candidate.MarketId, marketId, StringComparison.OrdinalIgnoreCase));
                if (race is null)
                {
                    return DayReportWithMessage(
                        state,
                        $"Race {marketId} was not found in the saved Day Report.",
                        isError: true);
                }

                marketUrl = race.MarketUrl;
                if (string.IsNullOrWhiteSpace(marketUrl))
                {
                    return DayReportWithMessage(
                        state,
                        "This race has no captured Betfair market URL; regenerate the Day Report first.",
                        isError: true);
                }

                if (allSelections)
                {
                    foreach (var raceRunner in race.Runners)
                    {
                        if (string.IsNullOrWhiteSpace(raceRunner.SelectionId) &&
                            string.IsNullOrWhiteSpace(raceRunner.HorseName))
                        {
                            continue;
                        }

                        var requiredOdds = BetfairBetSlipPlanner.CalculateRequiredOdds(
                            race,
                            raceRunner,
                            state.Filter,
                            betSide);
                        if (!requiredOdds.HasValue)
                        {
                            continue;
                        }

                        items.Add(new BetfairBetSlipItem
                        {
                            SelectionId = raceRunner.SelectionId,
                            HorseName = raceRunner.HorseName,
                            RequiredOdds = requiredOdds.Value
                        });
                    }

                    if (items.Count == 0)
                    {
                        errorMessage =
                            $"No {betSide} bets in {race.RaceTitle ?? race.MarketId} can satisfy the current filter thresholds.";
                    }
                }
                else
                {
                    var runner = FindRunnerForBetSlip(race, selectionId, horseName);
                    if (runner is null)
                    {
                        return DayReportWithMessage(
                            state,
                            $"The selected runner was not found in {race.RaceTitle ?? race.MarketId}.",
                            isError: true);
                    }

                    var requiredOdds = BetfairBetSlipPlanner.CalculateRequiredOdds(
                        race,
                        runner,
                        state.Filter,
                        betSide);
                    if (!requiredOdds.HasValue)
                    {
                        errorMessage =
                            $"No {betSide} odds can make {runner.HorseName ?? runner.SelectionId ?? "this runner"} pass the current filter. Check the filter's bet side, AI probability limits, Min/Max odds and Max edge.";
                    }
                    else
                    {
                        items.Add(new BetfairBetSlipItem
                        {
                            SelectionId = runner.SelectionId,
                            HorseName = runner.HorseName,
                            RequiredOdds = requiredOdds.Value
                        });
                    }
                }
            }

            if (errorMessage is not null)
            {
                return DayReportWithMessage(state, errorMessage, isError: true);
            }

            try
            {
                var result = await betfair.PrepareBetSlipAsync(
                    new BetfairBetSlipPreparation
                    {
                        MarketId = race.MarketId,
                        MarketUrl = marketUrl,
                        BetSide = betSide,
                        Items = items
                    },
                    HttpContext.RequestAborted);

                lock (state.SyncRoot)
                {
                    if (result.Bankroll.HasValue && result.Bankroll.Value > 0m)
                    {
                        state.Report.Bankroll = result.Bankroll.Value;
                        state.Filter.StartingBankroll = result.Bankroll.Value;
                        DayReportRecommendationService.Apply(state.Report, state.Filter, state.Snapshots);
                    }
                }

                _status.Update(result.Message);
                TempData["DayReportMessage"] = result.Message;
                TempData["DayReportMessageKind"] = result.Success ? "success" : "danger";
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to prepare a Betfair bet slip for market {MarketId}.", marketId);
                var message =
                    $"Could not prepare the Betfair {betSide} bet slip for {race.RaceTitle ?? marketId}: {ex.Message}";
                _status.Update(message);
                TempData["DayReportMessage"] = message;
                TempData["DayReportMessageKind"] = "danger";
            }

            return View("DayReport", state.Report);
        }

        private static RunnerDayReport? FindRunnerForBetSlip(
            RaceDayReport race,
            string? selectionId,
            string? horseName)
        {
            if (!string.IsNullOrWhiteSpace(selectionId))
            {
                var bySelectionId = race.Runners.FirstOrDefault(candidate =>
                    !string.IsNullOrWhiteSpace(candidate.SelectionId) &&
                    string.Equals(candidate.SelectionId.Trim(), selectionId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (bySelectionId is not null)
                {
                    return bySelectionId;
                }
            }

            if (!string.IsNullOrWhiteSpace(horseName))
            {
                var byHorseName = race.Runners.FirstOrDefault(candidate =>
                    !string.IsNullOrWhiteSpace(candidate.HorseName) &&
                    string.Equals(candidate.HorseName.Trim(), horseName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (byHorseName is not null)
                {
                    return byHorseName;
                }
            }

            return string.IsNullOrWhiteSpace(selectionId) && string.IsNullOrWhiteSpace(horseName)
                ? BetfairBetSlipPlanner.SelectDefaultBackRunner(race)
                : null;
        }

        private IActionResult DayReportWithMessage(DayReportState state, string message, bool isError)
        {
            if (isError)
            {
                _status.Update(message);
            }

            TempData["DayReportMessage"] = message;
            TempData["DayReportMessageKind"] = isError ? "danger" : "success";
            return View("DayReport", state.Report);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> OptimizeDayReportFilter(
            string reportKey,
            [FromServices] BettingSimulatorStore simulatorStore,
            bool? optimizerMultiFilterMode = null,
            int? optimizerFilterCount = null)
        {
            var state = DayReportStateStore.Get(reportKey);
            if (state is null)
            {
                _status.Update("Day report session expired; generate the Day Report again.");
                return RedirectToAction(nameof(Index));
            }

            // Always optimise over the most recently prepared simulator
            // snapshot. The Day Report's saved filter can outlive the snapshot
            // it was originally saved with, so preferring state.Filter's key
            // would silently keep optimising over an older (e.g. 6-month)
            // window after the user prepared a newer one.
            var snapshot = simulatorStore.Get();
            if (snapshot is null)
            {
                state.Report.Optimization = null;
                state.Report.OptimizationMessage =
                    "No Betting Simulator snapshot is available. Prepare or load a snapshot in the simulator first.";
                return View("DayReport", state.Report);
            }

            var baseFilter = state.Filter.Clone();
            baseFilter.PortfolioFilters = new List<SimulatorFilterRequest>();
            if (optimizerMultiFilterMode.HasValue)
            {
                baseFilter.OptimizerMultiFilterMode = optimizerMultiFilterMode.Value;
            }
            if (optimizerFilterCount.HasValue)
            {
                baseFilter.OptimizerFilterCount = Math.Clamp(optimizerFilterCount.Value, 2, 10);
            }
            baseFilter.StartingBankroll = state.Report.Bankroll > 0m
                ? state.Report.Bankroll
                : baseFilter.StartingBankroll;
            var optimization = await System.Threading.Tasks.Task.Run(() =>
            {
                if (baseFilter.BetSide != SimulatorBetSide.Both)
                {
                    return SimulatorFilterOptimizer.Optimize(snapshot, baseFilter);
                }

                var backFilter = baseFilter.Clone();
                backFilter.BetSide = SimulatorBetSide.Back;
                var layFilter = baseFilter.Clone();
                layFilter.BetSide = SimulatorBetSide.Lay;
                var backOptimization = SimulatorFilterOptimizer.Optimize(snapshot, backFilter);
                var layOptimization = SimulatorFilterOptimizer.Optimize(snapshot, layFilter);
                return CombineBothSideOptimizations(backOptimization, layOptimization);
            });
            state.Report.Optimization = optimization;
            state.Report.OptimizationMessage = optimization.Message;
            return View("DayReport", state.Report);
        }

        private static DayReportFilterOptimizationResult CombineBothSideOptimizations(
            DayReportFilterOptimizationResult back,
            DayReportFilterOptimizationResult lay)
        {
            var combinations = back.Combinations
                .Concat(lay.Combinations)
                .OrderByDescending(row => row.RobustScore)
                .ThenByDescending(row => row.ConfirmEndingBankroll)
                .ThenByDescending(row => row.EndingBankroll)
                .Take(12)
                .ToList();
            string? message = combinations.Count == 0
                ? (back.Message ?? lay.Message ??
                   "No filter combinations met the tune and confirm minimum bet/day/meeting requirements on either side.")
                : null;
            return new DayReportFilterOptimizationResult
            {
                SnapshotKey = back.SnapshotKey,
                ValidationStart = back.ValidationStart,
                ValidationEnd = back.ValidationEnd,
                TuneStart = back.TuneStart,
                TuneEnd = back.TuneEnd,
                ConfirmStart = back.ConfirmStart,
                ConfirmEnd = back.ConfirmEnd,
                ConfirmPercent = back.ConfirmPercent,
                EvaluatedCombinations = back.EvaluatedCombinations + lay.EvaluatedCombinations,
                UniqueBetSets = back.UniqueBetSets + lay.UniqueBetSets,
                ConfirmCandidatesEvaluated = back.ConfirmCandidatesEvaluated + lay.ConfirmCandidatesEvaluated,
                SearchSpaceCombinations = back.SearchSpaceCombinations + lay.SearchSpaceCombinations,
                ExhaustiveSearchCompleted = back.ExhaustiveSearchCompleted && lay.ExhaustiveSearchCompleted,
                MinimumBets = Math.Max(back.MinimumBets, lay.MinimumBets),
                MinimumConfirmBets = Math.Max(back.MinimumConfirmBets, lay.MinimumConfirmBets),
                MinimumBetDays = back.MinimumBetDays,
                MinimumConfirmDays = back.MinimumConfirmDays,
                MinimumCourses = back.MinimumCourses,
                MultiFilterMode = back.MultiFilterMode || lay.MultiFilterMode,
                RequestedFilterCount = back.RequestedFilterCount,
                ActualFilterCount = back.ActualFilterCount + lay.ActualFilterCount,
                SearchNote =
                    "Both sides searched: the core grid was evaluated separately for Back and Lay and the strongest " +
                    "candidates from each side are ranked together. " +
                    (string.IsNullOrWhiteSpace(back.SearchNote) ? string.Empty : back.SearchNote + " "),
                Message = message,
                Combinations = combinations
            };
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ApplyDayReportFilter(
            string reportKey,
            string filterJson,
            bool saveAsDefault = false)
        {
            var state = DayReportStateStore.Get(reportKey);
            if (state is null)
            {
                _status.Update("Day report session expired; generate the Day Report again.");
                return RedirectToAction(nameof(Index));
            }

            SimulatorFilterRequest? filter = null;
            try
            {
                filter = JsonSerializer.Deserialize<SimulatorFilterRequest>(filterJson);
            }
            catch (JsonException)
            {
                state.Report.OptimizationMessage = "The selected filter combination could not be read.";
                return View("DayReport", state.Report);
            }

            if (filter is null)
            {
                state.Report.OptimizationMessage = "The selected filter combination could not be read.";
                return View("DayReport", state.Report);
            }

            // Keep the live report bankroll when one was parsed from Betfair,
            // and keep the current report's snapshot association for future
            // optimizer runs.
            if (state.Report.Bankroll > 0m)
            {
                filter.StartingBankroll = state.Report.Bankroll;
            }

            if (string.IsNullOrWhiteSpace(filter.SnapshotKey))
            {
                filter.SnapshotKey = state.Filter.SnapshotKey;
            }

            lock (state.SyncRoot)
            {
                state.Filter = filter;
                DayReportRecommendationService.Apply(state.Report, filter, state.Snapshots);
            }

            int portfolioLegCount = filter.PortfolioFilters?
                .Count(leg => leg is not null) ?? 0;
            if (saveAsDefault)
            {
                var savedFilter = filter.Clone();
                savedFilter.SnapshotKey = null;
                DayReportFilterStore.Save(savedFilter);
                state.Report.OptimizationMessage = portfolioLegCount > 1
                    ? $"Applied the combined union of {portfolioLegCount} filters and saved it as the default Day Report filter."
                    : "Applied the selected filter and saved it as the default Day Report filter.";
            }
            else
            {
                state.Report.OptimizationMessage = portfolioLegCount > 1
                    ? $"Applied the combined union of {portfolioLegCount} filters to the current Day Report."
                    : "Applied the selected filter to the current Day Report.";
            }

            return View("DayReport", state.Report);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ApplyDayReportFilterUnion(
            string reportKey,
            List<string>? filterJson,
            bool saveAsDefault = false)
        {
            var state = DayReportStateStore.Get(reportKey);
            if (state is null)
            {
                _status.Update("Day report session expired; generate the Day Report again.");
                return RedirectToAction(nameof(Index));
            }

            var selectedFilters = new List<SimulatorFilterRequest>();
            foreach (var json in filterJson ?? new List<string>())
            {
                if (string.IsNullOrWhiteSpace(json))
                {
                    continue;
                }

                try
                {
                    var selected = JsonSerializer.Deserialize<SimulatorFilterRequest>(json);
                    if (selected is not null)
                    {
                        selectedFilters.Add(selected);
                    }
                }
                catch (JsonException)
                {
                    state.Report.OptimizationMessage =
                        "One of the selected filter combinations could not be read.";
                    return View("DayReport", state.Report);
                }
            }

            if (selectedFilters.Count == 0)
            {
                state.Report.OptimizationMessage =
                    "Select at least one filter combination to apply as a combined union.";
                return View("DayReport", state.Report);
            }

            var combined = DayReportRecommendationService.CreateCombinedPortfolio(
                state.Filter,
                selectedFilters,
                state.Report.Bankroll > 0m
                    ? state.Report.Bankroll
                    : state.Filter.StartingBankroll);
            if (string.IsNullOrWhiteSpace(combined.SnapshotKey))
            {
                combined.SnapshotKey = state.Filter.SnapshotKey;
            }

            lock (state.SyncRoot)
            {
                state.Filter = combined;
                DayReportRecommendationService.Apply(state.Report, combined, state.Snapshots);
            }

            int legCount = combined.PortfolioFilters.Count(leg => leg is not null);
            if (saveAsDefault)
            {
                var savedFilter = combined.Clone();
                savedFilter.SnapshotKey = null;
                DayReportFilterStore.Save(savedFilter);
                state.Report.OptimizationMessage =
                    $"Applied the combined union of {legCount} filters and saved it as the default Day Report filter.";
            }
            else
            {
                state.Report.OptimizationMessage =
                    $"Applied the combined union of {legCount} filters to the current Day Report.";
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