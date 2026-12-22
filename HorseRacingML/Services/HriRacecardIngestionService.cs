using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Data;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Captures official Irish racecards/going and IHRB ground reports into the
    /// same timestamped snapshot tables as the BHA feed. The Source column
    /// distinguishes HRI/IHRB rows from BHA rows, while the shared tables let
    /// the Racecard and condition features treat both jurisdictions uniformly.
    /// </summary>
    public sealed class HriRacecardIngestionService
    {
        private const int HriFixtureIdOffset = 1_000_000;
        private const int IhrbConditionFixtureIdOffset = 500_000_000;

        private readonly HriRacecardClient _client;
        private readonly BhaRacecardRepository _repository;
        private readonly object _persistLock = new();
        private readonly object _logLock = new();
        private static readonly Lazy<TimeZoneInfo> IrishTimeZone = new(FindIrishTimeZone);

        public HriRacecardIngestionService(
            HriRacecardClient client,
            BhaRacecardRepository repository,
            IConfiguration? configuration = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        public async Task<HriCaptureSummary> CaptureDateRangeAsync(
            DateTime fromDate,
            DateTime toDate,
            int? maxDays = null,
            bool skipStartedRaces = false,
            bool includeGroundReports = true,
            bool groundReportsOnly = false,
            Action<string>? log = null,
            CancellationToken cancellationToken = default)
        {
            var summary = new HriCaptureSummary();
            void Log(string message)
            {
                if (log is null)
                {
                    return;
                }
                lock (_logLock)
                {
                    log(message);
                }
            }

            DateTime start = fromDate.Date;
            DateTime end = toDate.Date;
            if (end < start)
            {
                Log("[hri] end date is before start date.");
                return summary;
            }

            if (!groundReportsOnly)
            {
                int processedDays = 0;
                for (DateTime date = start; date <= end; date = date.AddDays(1))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (maxDays.HasValue && processedDays >= maxDays.Value)
                    {
                        break;
                    }
                    processedDays++;
                    summary.DatesProcessed++;
                    try
                    {
                        var links = await _client.GetMeetingLinksAsync(date, cancellationToken).ConfigureAwait(false);
                        if (links.Count == 0)
                        {
                            Log($"[hri] {date:yyyy-MM-dd}: no Irish meetings returned.");
                            continue;
                        }

                        var meetings = links
                            .GroupBy(link => link.MeetingKey, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                        summary.MeetingsProcessed += meetings.Count;
                        foreach (var meeting in meetings)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            foreach (var link in meeting)
                            {
                                if (skipStartedRaces && IsStarted(date, link.RaceTimeText))
                                {
                                    continue;
                                }

                                try
                                {
                                    var details = await _client.GetRacecardAsync(link, cancellationToken).ConfigureAwait(false);
                                    summary.RacecardsRead++;
                                    if (details.Runners.Count == 0 && string.IsNullOrWhiteSpace(details.GoingText))
                                    {
                                        continue;
                                    }
                                    SaveDetails(details, date, summary, Log);
                                }
                                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                                {
                                    throw;
                                }
                                catch (Exception ex)
                                {
                                    summary.Warnings++;
                                    Log($"[hri] {date:yyyy-MM-dd} {link.CourseName} {link.RaceKey}: {ex.Message}");
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        summary.Warnings++;
                        Log($"[hri] {date:yyyy-MM-dd}: {ex.Message}");
                    }
                }
            }

            if (includeGroundReports)
            {
                try
                {
                    await CaptureGroundReportsAsync(summary, Log, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    summary.Warnings++;
                    Log($"[ihrb] ground reports failed: {ex.Message}");
                }
            }

            Log(
                $"[hri] finished: {summary.MeetingsProcessed} meetings, {summary.RacecardsRead} racecards read, " +
                $"{summary.RacecardSnapshotsInserted} new racecard versions, {summary.RunnerSnapshotsInserted} runners, " +
                $"{summary.NonRunnerEventsTouched} non-runner events, {summary.ConditionSnapshotsInserted} new condition versions, " +
                $"{summary.GroundUpdatesRead} ground updates read, {summary.Warnings} warnings.");
            return summary;
        }

        private void SaveDetails(
            HriRacecardDetails details,
            DateTime fallbackDate,
            HriCaptureSummary summary,
            Action<string> log)
        {
            DateTime fixtureDate = details.FixtureDate == DateTime.MinValue
                ? fallbackDate.Date
                : details.FixtureDate.Date;
            if (fixtureDate == DateTime.MinValue)
            {
                fixtureDate = DateTime.Today;
            }

            DateTime capturedUtc = DateTime.UtcNow;
            int fixtureId = ResolveHriFixtureId(details.MeetingKey, fixtureDate);
            int sourceRaceId = ResolvePositiveId(details.RaceKey, details.RaceTime);
            string raceName = details.RaceName ?? string.Empty;

            var snapshot = new RacecardSnapshot
            {
                FixtureYear = fixtureDate.Year,
                FixtureId = fixtureId,
                SourceRaceId = sourceRaceId,
                DivisionSequence = 0,
                CourseName = details.CourseName,
                FixtureDate = fixtureDate,
                RaceTime = details.RaceTime,
                RaceName = details.RaceName,
                RaceType = details.RaceType,
                Surface = details.Surface,
                RaceClass = details.RaceClass,
                AgeLimit = details.AgeLimit,
                DistanceYards = details.DistanceYards,
                DistanceText = details.DistanceText,
                GoingText = details.GoingText,
                PrizeAmount = details.PrizeAmount,
                PrizeCurrency = details.PrizeAmount.HasValue ? "EUR" : null,
                CapturedUtc = capturedUtc,
                LastObservedUtc = capturedUtc,
                Source = "HRI"
            };

            foreach (var entry in details.Runners)
            {
                string normalized = RunnerMatcher.NormalizeHorseName(entry.HorseName);
                if (string.IsNullOrWhiteSpace(normalized))
                {
                    normalized = entry.HorseName.Trim().ToLowerInvariant();
                }
                snapshot.Runners.Add(new RacecardRunnerSnapshot
                {
                    SourceAnimalId = entry.SourceHorseId,
                    SourceHorseName = entry.HorseName,
                    HorseName = entry.HorseName,
                    ClothNumber = entry.ClothNumber,
                    Draw = entry.Draw,
                    Age = entry.Age,
                    Sex = entry.Sex,
                    TrainerName = entry.TrainerName,
                    JockeyName = entry.JockeyName,
                    WeightLbs = entry.WeightLbs,
                    WeightText = entry.WeightText,
                    OfficialRating = entry.OfficialRating,
                    HeadgearCode = entry.HeadgearCode,
                    HeadgearDescription = entry.HeadgearDescription,
                    IsNonRunner = entry.IsNonRunner,
                    RunnerStatus = entry.IsNonRunner ? "NONRUNNER" : "RUNNER",
                    NonRunnerReason = entry.NonRunnerReason
                });

                if (entry.IsNonRunner)
                {
                    snapshot.NonRunnerEvents.Add(new NonRunnerEvent
                    {
                        Source = "HRI",
                        RaceKey = $"{fixtureDate.Year}:{fixtureId}:{sourceRaceId}",
                        RunnerKey = normalized,
                        FixtureYear = fixtureDate.Year,
                        FixtureId = fixtureId,
                        SourceRaceId = sourceRaceId,
                        DivisionSequence = 0,
                        FixtureDate = fixtureDate,
                        CourseName = details.CourseName,
                        ScheduledOff = details.RaceTime,
                        RaceTitle = details.RaceName,
                        SourceAnimalId = entry.SourceHorseId,
                        HorseName = entry.HorseName,
                        NormalizedHorseName = normalized,
                        ClothNumber = entry.ClothNumber,
                        Draw = entry.Draw,
                        Reason = entry.NonRunnerReason,
                        FirstObservedUtc = capturedUtc,
                        LastObservedUtc = capturedUtc
                    });
                }
            }

            snapshot.ContentHash = MarketDataRepository.ComputeHash(
                "HRI",
                fixtureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                details.CourseName,
                details.RaceTime,
                raceName,
                details.RaceType,
                details.Surface,
                details.DistanceText,
                details.PrizeAmount,
                details.GoingText,
                string.Join(";", snapshot.Runners.Select(r =>
                    $"{r.ClothNumber}|{r.SourceAnimalId}|{r.HorseName}|{r.Draw}|{r.Age}|{r.TrainerName}|{r.JockeyName}|" +
                    $"{r.WeightLbs}|{r.OfficialRating}|{r.HeadgearCode}|{r.IsNonRunner}|{r.NonRunnerReason}")));

            lock (_persistLock)
            {
                var result = _repository.SaveRacecardSnapshot(snapshot);
                if (result.Inserted)
                {
                    summary.RacecardSnapshotsInserted++;
                    summary.RunnerSnapshotsInserted += result.RunnersInserted;
                }
                else
                {
                    summary.RacecardSnapshotsUnchanged++;
                }
                summary.NonRunnerEventsTouched += result.NonRunnerEventsTouched;

                // Store the meeting's going note as an official condition
                // snapshot too; the going is repeated on every race page, so
                // the content-hash dedupe keeps one version per change.
                if (!string.IsNullOrWhiteSpace(details.GoingText))
                {
                    var condition = new CourseConditionSnapshot
                    {
                        FixtureYear = fixtureDate.Year,
                        FixtureId = fixtureId,
                        CourseName = details.CourseName,
                        FixtureDate = fixtureDate,
                        FixtureType = details.RaceType,
                        CapturedUtc = capturedUtc,
                        LastObservedUtc = capturedUtc,
                        OfficialGoing = Truncate(details.GoingText, 1024),
                        GroundText = Truncate(ExtractGroundText(details.GoingText!), 128),
                        OtherText = Truncate(details.GoingText, 2000),
                        SourceUpdatedAt = null,
                        Source = "HRI",
                        ContentHash = MarketDataRepository.ComputeHash(
                            "HRI-GOING",
                            fixtureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            details.CourseName,
                            details.GoingText)
                    };
                    var conditionResult = _repository.SaveConditionSnapshot(condition);
                    if (conditionResult.Inserted)
                    {
                        summary.ConditionSnapshotsInserted++;
                    }
                    else
                    {
                        summary.ConditionSnapshotsUnchanged++;
                    }
                }
            }
        }

        private async Task CaptureGroundReportsAsync(
            HriCaptureSummary summary,
            Action<string> log,
            CancellationToken cancellationToken)
        {
            string html = await _client.GetGroundReportsHtmlAsync(cancellationToken).ConfigureAwait(false);
            var updates = HriRacecardParser.ParseGroundReports(html, DateTime.Today);
            summary.GroundUpdatesRead += updates.Count;
            if (updates.Count == 0)
            {
                log("[ihrb] ground reports page returned no updates.");
                return;
            }

            DateTime capturedUtc = DateTime.UtcNow;
            lock (_persistLock)
            {
                foreach (var update in updates)
                {
                    DateTime anchorDate = update.SourceTimestamp?.Date
                                          ?? update.FixtureDate?.Date
                                          ?? DateTime.Today;
                    int fixtureId = IhrbConditionFixtureIdOffset + anchorDate.Year * 10000 + anchorDate.Month * 100 + anchorDate.Day;
                    var snapshot = new CourseConditionSnapshot
                    {
                        FixtureYear = anchorDate.Year,
                        FixtureId = fixtureId,
                        CourseName = update.CourseName,
                        FixtureDate = update.FixtureDate ?? anchorDate,
                        FixtureType = null,
                        CapturedUtc = capturedUtc,
                        LastObservedUtc = capturedUtc,
                        OfficialGoing = Truncate(update.GoingText ?? update.Text, 1024),
                        GroundText = Truncate(update.GoingText, 128),
                        Rails = Truncate(update.Rails, 2000),
                        Stalls = Truncate(update.Stalls, 1000),
                        WateringStatus = string.IsNullOrWhiteSpace(update.Watering) ? null : "Reported",
                        Watering = Truncate(update.Watering, 2000),
                        Weather = Truncate(update.Weather, 2000),
                        InspectionStatus = string.IsNullOrWhiteSpace(update.InspectionText) ? null : "Inspection",
                        InspectionText = Truncate(update.InspectionText, 1000),
                        OtherText = Truncate(update.Text, 2000),
                        Abandoned = update.Abandoned,
                        AbandonmentText = Truncate(update.AbandonmentText, 1000),
                        SourceUpdatedAt = update.SourceTimestamp,
                        Source = "IHRB",
                        ContentHash = MarketDataRepository.ComputeHash(
                            "IHRB",
                            update.CourseName,
                            update.FixtureDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            update.SourceTimestamp,
                            update.Text)
                    };

                    var result = _repository.SaveConditionSnapshot(snapshot);
                    if (result.Inserted)
                    {
                        summary.ConditionSnapshotsInserted++;
                    }
                    else
                    {
                        summary.ConditionSnapshotsUnchanged++;
                    }
                }
            }
        }

        private static int ResolveHriFixtureId(string meetingKey, DateTime fixtureDate)
        {
            string suffix = meetingKey;
            int dash = meetingKey.LastIndexOf('-');
            if (dash >= 0 && dash + 1 < meetingKey.Length)
            {
                suffix = meetingKey[(dash + 1)..];
            }
            if (int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric) && numeric > 0)
            {
                return HriFixtureIdOffset + Math.Min(numeric, 899_999);
            }
            int fallback = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(meetingKey)) % 800_000;
            return HriFixtureIdOffset + Math.Max(1, fallback);
        }

        private static int ResolvePositiveId(string? raceKey, TimeSpan? time)
        {
            if (!string.IsNullOrWhiteSpace(raceKey) &&
                int.TryParse(raceKey.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric) &&
                numeric > 0)
            {
                return numeric;
            }
            if (time.HasValue)
            {
                int value = time.Value.Hours * 100 + time.Value.Minutes;
                if (value > 0)
                {
                    return value;
                }
            }
            return 1;
        }

        private static bool IsStarted(DateTime date, string? timeText)
        {
            if (string.IsNullOrWhiteSpace(timeText) || !TimeSpan.TryParse(timeText.Trim(), out var time))
            {
                return false;
            }
            DateTime localOff = date.Date + time;
            DateTime utcNow = DateTime.UtcNow;
            DateTime nowLocal;
            try
            {
                nowLocal = TimeZoneInfo.ConvertTimeFromUtc(utcNow, IrishTimeZone.Value);
            }
            catch
            {
                nowLocal = DateTime.Now;
            }
            return localOff <= nowLocal;
        }

        private static TimeZoneInfo FindIrishTimeZone()
        {
            foreach (string id in new[] { "GMT Standard Time", "Europe/Dublin" })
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

        private static string? ExtractGroundText(string goingText)
        {
            string trimmed = goingText.Trim();
            int dot = trimmed.IndexOf('.');
            if (dot > 0)
            {
                trimmed = trimmed[..dot];
            }
            return trimmed.Trim();
        }

        private static string? Truncate(string? value, int maxLength)
            => string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value[..maxLength];
    }
}
