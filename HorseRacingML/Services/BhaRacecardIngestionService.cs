using System;
using System.Collections.Generic;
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
    /// Captures BHA racecard, official course-condition and non-runner
    /// snapshots for a date range. Every capture is timestamped in UTC and
    /// content-deduplicated by <see cref="BhaRacecardRepository"/>.
    /// Fixtures run concurrently up to <c>Bha:MaxConcurrency</c>; database
    /// writes are serialised so concurrent fixtures cannot deadlock reference
    /// inserts. Manual backfills can skip fixtures already marked complete.
    /// </summary>
    public sealed class BhaRacecardIngestionService
    {
        private readonly BhaRacecardClient _client;
        private readonly BhaRacecardRepository _repository;
        private readonly int _fixtureConcurrency;
        private readonly object _persistLock = new();
        private readonly object _logLock = new();

        public BhaRacecardIngestionService(
            BhaRacecardClient client,
            BhaRacecardRepository repository,
            IConfiguration? configuration = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _repository = repository ?? throw new ArgumentNullException(nameof(repository));
            _fixtureConcurrency = Math.Clamp(
                configuration?.GetValue<int?>("Bha:MaxConcurrency") ?? 4,
                1,
                8);
        }

        public async Task<BhaRacecardIngestionSummary> CaptureDateRangeAsync(
            DateTime fromDate,
            DateTime toDate,
            int? maxDays = null,
            bool skipStartedRaces = false,
            Action<string>? log = null,
            bool resumeCompleted = false,
            bool fixturesOnly = false,
            CancellationToken cancellationToken = default)
        {
            var summary = new BhaRacecardIngestionSummary();
            var summaryLock = new object();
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
                Log("[bha] end date is before start date.");
                return summary;
            }

            HashSet<string> completedFixtures = resumeCompleted
                ? _repository.GetCompletedFixtureKeys(start, end)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (completedFixtures.Count > 0)
            {
                Log($"[bha] resuming: {completedFixtures.Count} completed fixture(s) will be skipped.");
            }

            int processedDays = 0;
            for (DateTime date = start; date <= end; date = date.AddDays(1))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (maxDays.HasValue && processedDays >= maxDays.Value)
                {
                    break;
                }

                processedDays++;
                lock (summaryLock)
                {
                    summary.DatesProcessed++;
                }

                try
                {
                    var fixtures = await _client
                        .GetFixturesAsync(date, date, cancellationToken)
                        .ConfigureAwait(false);
                    if (fixtures.Count == 0)
                    {
                        Log($"[bha] {date:yyyy-MM-dd}: no fixtures returned.");
                        continue;
                    }

                    var fixturesToProcess = new List<BhaFixtureInfo>();
                    foreach (var fixture in fixtures)
                    {
                        string key = $"{fixture.FixtureYear}:{fixture.FixtureId}";
                        if (resumeCompleted && completedFixtures.Contains(key))
                        {
                            lock (summaryLock)
                            {
                                summary.FixturesSkipped++;
                            }
                            continue;
                        }

                        fixturesToProcess.Add(fixture);
                    }

                    if (fixturesToProcess.Count == 0)
                    {
                        Log($"[bha] {date:yyyy-MM-dd}: all {fixtures.Count} fixture(s) already complete.");
                        continue;
                    }

                    Log($"[bha] {date:yyyy-MM-dd}: {fixturesToProcess.Count} fixture(s) to capture " +
                        $"({fixtures.Count - fixturesToProcess.Count} skipped).");

                    await Parallel.ForEachAsync(
                        fixturesToProcess,
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = _fixtureConcurrency,
                            CancellationToken = cancellationToken
                        },
                        async (fixture, token) =>
                        {
                            token.ThrowIfCancellationRequested();
                            lock (summaryLock)
                            {
                                summary.FixturesProcessed++;
                            }

                            try
                            {
                                bool complete = await CaptureFixtureAsync(
                                    fixture,
                                    skipStartedRaces,
                                    resumeCompleted,
                                    fixturesOnly,
                                    summary,
                                    summaryLock,
                                    Log,
                                    token).ConfigureAwait(false);
                                if (complete && !skipStartedRaces)
                                {
                                    lock (_persistLock)
                                    {
                                        _repository.MarkFixtureComplete(
                                            fixture.FixtureYear,
                                            fixture.FixtureId,
                                            fixture.FixtureDate,
                                            0);
                                    }
                                }
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                lock (summaryLock)
                                {
                                    summary.Warnings++;
                                }
                                Log($"[bha] {date:yyyy-MM-dd} {fixture.CourseName}: {ex.Message}");
                            }
                        }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lock (summaryLock)
                    {
                        summary.Warnings++;
                    }
                    Log($"[bha] {date:yyyy-MM-dd}: {ex.Message}");
                }
            }

            Log(
                $"[bha] finished: {summary.FixturesProcessed} fixtures, " +
                $"{summary.FixturesSkipped} skipped, " +
                $"{summary.ConditionSnapshotsInserted} new condition versions, " +
                $"{summary.RacecardSnapshotsInserted} new racecard versions, " +
                $"{summary.RunnerSnapshotsInserted} runner rows, " +
                $"{summary.NonRunnerEventsTouched} non-runner events, " +
                $"{summary.Warnings} warnings.");
            return summary;
        }

        private async Task<bool> CaptureFixtureAsync(
            BhaFixtureInfo fixture,
            bool skipStartedRaces,
            bool resumeCompleted,
            bool fixturesOnly,
            BhaRacecardIngestionSummary summary,
            object summaryLock,
            Action<string> log,
            CancellationToken cancellationToken)
        {
            bool hadWarning = false;
            void Warn(string message)
            {
                hadWarning = true;
                lock (summaryLock)
                {
                    summary.Warnings++;
                }
                log(message);
            }

            BhaGoingInfo? going = null;
            try
            {
                going = await _client
                    .GetFixtureGoingAsync(fixture.FixtureYear, fixture.FixtureId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Warn($"[bha] {fixture.FixtureDate:yyyy-MM-dd} {fixture.CourseName} going: {ex.Message}");
            }

            var conditionSnapshot = BhaRacecardMapper.MapConditionSnapshot(
                fixture,
                going,
                DateTime.UtcNow);
            lock (_persistLock)
            {
                var conditionResult = _repository.SaveConditionSnapshot(conditionSnapshot);
                lock (summaryLock)
                {
                    if (conditionResult.Inserted)
                    {
                        summary.ConditionSnapshotsInserted++;
                    }
                    else
                    {
                        summary.ConditionSnapshotsUnchanged++;
                    }
                    summary.ConditionHistoryInserted += conditionResult.HistoryInserted;
                }
            }

            IReadOnlyList<BhaRaceInfo> races;
            try
            {
                races = await _client
                    .GetRacesAsync(fixture.FixtureYear, fixture.FixtureId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Warn($"[bha] {fixture.FixtureDate:yyyy-MM-dd} {fixture.CourseName} races: {ex.Message}");
                return false;
            }

            IReadOnlyList<BhaNonRunnerRaceInfo> nonRunnerGroups = Array.Empty<BhaNonRunnerRaceInfo>();
            try
            {
                nonRunnerGroups = await _client
                    .GetNonRunnersAsync(fixture.FixtureYear, fixture.FixtureId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Warn($"[bha] {fixture.FixtureDate:yyyy-MM-dd} {fixture.CourseName} non-runners: {ex.Message}");
            }

            DateTime ukNow = BhaRacecardParser.ToUkLocal(DateTime.UtcNow);
            int fixtureVersions = 0;
            int fixtureRunners = 0;
            foreach (var race in races)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (skipStartedRaces &&
                    race.RaceTime.HasValue &&
                    race.RaceDate.Date + race.RaceTime.Value <= ukNow)
                {
                    continue;
                }

                try
                {
                    IReadOnlyList<BhaEntryInfo> entries;
                    if (fixturesOnly)
                    {
                        entries = Array.Empty<BhaEntryInfo>();
                    }
                    else
                    {
                        entries = race.YearOfRace >= 2026
                            ? await _client.GetEntriesAsync(
                                race.YearOfRace,
                                race.RaceId,
                                race.DivisionSequence,
                                cancellationToken).ConfigureAwait(false)
                            : await _client.GetHistoricalResultsAsEntriesAsync(
                                race.YearOfRace,
                                race.RaceId,
                                race.DivisionSequence,
                                cancellationToken).ConfigureAwait(false);
                    }

                    if (!fixturesOnly && entries.Count == 0)
                    {
                        Warn($"[bha] {race.RaceDate:yyyy-MM-dd} {race.RaceName}: no declared entries.");
                        continue;
                    }

                    var snapshot = BhaRacecardMapper.MapRacecardSnapshot(
                        fixture,
                        race,
                        going,
                        entries,
                        nonRunnerGroups,
                        DateTime.UtcNow);
                    lock (_persistLock)
                    {
                        var result = _repository.SaveRacecardSnapshot(snapshot);
                        lock (summaryLock)
                        {
                            if (result.Inserted)
                            {
                                summary.RacecardSnapshotsInserted++;
                                summary.RunnerSnapshotsInserted += result.RunnersInserted;
                                fixtureVersions++;
                                fixtureRunners += result.RunnersInserted;
                            }
                            else
                            {
                                summary.RacecardSnapshotsUnchanged++;
                            }
                            summary.NonRunnerEventsTouched += result.NonRunnerEventsTouched;
                        }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Warn($"[bha] {fixture.FixtureDate:yyyy-MM-dd} {race.RaceTime} {race.RaceName}: {ex.Message}");
                }
            }

            // Non-runners are sometimes published against a race whose entries
            // failed or no longer exist. Preserve those declarations explicitly.
            foreach (var group in nonRunnerGroups)
            {
                if (string.IsNullOrWhiteSpace(group.RaceTitle) ||
                    BhaRacecardMapper.IsGroupMatched(group, races))
                {
                    continue;
                }

                try
                {
                    var orphanEvents = BhaRacecardMapper.MapOrphanNonRunnerEvents(
                        fixture,
                        group,
                        DateTime.UtcNow);
                    if (orphanEvents.Count > 0)
                    {
                        lock (_persistLock)
                        {
                            int touched = _repository.SaveNonRunnerEvents(orphanEvents);
                            lock (summaryLock)
                            {
                                summary.NonRunnerEventsTouched += touched;
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Warn($"[bha] {fixture.FixtureDate:yyyy-MM-dd} {fixture.CourseName} non-runner events: {ex.Message}");
                }
            }

            log($"[bha] {fixture.FixtureDate:yyyy-MM-dd} {fixture.CourseName}: " +
                $"{fixtureVersions} new race version(s), {fixtureRunners} runner row(s).");
            return !hadWarning && races.Count > 0;
        }
    }
}
