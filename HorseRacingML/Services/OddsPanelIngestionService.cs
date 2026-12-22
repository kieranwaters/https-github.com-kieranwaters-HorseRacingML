using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Data;
using HorseRacingML.Models;
using HorseRacingML.Scraping;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Captures the Sporting Life multi-bookmaker odds panel and Timeform
    /// star/1-2-3 ratings for UK/Irish racecards. Every captured version is
    /// stored with a content hash so repeated unchanged polls only advance
    /// LastObservedUtc while price changes preserve the move timeline.
    /// </summary>
    public sealed class OddsPanelIngestionService
    {
        private static readonly HashSet<string> UkIreCountries =
            new(StringComparer.OrdinalIgnoreCase) { "ENG", "IRE", "SCO", "WAL", "GB", "UK" };

        private readonly SportingLifeRacecardClient _client;
        private readonly MarketDataRepository _repository;
        private readonly BhaRacecardRepository _racecardRepository;
        private readonly object _logLock = new();

        public OddsPanelIngestionService(
            SportingLifeRacecardClient client,
            MarketDataRepository repository,
            BhaRacecardRepository racecardRepository)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _racecardRepository = racecardRepository ?? throw new ArgumentNullException(nameof(racecardRepository));
        }

        public async Task<OddsPanelCaptureSummary> CaptureUpcomingAsync(
            IReadOnlyCollection<int>? windowMinutes = null,
            int toleranceMinutes = 3,
            DateTime? nowUtcOverride = null,
            bool includeAllUpcoming = false,
            Action<string>? log = null,
            CancellationToken cancellationToken = default)
        {
            var summary = new OddsPanelCaptureSummary();
            void Log(string message)
            {
                if (log is null) return;
                lock (_logLock) log(message);
            }

            var races = await _client.GetRaceIndexAsync(cancellationToken).ConfigureAwait(false);
            DateTime nowUtc = nowUtcOverride ?? DateTime.UtcNow;
            DateTime ukNow = BhaRacecardParser.ToUkLocal(nowUtc);
            foreach (var race in races)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!UkIreCountries.Contains(race.CountryShortName ?? string.Empty))
                {
                    continue;
                }
                if (race.RaceDate.Date < ukNow.Date || race.RaceDate.Date > ukNow.Date.AddDays(1))
                {
                    continue;
                }

                DateTime? offLocal = race.RaceTime.HasValue ? race.RaceDate.Date + race.RaceTime.Value : null;
                DateTime? offUtc = offLocal.HasValue
                    ? TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(offLocal.Value, DateTimeKind.Unspecified), UkZone())
                    : null;
                if (offLocal.HasValue && offLocal.Value <= ukNow.AddMinutes(1))
                {
                    continue;
                }

                if (!includeAllUpcoming && windowMinutes is { Count: > 0 } && offUtc.HasValue)
                {
                    double minutesToOff = (offUtc.Value - nowUtc).TotalMinutes;
                    bool inWindow = windowMinutes.Any(window => Math.Abs(minutesToOff - window) <= toleranceMinutes);
                    if (!inWindow)
                    {
                        continue;
                    }

                    if (_repository.HasBookmakerOddsNear(
                        race.RaceDate,
                        race.CourseName,
                        race.RaceTime,
                        race.RaceName,
                        nowUtc,
                        Math.Max(1, toleranceMinutes)))
                    {
                        continue;
                    }
                }

                summary.RacesRead++;
                try
                {
                    var card = await _client.GetRacecardAsync(race, cancellationToken).ConfigureAwait(false);
                    if (card is null)
                    {
                        summary.Warnings++;
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(card.RaceStage) &&
                        card.RaceStage.Equals("WEIGHEDIN", StringComparison.OrdinalIgnoreCase))
                    {
                        // Post-race/weighed-in pages no longer carry a live
                        // odds panel; skip so they cannot overwrite pre-off
                        // snapshots with settled data.
                        continue;
                    }
                    CaptureCard(card, race, nowUtc, summary);
                    summary.RacesCaptured++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    summary.Warnings++;
                    Log($"[odds-panel] {race.RaceDate:yyyy-MM-dd} {race.CourseName} {race.RaceId}: {ex.Message}");
                }
            }

            Log(
                $"[odds-panel] captured {summary.RacesCaptured}/{summary.RacesRead} races: " +
                $"{summary.OddsRowsInserted} new odds rows ({summary.OddsRowsUnchanged} unchanged), " +
                $"{summary.RatingRowsInserted} new rating rows ({summary.RatingRowsUnchanged} unchanged), " +
                $"{summary.NonRunnerEventsTouched} non-runners, {summary.Warnings} warnings.");
            return summary;
        }

        private void CaptureCard(
            SportingLifeRacecard card,
            SportingLifeRaceInfo info,
            DateTime nowUtc,
            OddsPanelCaptureSummary summary)
        {
            int? raceId = _repository.TryResolveRaceId(
                card.RaceDate,
                card.CourseName,
                card.RaceTime,
                card.RaceName);
            int? upcomingRaceId = _repository.TryFindUpcomingRaceId(card.RaceDate, card.RaceName, card.CourseName);
            string? marketId = upcomingRaceId.HasValue
                ? _repository.TryFindUpcomingMarketId(upcomingRaceId.Value)
                : null;
            var oddsRows = new List<BookmakerOddsSnapshot>();
            var ratingRows = new List<RunnerRatingSnapshot>();
            var nonRunnerEvents = new List<NonRunnerEvent>();
            var raceStart = card.RaceDate.Date;

            foreach (var ride in card.Rides)
            {
                string normalized = RunnerMatcher.NormalizeHorseName(ride.HorseName);
                if (string.IsNullOrWhiteSpace(normalized))
                {
                    normalized = ride.HorseName.Trim().ToLowerInvariant();
                }

                bool isRunner = string.IsNullOrWhiteSpace(ride.RideStatus) ||
                                ride.RideStatus.Contains("RUNNER", StringComparison.OrdinalIgnoreCase);
                bool explicitlyNonRunner = !isRunner &&
                    (ride.RideStatus?.Contains("NON", StringComparison.OrdinalIgnoreCase) == true ||
                     ride.RideStatus?.Contains("WITHDRAW", StringComparison.OrdinalIgnoreCase) == true);

                if (explicitlyNonRunner)
                {
                    nonRunnerEvents.Add(new NonRunnerEvent
                    {
                        Source = "SportingLife",
                        RaceKey = $"{card.RaceDate:yyyy-MM-dd}:{card.CourseName}:{card.RaceTime}:{card.RaceName}",
                        RunnerKey = normalized,
                        FixtureYear = card.RaceDate.Year,
                        FixtureId = upcomingRaceId ?? 0,
                        FixtureDate = card.RaceDate,
                        CourseName = card.CourseName,
                        ScheduledOff = card.RaceTime,
                        RaceTitle = card.RaceName,
                        HorseName = ride.HorseName,
                        NormalizedHorseName = normalized,
                        ClothNumber = ClothByte(ride.ClothNumber),
                        Reason = ride.RideStatus,
                        FirstObservedUtc = nowUtc,
                        LastObservedUtc = nowUtc
                    });
                }

                if (!isRunner && explicitlyNonRunner)
                {
                    continue;
                }

                foreach (var odd in ride.BookmakerOdds)
                {
                    oddsRows.Add(new BookmakerOddsSnapshot
                    {
                        Source = "SportingLife",
                        RaceId = raceId,
                        UpcomingRaceId = upcomingRaceId,
                        MarketId = marketId,
                        FixtureDate = card.RaceDate,
                        CourseName = card.CourseName,
                        ScheduledOff = card.RaceTime,
                        RaceTitle = card.RaceName,
                        HorseName = ride.HorseName,
                        NormalizedHorseName = normalized,
                        ClothNumber = ClothByte(ride.ClothNumber),
                        Bookmaker = odd.BookmakerName,
                        DecimalOdds = odd.DecimalOdds,
                        FractionalOdds = odd.FractionalOdds,
                        BestOdds = odd.BestOdds,
                        MarketName = odd.MarketName,
                        CapturedUtc = nowUtc,
                        LastObservedUtc = nowUtc,
                        ContentHash = MarketDataRepository.ComputeHash(
                            "SportingLife",
                            card.RaceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            card.CourseName,
                            card.RaceTime,
                            card.RaceName,
                            normalized,
                            odd.BookmakerName,
                            odd.DecimalOdds,
                            odd.FractionalOdds)
                    });
                }

                if (ride.TimeformStars.HasValue ||
                    ride.TimeformRating123.HasValue ||
                    ride.OfficialRating.HasValue)
                {
                    ratingRows.Add(new RunnerRatingSnapshot
                    {
                        Source = "Timeform",
                        RaceId = raceId,
                        UpcomingRaceId = upcomingRaceId,
                        FixtureDate = card.RaceDate,
                        CourseName = card.CourseName,
                        ScheduledOff = card.RaceTime,
                        RaceTitle = card.RaceName,
                        HorseName = ride.HorseName,
                        NormalizedHorseName = normalized,
                        ClothNumber = ClothByte(ride.ClothNumber),
                        CapturedUtc = nowUtc,
                        LastObservedUtc = nowUtc,
                        TimeformStars = ClothByte(ride.TimeformStars),
                        TimeformRating123 = ClothByte(ride.TimeformRating123),
                        OfficialRating = ride.OfficialRating.HasValue && ride.OfficialRating.Value is >= short.MinValue and <= short.MaxValue
                            ? (short)ride.OfficialRating.Value
                            : null,
                        IsPreRace = true,
                        ContentHash = MarketDataRepository.ComputeHash(
                            "Timeform",
                            card.RaceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            card.CourseName,
                            card.RaceTime,
                            card.RaceName,
                            normalized,
                            ride.TimeformStars,
                            ride.TimeformRating123,
                            ride.OfficialRating)
                    });
                }
            }

            if (oddsRows.Count > 0)
            {
                var (inserted, touched) = _repository.UpsertBookmakerOdds(oddsRows);
                summary.OddsRowsInserted += inserted;
                summary.OddsRowsUnchanged += Math.Max(0, touched - inserted);
            }
            if (ratingRows.Count > 0)
            {
                var (inserted, touched) = _repository.UpsertRunnerRatings(ratingRows);
                summary.RatingRowsInserted += inserted;
                summary.RatingRowsUnchanged += Math.Max(0, touched - inserted);
            }
            if (nonRunnerEvents.Count > 0)
            {
                summary.NonRunnerEventsTouched += _racecardRepository.SaveNonRunnerEvents(nonRunnerEvents);
            }
        }

        private static byte? ClothByte(int? value)
            => value is >= 0 and <= byte.MaxValue ? (byte)value.Value : null;

        private static TimeZoneInfo UkZone()
        {
            foreach (string id in new[] { "GMT Standard Time", "Europe/London" })
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(id);
                }
                catch
                {
                    // try next id
                }
            }
            return TimeZoneInfo.Local;
        }
    }
}
