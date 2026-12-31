using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Models;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Exhaustive core-grid filter optimizer for a loaded Betting Simulator
    /// snapshot.
    ///
    /// The grid covers race type, going/surface, field-size bands, distance
    /// bands and edge/odds/spread thresholds. Execution and staking settings
    /// (price source, selection strategy and stake mode) stay at the applied
    /// filter values. Filters do not have to select a bet in every eligible
    /// race; only the minimum tune/confirm sample requirements are enforced.
    ///
    /// Candidates are searched on the tune window and the unique top strategies
    /// are then validated on the chronological confirm window. Ranking uses the
    /// confirm-window drawdown- and confidence-adjusted ending bankroll, and
    /// duplicate filter definitions that select the same wagers are collapsed.
    /// </summary>
    public static class SimulatorFilterOptimizer
    {
        private sealed class RunnerBand
        {
            public string Label { get; init; } = string.Empty;
            public int? Min { get; init; }
            public int? Max { get; init; }
        }

        private sealed class DistanceBand
        {
            public string Label { get; init; } = string.Empty;
            public int? Min { get; init; }
            public int? Max { get; init; }
        }

        private sealed class GoingSurfaceOption
        {
            public string? Going { get; init; }
            public string? Surface { get; init; }
        }

        private sealed class OddsBand
        {
            public decimal Min { get; init; } = 1.01m;
            public decimal? Max { get; init; }
        }

        private sealed class CategoryBucket
        {
            public SimulatorFilterRequest Filter { get; init; } = new();
            public List<PreparedRace> TuneRaces { get; init; } = new();
            public List<PreparedRace> ConfirmRaces { get; init; } = new();
            public BettingSimulationSnapshot ConfirmSnapshot { get; init; } = new();
        }

        private sealed class CandidateWork
        {
            public CategoryBucket Bucket { get; init; } = new();
            public SimulatorFilterRequest Filter { get; init; } = new();
            public DayReportOptimizedFilter Result { get; init; } = new();
            public string ExecutionKey { get; init; } = string.Empty;
            public string TuneSelectionSignature { get; init; } = string.Empty;
            public BettingSimulationResult? ConfirmResult { get; set; }
        }

        private readonly struct PreparedCandidate
        {
            public SimulatorRunnerRow Row { get; init; }
            public double Probability { get; init; }
            public double MarketProbability { get; init; }
            public double Differential { get; init; }
            public double Edge { get; init; }
            public decimal DecimalOdds { get; init; }
            public decimal EffectiveDecimalOdds { get; init; }
            public decimal KellyFraction { get; init; }
        }

        private sealed class PreparedRace
        {
            public SimulatorRace Race { get; init; } = new();
            public PreparedCandidate[] Candidates { get; init; } = Array.Empty<PreparedCandidate>();
            public double RawMin { get; init; }
            public double RawMax { get; init; }
            public int TuneIndex { get; set; } = -1;
            public int ConfirmIndex { get; set; } = -1;
        }

        private sealed class PortfolioLegThresholds
        {
            public double MinEdge;
            public double? MaxEdge;
            public decimal MinAiProbability;
            public decimal? MaxAiProbability;
            public decimal MinOdds;
            public decimal? MaxOdds;
            public double MinProbabilitySpread;
        }

        private sealed class PortfolioLegData
        {
            public CandidateWork Work { get; init; } = new();
            public ulong[] PassedBitset { get; init; } = Array.Empty<ulong>();
            public List<(int RaceIndex, ulong CandidateMask)> RaceMasks { get; init; } = new();
        }

        private sealed class PortfolioEvalScratch
        {
            public int[] Generations { get; }
            public ulong[] Masks { get; }
            public ulong[] PassedWords { get; }
            public int EvaluationId { get; set; }

            public PortfolioEvalScratch(int raceCount, int wordCount)
            {
                Generations = new int[raceCount];
                Masks = new ulong[raceCount];
                PassedWords = new ulong[wordCount];
            }
        }

        private sealed class MultiFilterContext
        {
            public BettingSimulationSnapshot Snapshot { get; init; } = new();
            public SimulatorFilterRequest Baseline { get; init; } = new();
            public List<PreparedRace> PreparedRaces { get; init; } = new();
            public PreparedSettings Settings { get; init; } = new();
            public ConcurrentDictionary<string, CandidateWork> TuneByKey { get; init; } = new();
            public DateTime ValidationStart { get; init; }
            public DateTime ValidationEnd { get; init; }
            public DateTime TuneStart { get; init; }
            public DateTime TuneEnd { get; init; }
            public DateTime ConfirmStart { get; init; }
            public DateTime ConfirmEnd { get; init; }
            public decimal ConfirmPercent { get; init; }
            public int MinimumBets { get; init; }
            public int MinimumConfirmBets { get; init; }
            public int MinimumBetDays { get; init; }
            public int MinimumConfirmDays { get; init; }
            public int MinimumCourses { get; init; }
            public decimal StartingBankroll { get; init; }
            public int EvaluatedCombinations { get; init; }
            public int UniqueBetSets { get; init; }
            public int SearchSpaceCombinations { get; init; }
            public int MaxCombinations { get; init; }
        }

        private sealed class PreparedSettings
        {
            public decimal StartingBankroll;
            public SimulatorStakeMode StakeMode;
            public decimal FlatStake;
            public decimal BankrollPercent;
            public decimal MaxStakePercentFraction;
            public decimal MaxDailyStakePercentFraction;
            public decimal MaxDailyLossPercentFraction;
            public decimal? MaxStakeAmount;
            public decimal MinStake;
            public int BetsPerRace;
            public decimal Commission;
            public decimal Slippage;
            public decimal MaxKelly;
            public decimal KellyMultiplier;
            public SimulatorPriceSource PriceSource;
            public SimulatorBetSide BetSide;
            public SimulatorSelectionStrategy SelectionStrategy;
            public double? MaxEdgeFraction;
            public decimal MinAiProbabilityFraction;
            public decimal? MaxAiProbabilityFraction;
        }

        private struct PreparedOutcome
        {
            public decimal EndingBankroll;
            public decimal TotalStaked;
            public decimal MaxDrawdown;
            public decimal MaxDrawdownPercent;
            public int BetCount;
            public int WinCount;
            public int RacesPassedRaceFilter;
            public int DistinctBetDays;
            public int DistinctCourses;
            public string SelectionSignature;
        }

        public static DayReportFilterOptimizationResult Optimize(
            BettingSimulationSnapshot snapshot,
            SimulatorFilterRequest? baseFilter = null,
            int maxCombinations = 12)
        {
            if (snapshot is null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            var sourceFilter = baseFilter ?? DayReportRecommendationService.CreateRequestedFilter();
            decimal confirmPercent = Math.Clamp(
                sourceFilter.ConfirmPercent <= 0m ? 30m : sourceFilter.ConfirmPercent,
                10m,
                50m);
            var baseline = Normalize(sourceFilter.Clone(), snapshot);
            baseline.ConfirmPercent = confirmPercent;

            var (windowStart, windowEnd) = ResolveDateRange(snapshot, baseline);
            if (!windowStart.HasValue || !windowEnd.HasValue ||
                (windowEnd.Value.Date - windowStart.Value.Date).Days < 2)
            {
                return new DayReportFilterOptimizationResult
                {
                    SnapshotKey = snapshot.Summary.Key,
                    ValidationStart = windowStart ?? snapshot.Summary.ValidationStart,
                    ValidationEnd = windowEnd ?? snapshot.Summary.ValidationEnd,
                    ConfirmPercent = confirmPercent,
                    Message = "The snapshot window is too short for a tune/confirm filter optimization."
                };
            }

            int totalDays = (windowEnd.Value.Date - windowStart.Value.Date).Days;
            int tuneDays = Math.Clamp(
                (int)Math.Floor(totalDays * (double)(1m - confirmPercent / 100m)),
                1,
                totalDays - 1);
            var splitDate = windowStart.Value.Date.AddDays(tuneDays);
            var tuneStart = windowStart.Value.Date;
            var tuneEnd = splitDate;
            var confirmStart = splitDate.AddDays(1);
            var confirmEnd = windowEnd.Value.Date;

            var allRaces = GetSnapshotRaces(snapshot);
            int raceCount = allRaces.Count;
            // Require a meaningful tune sample (up to 50 bets, or roughly 5%
            // of a small snapshot) and a smaller out-of-sample confirm sample.
            // Tiny test snapshots still need at least one bet/day/meeting.
            int minimumBets = Math.Clamp((raceCount + 19) / 20, 1, 50);
            if (baseline.OptimizerMinimumBets is > 0)
            {
                minimumBets = baseline.OptimizerMinimumBets.Value;
            }

            int minimumConfirmBets = Math.Max(1, minimumBets / 3);
            if (baseline.OptimizerMinimumConfirmBets is > 0)
            {
                minimumConfirmBets = baseline.OptimizerMinimumConfirmBets.Value;
            }
            int minimumBetDays = minimumBets >= 30
                ? 5
                : Math.Min(3, Math.Max(1, minimumBets));
            int minimumConfirmDays = minimumBets >= 30
                ? 3
                : minimumBets >= 10
                    ? 2
                    : 1;
            int minimumCourses = minimumBets >= 30 ? 2 : 1;
            decimal startingBankroll = baseline.StartingBankroll > 0m
                ? baseline.StartingBankroll
                : DayReportRecommendationService.DefaultStartingBankroll;
            int betsPerRace = Math.Clamp(baseline.BetsPerRace, 1, 10);

            // Keep fixed categorical settings from the applied filter (age,
            // class, courses) and reset the dimensions varied by the grid.
            var fixedRaceFilter = baseline.Clone();
            fixedRaceFilter.RaceType = "Any";
            fixedRaceFilter.Surface = "Any";
            fixedRaceFilter.Going = "Any";
            fixedRaceFilter.MinRunners = null;
            fixedRaceFilter.MaxRunners = null;
            fixedRaceFilter.MinDistanceYards = null;
            fixedRaceFilter.MaxDistanceYards = null;
            fixedRaceFilter.FromDate = null;
            fixedRaceFilter.ToDate = null;
            fixedRaceFilter.ConfirmPercent = 0m;
            fixedRaceFilter.BootstrapSamples = 0;
            fixedRaceFilter.Page = 1;

            var eligibleRaces = allRaces
                .Where(race => BettingSimulationEngine.PassesRaceFilter(
                    race,
                    race.Runners.Count,
                    fixedRaceFilter))
                .ToList();
            var preparedSettings = BuildPreparedSettings(baseline, startingBankroll);
            var preparedRaces = eligibleRaces
                .Where(race => race.Runners.Count > 0)
                .Select(race => PrepareRace(race, preparedSettings))
                .ToList();

            if (preparedRaces.Count == 0)
            {
                return new DayReportFilterOptimizationResult
                {
                    SnapshotKey = snapshot.Summary.Key,
                    ValidationStart = windowStart.Value,
                    ValidationEnd = windowEnd.Value,
                    TuneStart = tuneStart,
                    TuneEnd = tuneEnd,
                    ConfirmStart = confirmStart,
                    ConfirmEnd = confirmEnd,
                    ConfirmPercent = confirmPercent,
                    MinimumBets = minimumBets,
                    MinimumConfirmBets = minimumConfirmBets,
                    MinimumBetDays = minimumBetDays,
                    MinimumConfirmDays = minimumConfirmDays,
                    MinimumCourses = minimumCourses,
                    Message = "No races passed the fixed race filters in the applied filter."
                };
            }

            var raceTypeOptions = new List<string?> { null };
            raceTypeOptions.AddRange(preparedRaces
                .Select(item => item.Race.RaceType?.Trim())
                .Where(value => !IsAny(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)!);

            var goingSurfaceOptions = BuildGoingSurfaceOptions(
                preparedRaces.Select(item => item.Race).ToList());
            var runnerBands = new List<RunnerBand>
            {
                new() { Label = "any runners" },
                new() { Label = "max 8 runners", Max = 8 },
                new() { Label = "4-8 runners", Min = 4, Max = 8 },
                new() { Label = "6-8 runners", Min = 6, Max = 8 },
                new() { Label = "8+ runners", Min = 8 }
            };
            var distanceBands = new List<DistanceBand>
            {
                new() { Label = "any distance" },
                new() { Label = "up to 1700y", Max = 1700 },
                new() { Label = "1600y+", Min = 1600 }
            };
            var edgeOptions = new[] { 0m, 5m, 10m, 15m, 20m };
            var oddsBands = new List<OddsBand>
            {
                new() { Min = 1.01m, Max = null },
                new() { Min = 1.01m, Max = 5m },
                new() { Min = 1.01m, Max = 15m },
                new() { Min = 1.5m, Max = 15m },
                new() { Min = 2.5m, Max = 15m }
            };
            var spreadOptions = new[] { 0m, 0.01m, 0.02m, 0.05m };
            int numericCombinationCount = edgeOptions.Length * oddsBands.Count * spreadOptions.Length;

            // Build categorical buckets using matching option indices so every
            // member race is assigned to each applicable Any/specific bucket.
            var raceTypeIndex = raceTypeOptions
                .Select((value, index) => (Key: value ?? "__any__", Index: index))
                .GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.First().Index,
                    StringComparer.OrdinalIgnoreCase);
            var goingSurfaceIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < goingSurfaceOptions.Count; i++)
            {
                var option = goingSurfaceOptions[i];
                string key = $"{option.Going ?? "__any__"}|{option.Surface ?? "__any__"}";
                if (!goingSurfaceIndex.ContainsKey(key))
                {
                    goingSurfaceIndex[key] = i;
                }
            }

            var bucketRaces = new Dictionary<(int RaceType, int GoingSurface, int Runners, int Distance), List<PreparedRace>>();
            foreach (var prepared in preparedRaces)
            {
                var race = prepared.Race;
                var typeMatches = new List<int> { 0 };
                string? raceType = race.RaceType?.Trim();
                if (!IsAny(raceType) && raceTypeIndex.TryGetValue(raceType!, out var typeIndex) && typeIndex > 0)
                {
                    typeMatches.Add(typeIndex);
                }

                var goingMatches = new List<int> { 0 };
                string? surface = race.Surface?.Trim();
                if (!IsAny(surface) &&
                    goingSurfaceIndex.TryGetValue($"__any__|{surface}", out var surfaceIndex))
                {
                    goingMatches.Add(surfaceIndex);
                }

                string? going = race.Going?.Trim();
                if (!IsAny(going))
                {
                    string inferredSurface = InferSurface(going!);
                    if (goingSurfaceIndex.TryGetValue($"{going}|{inferredSurface}", out var goingIndex))
                    {
                        goingMatches.Add(goingIndex);
                    }
                }

                int runnerCount = race.RunnerCount > 0 ? race.RunnerCount : race.Runners.Count;
                var runnerMatches = new List<int>();
                for (int i = 0; i < runnerBands.Count; i++)
                {
                    var band = runnerBands[i];
                    if ((!band.Min.HasValue || runnerCount >= band.Min.Value) &&
                        (!band.Max.HasValue || runnerCount <= band.Max.Value))
                    {
                        runnerMatches.Add(i);
                    }
                }

                var distanceMatches = new List<int>();
                for (int i = 0; i < distanceBands.Count; i++)
                {
                    var band = distanceBands[i];
                    if (!band.Min.HasValue && !band.Max.HasValue)
                    {
                        distanceMatches.Add(i);
                    }
                    else if (race.DistanceYards.HasValue &&
                             (!band.Min.HasValue || race.DistanceYards.Value >= band.Min.Value) &&
                             (!band.Max.HasValue || race.DistanceYards.Value <= band.Max.Value))
                    {
                        distanceMatches.Add(i);
                    }
                }

                foreach (int rt in typeMatches)
                {
                    foreach (int gs in goingMatches)
                    {
                        foreach (int rb in runnerMatches)
                        {
                            foreach (int db in distanceMatches)
                            {
                                var key = (rt, gs, rb, db);
                                if (!bucketRaces.TryGetValue(key, out var list))
                                {
                                    list = new List<PreparedRace>();
                                    bucketRaces[key] = list;
                                }

                                list.Add(prepared);
                            }
                        }
                    }
                }
            }

            var buckets = new List<CategoryBucket>();
            foreach (var ((rt, gs, rb, db), races) in bucketRaces)
            {
                var categoryFilter = baseline.Clone();
                var typeOption = raceTypeOptions[rt];
                var goingOption = goingSurfaceOptions[gs];
                var runnerBand = runnerBands[rb];
                var distanceBand = distanceBands[db];
                categoryFilter.RaceType = typeOption ?? "Any";
                categoryFilter.Going = goingOption.Going ?? "Any";
                categoryFilter.Surface = goingOption.Surface ?? "Any";
                categoryFilter.MinRunners = runnerBand.Min;
                categoryFilter.MaxRunners = runnerBand.Max;
                categoryFilter.MinDistanceYards = distanceBand.Min.HasValue
                    ? (short?)distanceBand.Min.Value
                    : null;
                categoryFilter.MaxDistanceYards = distanceBand.Max.HasValue
                    ? (short?)distanceBand.Max.Value
                    : null;
                categoryFilter.FromDate = null;
                categoryFilter.ToDate = null;
                categoryFilter.ConfirmPercent = 0m;
                categoryFilter.BootstrapSamples = 0;
                categoryFilter.Page = 1;

                // Verify with the engine's own race-filter semantics before
                // preparing fast tune/confirm race slices.
                var matchingRaces = races
                    .Where(item => BettingSimulationEngine.PassesRaceFilter(
                        item.Race,
                        item.Race.Runners.Count,
                        categoryFilter))
                    .ToList();
                var tuneRaces = matchingRaces
                    .Where(item => item.Race.RaceDate.HasValue &&
                                   item.Race.RaceDate.Value.Date >= tuneStart &&
                                   item.Race.RaceDate.Value.Date <= tuneEnd)
                    .OrderBy(item => item.Race.RaceDate)
                    .ThenBy(item => item.Race.RaceId)
                    .ToList();
                if (tuneRaces.Count * betsPerRace < minimumBets)
                {
                    continue;
                }

                var confirmPrepared = matchingRaces
                    .Where(item => item.Race.RaceDate.HasValue &&
                                   item.Race.RaceDate.Value.Date >= confirmStart &&
                                   item.Race.RaceDate.Value.Date <= confirmEnd)
                    .OrderBy(item => item.Race.RaceDate)
                    .ThenBy(item => item.Race.RaceId)
                    .ToList();
                var confirmRaces = confirmPrepared.Select(item => item.Race).ToList();

                buckets.Add(new CategoryBucket
                {
                    Filter = categoryFilter,
                    TuneRaces = tuneRaces,
                    ConfirmRaces = confirmPrepared,
                    ConfirmSnapshot = CreateSubSnapshot(snapshot, confirmRaces)
                });
            }

            int searchSpaceCombinations = buckets.Count * numericCombinationCount;
            int evaluated = 0;
            var uniqueSignatures = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            var tuneByKey = new ConcurrentDictionary<string, CandidateWork>(StringComparer.Ordinal);

            // Process heavier buckets first so the parallel workers finish
            // together rather than leaving one large bucket at the end.
            var parallelBuckets = buckets
                .OrderByDescending(bucket => bucket.TuneRaces.Count)
                .ToList();
            Parallel.ForEach(
                parallelBuckets,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, 8)) },
                bucket =>
                {
                    foreach (decimal edge in edgeOptions)
                    {
                        foreach (var odds in oddsBands)
                        {
                            foreach (decimal spread in spreadOptions)
                            {
                                var filter = bucket.Filter.Clone();
                                filter.MinEdgePercent = edge;
                                filter.MinOdds = odds.Min;
                                filter.MaxOdds = odds.Max;
                                filter.MinProbabilitySpread = spread;
                                filter.ConfirmPercent = 0m;
                                filter.BootstrapSamples = 0;
                                filter.Page = 1;

                                var tune = EvaluatePrepared(
                                    bucket.TuneRaces,
                                    preparedSettings,
                                    filter);
                                Interlocked.Increment(ref evaluated);
                                if (tune.BetCount < minimumBets ||
                                    tune.DistinctBetDays < minimumBetDays ||
                                    tune.DistinctCourses < minimumCourses)
                                {
                                    continue;
                                }

                                uniqueSignatures.TryAdd(tune.SelectionSignature, 0);
                                string executionKey = BuildExecutionKey(filter);
                                string tuneKey = tune.SelectionSignature + "|" + executionKey;
                                var work = new CandidateWork
                                {
                                    Bucket = bucket,
                                    Filter = filter,
                                    ExecutionKey = executionKey,
                                    TuneSelectionSignature = tune.SelectionSignature,
                                    Result = BuildTuneResult(filter, tune, startingBankroll)
                                };
                                tuneByKey.AddOrUpdate(
                                    tuneKey,
                                    work,
                                    (_, existing) => CompareTune(work.Result, existing.Result) < 0
                                        ? work
                                        : existing);
                            }
                        }
                    }
                });

            if (baseline.OptimizerMultiFilterMode)
            {
                return OptimizeMultiFilter(new MultiFilterContext
                {
                    Snapshot = snapshot,
                    Baseline = baseline,
                    PreparedRaces = preparedRaces,
                    Settings = preparedSettings,
                    TuneByKey = tuneByKey,
                    ValidationStart = windowStart.Value,
                    ValidationEnd = windowEnd.Value,
                    TuneStart = tuneStart,
                    TuneEnd = tuneEnd,
                    ConfirmStart = confirmStart,
                    ConfirmEnd = confirmEnd,
                    ConfirmPercent = confirmPercent,
                    MinimumBets = minimumBets,
                    MinimumConfirmBets = minimumConfirmBets,
                    MinimumBetDays = minimumBetDays,
                    MinimumConfirmDays = minimumConfirmDays,
                    MinimumCourses = minimumCourses,
                    StartingBankroll = startingBankroll,
                    EvaluatedCombinations = evaluated,
                    UniqueBetSets = uniqueSignatures.Count,
                    SearchSpaceCombinations = searchSpaceCombinations,
                    MaxCombinations = maxCombinations
                });
            }

            int shortlistSize = Math.Max(maxCombinations * 10, 120);
            var shortlist = tuneByKey.Values
                .OrderBy(work => work.Result, Comparer<DayReportOptimizedFilter>.Create(CompareTune))
                .Take(shortlistSize)
                .ToList();

            int confirmEvaluated = 0;
            var confirmByKey = new ConcurrentDictionary<string, CandidateWork>(StringComparer.Ordinal);
            Parallel.ForEach(
                shortlist,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, 8)) },
                work =>
                {
                    if (work.Bucket.ConfirmSnapshot.Races.Count == 0)
                    {
                        return;
                    }

                    var confirmFilter = work.Filter.Clone();
                    confirmFilter.ConfirmPercent = 0m;
                    confirmFilter.BootstrapSamples = 0;
                    confirmFilter.Page = 1;
                    var confirm = BettingSimulationEngine.Simulate(
                        work.Bucket.ConfirmSnapshot,
                        confirmFilter,
                        collectDetails: false);
                    Interlocked.Increment(ref confirmEvaluated);
                    if (confirm.BetCount < minimumConfirmBets ||
                        confirm.DistinctBetDays < minimumConfirmDays ||
                        confirm.DistinctCourses < minimumCourses)
                    {
                        return;
                    }

                    work.ConfirmResult = confirm;
                    ApplyConfirmResult(work, confirm, minimumBets, minimumConfirmBets, minimumConfirmDays, minimumCourses);
                    // Collapse filters that select the same wagers on the
                    // out-of-sample confirm window. Keeping only the best of
                    // an identical confirm bet set stops the top table being
                    // filled by equivalent filters with the same bankroll.
                    string confirmKey = $"{confirm.SelectionSignature}|{work.ExecutionKey}";
                    confirmByKey.AddOrUpdate(
                        confirmKey,
                        work,
                        (_, existing) => CompareFinal(work.Result, existing.Result) < 0
                            ? work
                            : existing);
                });

            var finalCandidates = confirmByKey.Values.ToList();
            if (finalCandidates.Count > 0)
            {
                // Bootstrap the strongest unique strategies to add a
                // confidence-adjusted score and surface small-sample warnings.
                int bootstrapCount = Math.Min(finalCandidates.Count, Math.Max(maxCombinations * 8, 96));
                var bootstrapPool = finalCandidates
                    .OrderBy(work => work.Result, Comparer<DayReportOptimizedFilter>.Create(CompareFinal))
                    .Take(bootstrapCount)
                    .ToList();
                int bootstrapSamples = Math.Clamp(
                    baseline.BootstrapSamples > 0 ? baseline.BootstrapSamples : 300,
                    100,
                    500);
                Parallel.ForEach(
                    bootstrapPool,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, 8)) },
                    work =>
                    {
                        if (work.Bucket.ConfirmSnapshot.Races.Count == 0)
                        {
                            return;
                        }

                        var detailedFilter = work.Filter.Clone();
                        detailedFilter.ConfirmPercent = 0m;
                        detailedFilter.BootstrapSamples = bootstrapSamples;
                        detailedFilter.Page = 1;
                        var detailed = BettingSimulationEngine.Simulate(
                            work.Bucket.ConfirmSnapshot,
                            detailedFilter,
                            collectDetails: true);
                        if (detailed.BetCount > 0)
                        {
                            work.Result.ConfirmProfitConfidenceLow = detailed.ProfitConfidenceLow;
                            work.Result.ConfirmRoiConfidenceLow = detailed.RoiConfidenceLow;
                            work.Result.RobustScore =
                                work.Result.ConfirmEndingBankroll -
                                0.25m * work.Result.ConfirmMaxDrawdown +
                                Math.Min(0m, detailed.ProfitConfidenceLow);
                            AppendRobustnessWarning(
                                work.Result,
                                minimumBets,
                                minimumConfirmBets,
                                minimumConfirmDays,
                                minimumCourses);
                        }
                    });
                finalCandidates = bootstrapPool;
            }

            var combinations = finalCandidates
                .OrderBy(work => work.Result, Comparer<DayReportOptimizedFilter>.Create(CompareFinal))
                .Take(Math.Max(1, maxCombinations))
                .Select(work => work.Result)
                .ToList();

            return new DayReportFilterOptimizationResult
            {
                SnapshotKey = snapshot.Summary.Key,
                ValidationStart = windowStart.Value,
                ValidationEnd = windowEnd.Value,
                TuneStart = tuneStart,
                TuneEnd = tuneEnd,
                ConfirmStart = confirmStart,
                ConfirmEnd = confirmEnd,
                ConfirmPercent = confirmPercent,
                EvaluatedCombinations = evaluated,
                UniqueBetSets = uniqueSignatures.Count,
                ConfirmCandidatesEvaluated = confirmEvaluated,
                SearchSpaceCombinations = searchSpaceCombinations,
                ExhaustiveSearchCompleted = evaluated == searchSpaceCombinations,
                MinimumBets = minimumBets,
                MinimumConfirmBets = minimumConfirmBets,
                MinimumBetDays = minimumBetDays,
                MinimumConfirmDays = minimumConfirmDays,
                MinimumCourses = minimumCourses,
                SearchNote =
                    "Exhaustive core grid over race type, going/surface, field-size, distance, edge, odds and probability-spread filters; " +
                    "price source, selection strategy, staking and any applied age/class/course/AI/max-edge constraints stay fixed. " +
                    "Filters do not need to select a bet in every eligible race.",
                Message = combinations.Count == 0
                    ? "No filter combinations met the tune and confirm minimum bet/day/meeting requirements on this snapshot."
                    : null,
                Combinations = combinations
            };
        }

        private static DayReportOptimizedFilter BuildTuneResult(
            SimulatorFilterRequest filter,
            PreparedOutcome tune,
            decimal startingBankroll)
        {
            decimal profit = tune.EndingBankroll - startingBankroll;
            decimal roi = tune.TotalStaked <= 0m ? 0m : profit / tune.TotalStaked;
            double strikeRate = tune.BetCount <= 0
                ? 0d
                : (double)tune.WinCount / tune.BetCount;
            decimal robust = tune.EndingBankroll - 0.25m * tune.MaxDrawdown;
            return new DayReportOptimizedFilter
            {
                Filter = filter,
                Summary = DescribeFilter(filter),
                EndingBankroll = tune.EndingBankroll,
                Profit = profit,
                Roi = roi,
                BetCount = tune.BetCount,
                WinCount = tune.WinCount,
                StrikeRate = strikeRate,
                MaxDrawdownPercent = tune.MaxDrawdownPercent,
                MeetsMinimumBets = true,
                BetSelectionSignature = tune.SelectionSignature,
                TuneEndingBankroll = tune.EndingBankroll,
                TuneProfit = profit,
                TuneRoi = roi,
                TuneBetCount = tune.BetCount,
                TuneWinCount = tune.WinCount,
                TuneStrikeRate = strikeRate,
                TuneMaxDrawdownPercent = tune.MaxDrawdownPercent,
                TuneMaxDrawdown = tune.MaxDrawdown,
                TuneDistinctRaceDays = tune.DistinctBetDays,
                TuneDistinctCourses = tune.DistinctCourses,
                DistinctRaceDays = tune.DistinctBetDays,
                DistinctCourses = tune.DistinctCourses,
                FilterRestrictionCount = CountRestrictions(filter),
                RacesPassedRaceFilter = tune.RacesPassedRaceFilter,
                RobustScore = robust
            };
        }

        private static void ApplyConfirmResult(
            CandidateWork work,
            BettingSimulationResult confirm,
            int minimumBets,
            int minimumConfirmBets,
            int minimumConfirmDays,
            int minimumCourses)
        {
            ApplyConfirmMetricsToResult(
                work.Result,
                confirm,
                work.TuneSelectionSignature,
                minimumBets,
                minimumConfirmBets,
                minimumConfirmDays,
                minimumCourses);
        }

        private static void ApplyConfirmMetricsToResult(
            DayReportOptimizedFilter result,
            BettingSimulationResult confirm,
            string tuneSelectionSignature,
            int minimumBets,
            int minimumConfirmBets,
            int minimumConfirmDays,
            int minimumCourses)
        {
            result.EndingBankroll = confirm.EndingBankroll;
            result.Profit = confirm.Profit;
            result.Roi = confirm.Roi;
            result.BetCount = confirm.BetCount;
            result.WinCount = confirm.WinCount;
            result.StrikeRate = confirm.StrikeRate;
            result.MaxDrawdownPercent = confirm.MaxDrawdownPercent;
            result.ConfirmEndingBankroll = confirm.EndingBankroll;
            result.ConfirmProfit = confirm.Profit;
            result.ConfirmRoi = confirm.Roi;
            result.ConfirmBetCount = confirm.BetCount;
            result.ConfirmWinCount = confirm.WinCount;
            result.ConfirmStrikeRate = confirm.StrikeRate;
            result.ConfirmMaxDrawdownPercent = confirm.MaxDrawdownPercent;
            result.ConfirmMaxDrawdown = confirm.MaxDrawdown;
            result.ConfirmDistinctRaceDays = confirm.DistinctBetDays;
            result.ConfirmDistinctCourses = confirm.DistinctCourses;
            result.DistinctRaceDays = result.TuneDistinctRaceDays + confirm.DistinctBetDays;
            result.DistinctCourses = Math.Max(result.TuneDistinctCourses, confirm.DistinctCourses);
            result.RacesPassedRaceFilter = confirm.RacesPassedRaceFilter;
            result.BetSelectionSignature = $"{tuneSelectionSignature}->{confirm.SelectionSignature}";
            result.ConfirmSelectionSignature = confirm.SelectionSignature;
            result.RobustScore = confirm.EndingBankroll - 0.25m * confirm.MaxDrawdown;
            AppendRobustnessWarning(
                result,
                minimumBets,
                minimumConfirmBets,
                minimumConfirmDays,
                minimumCourses);
        }

        private static DayReportFilterOptimizationResult OptimizeMultiFilter(
            MultiFilterContext context)
        {
            int requestedCount = Math.Clamp(
                context.Baseline.OptimizerFilterCount <= 1
                    ? 2
                    : context.Baseline.OptimizerFilterCount,
                2,
                10);

            DayReportFilterOptimizationResult EmptyResult(string message) => new()
            {
                SnapshotKey = context.Snapshot.Summary.Key,
                ValidationStart = context.ValidationStart,
                ValidationEnd = context.ValidationEnd,
                TuneStart = context.TuneStart,
                TuneEnd = context.TuneEnd,
                ConfirmStart = context.ConfirmStart,
                ConfirmEnd = context.ConfirmEnd,
                ConfirmPercent = context.ConfirmPercent,
                EvaluatedCombinations = context.EvaluatedCombinations,
                UniqueBetSets = context.UniqueBetSets,
                SearchSpaceCombinations = context.SearchSpaceCombinations,
                ExhaustiveSearchCompleted = context.EvaluatedCombinations == context.SearchSpaceCombinations,
                MinimumBets = context.MinimumBets,
                MinimumConfirmBets = context.MinimumConfirmBets,
                MinimumBetDays = context.MinimumBetDays,
                MinimumConfirmDays = context.MinimumConfirmDays,
                MinimumCourses = context.MinimumCourses,
                MultiFilterMode = true,
                RequestedFilterCount = requestedCount,
                ActualFilterCount = 0,
                Message = message
            };

            var allConfirmRaces = context.PreparedRaces
                .Where(item => item.Race.RaceDate.HasValue &&
                               item.Race.RaceDate.Value.Date >= context.ConfirmStart &&
                               item.Race.RaceDate.Value.Date <= context.ConfirmEnd)
                .OrderBy(item => item.Race.RaceDate)
                .ThenBy(item => item.Race.RaceId)
                .ToList();
            for (int i = 0; i < allConfirmRaces.Count; i++)
            {
                allConfirmRaces[i].ConfirmIndex = i;
            }

            var orderedCandidates = context.TuneByKey.Values
                .OrderBy(work => work.Result, Comparer<DayReportOptimizedFilter>.Create(CompareTune))
                .ToList();
            if (orderedCandidates.Count == 0 || allConfirmRaces.Count == 0)
            {
                return EmptyResult(
                    "No tune-window filter combinations met the minimum sample requirements for a multi-filter portfolio.");
            }

            var pool = new List<CandidateWork>();
            var poolKeys = new HashSet<string>(StringComparer.Ordinal);
            void AddToPool(CandidateWork work)
            {
                string key = $"{work.TuneSelectionSignature}|{work.ExecutionKey}";
                if (poolKeys.Add(key))
                {
                    pool.Add(work);
                }
            }

            int topCount = Math.Min(200, Math.Max(120, requestedCount * 24));
            foreach (var work in orderedCandidates.Take(topCount))
            {
                AddToPool(work);
            }

            // Also keep the best candidate from each broad race-condition
            // segment so complementary filters are not all from one bucket.
            int diversitySlots = Math.Min(40, Math.Max(10, requestedCount * 5));
            int addedDiversity = 0;
            foreach (var group in orderedCandidates.GroupBy(
                         work => $"{work.Bucket.Filter.RaceType}|{work.Bucket.Filter.Going}|{work.Bucket.Filter.Surface}",
                         StringComparer.OrdinalIgnoreCase))
            {
                if (addedDiversity >= diversitySlots)
                {
                    break;
                }

                var best = group.First();
                string key = $"{best.TuneSelectionSignature}|{best.ExecutionKey}";
                if (poolKeys.Add(key))
                {
                    pool.Add(best);
                    addedDiversity++;
                }
            }

            // Validate every shortlisted leg individually on confirm first.
            Parallel.ForEach(
                pool,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(Environment.ProcessorCount, 8)) },
                work =>
                {
                    if (work.Bucket.ConfirmSnapshot.Races.Count == 0)
                    {
                        return;
                    }

                    var confirmFilter = work.Filter.Clone();
                    confirmFilter.ConfirmPercent = 0m;
                    confirmFilter.BootstrapSamples = 0;
                    confirmFilter.Page = 1;
                    var confirm = BettingSimulationEngine.Simulate(
                        work.Bucket.ConfirmSnapshot,
                        confirmFilter,
                        collectDetails: false);
                    work.ConfirmResult = confirm;
                    ApplyConfirmResult(
                        work,
                        confirm,
                        context.MinimumBets,
                        context.MinimumConfirmBets,
                        context.MinimumConfirmDays,
                        context.MinimumCourses);
                    work.Result.MeetsMinimumBets =
                        confirm.BetCount >= context.MinimumConfirmBets &&
                        confirm.DistinctBetDays >= context.MinimumConfirmDays &&
                        confirm.DistinctCourses >= context.MinimumCourses;
                });

            int wordCount = (allConfirmRaces.Count + 63) / 64;
            var poolLegs = new List<PortfolioLegData>(pool.Count);
            foreach (var work in pool)
            {
                if (work.ConfirmResult is null || work.ConfirmResult.BetCount <= 0)
                {
                    continue;
                }

                poolLegs.Add(BuildPortfolioLegData(work, wordCount, confirm: true));
            }

            var scratch = new PortfolioEvalScratch(allConfirmRaces.Count, wordCount);
            var selected = new List<PortfolioLegData>();
            var remaining = new List<PortfolioLegData>(poolLegs);
            bool hasCurrentOutcome = false;
            PreparedOutcome currentOutcome = default;

            // Greedy forward selection on the confirm window: the first step
            // picks the strongest individual confirm filter and each extra
            // leg must change the merged bet set, choosing the addition with
            // the best resulting confirm robust score. This prevents
            // tune-only outliers from dominating the union.
            for (int step = 0; step < requestedCount && remaining.Count > 0; step++)
            {
                PortfolioLegData? bestLeg = null;
                PreparedOutcome bestOutcome = default;
                bool hasBest = false;

                foreach (var leg in remaining)
                {
                    var trial = new List<PortfolioLegData>(selected.Count + 1);
                    trial.AddRange(selected);
                    trial.Add(leg);
                    var outcome = EvaluatePreparedPortfolio(
                        allConfirmRaces,
                        context.Settings,
                        trial,
                        scratch);
                    if (outcome.BetCount < context.MinimumConfirmBets ||
                        outcome.DistinctBetDays < context.MinimumConfirmDays ||
                        outcome.DistinctCourses < context.MinimumCourses)
                    {
                        continue;
                    }

                    bool changesSelection = !hasCurrentOutcome ||
                                            !string.Equals(
                                                outcome.SelectionSignature,
                                                currentOutcome.SelectionSignature,
                                                StringComparison.Ordinal);
                    if (!changesSelection)
                    {
                        continue;
                    }

                    if (!hasBest || IsBetterUnionOutcome(outcome, bestOutcome))
                    {
                        bestLeg = leg;
                        bestOutcome = outcome;
                        hasBest = true;
                    }
                }

                if (!hasBest)
                {
                    break;
                }

                selected.Add(bestLeg!);
                remaining.Remove(bestLeg!);
                currentOutcome = bestOutcome;
                hasCurrentOutcome = true;
            }

            if (selected.Count == 0)
            {
                return EmptyResult(
                    "No multi-filter portfolio met the confirm-window minimum sample requirements.");
            }

            var legFilters = selected
                .Select(leg => leg.Work.Filter.Clone())
                .ToList();
            foreach (var legFilter in legFilters)
            {
                legFilter.PortfolioFilters = new List<SimulatorFilterRequest>();
                legFilter.FromDate = null;
                legFilter.ToDate = null;
            }

            var portfolioFilter = BuildPortfolioFilter(context.Baseline, legFilters);
            var tuneFilter = portfolioFilter.Clone();
            tuneFilter.FromDate = context.TuneStart;
            tuneFilter.ToDate = context.TuneEnd;
            tuneFilter.BootstrapSamples = 0;
            tuneFilter.ConfirmPercent = 0m;
            var tuneEngine = BettingSimulationEngine.Simulate(
                context.Snapshot,
                tuneFilter,
                collectDetails: false);

            var confirmFilter = portfolioFilter.Clone();
            confirmFilter.FromDate = context.ConfirmStart;
            confirmFilter.ToDate = context.ConfirmEnd;
            confirmFilter.BootstrapSamples = 0;
            confirmFilter.ConfirmPercent = 0m;
            var confirmEngine = BettingSimulationEngine.Simulate(
                context.Snapshot,
                confirmFilter,
                collectDetails: false);

            int bootstrapSamples = Math.Clamp(
                context.Baseline.BootstrapSamples > 0 ? context.Baseline.BootstrapSamples : 300,
                100,
                500);
            var detailedFilter = portfolioFilter.Clone();
            detailedFilter.FromDate = context.ConfirmStart;
            detailedFilter.ToDate = context.ConfirmEnd;
            detailedFilter.BootstrapSamples = bootstrapSamples;
            detailedFilter.ConfirmPercent = 0m;
            var detailed = BettingSimulationEngine.Simulate(
                context.Snapshot,
                detailedFilter,
                collectDetails: true);

            decimal profitLow = detailed.BetCount > 0 ? detailed.ProfitConfidenceLow : 0m;
            double roiLow = detailed.BetCount > 0 ? detailed.RoiConfidenceLow : 0d;
            bool meetsConfirm = confirmEngine.BetCount >= context.MinimumConfirmBets &&
                                confirmEngine.DistinctBetDays >= context.MinimumConfirmDays &&
                                confirmEngine.DistinctCourses >= context.MinimumCourses;
            var combined = new DayReportOptimizedFilter
            {
                Filter = portfolioFilter,
                Summary = $"Union of {selected.Count} filters (merged and deduplicated selections)",
                IsPortfolio = true,
                EndingBankroll = confirmEngine.EndingBankroll,
                Profit = confirmEngine.Profit,
                Roi = confirmEngine.Roi,
                BetCount = confirmEngine.BetCount,
                WinCount = confirmEngine.WinCount,
                StrikeRate = confirmEngine.StrikeRate,
                MaxDrawdownPercent = confirmEngine.MaxDrawdownPercent,
                MeetsMinimumBets = meetsConfirm,
                BetSelectionSignature = $"{tuneEngine.SelectionSignature}->{confirmEngine.SelectionSignature}",
                ConfirmSelectionSignature = confirmEngine.SelectionSignature,
                TuneEndingBankroll = tuneEngine.EndingBankroll,
                TuneProfit = tuneEngine.Profit,
                TuneRoi = tuneEngine.Roi,
                TuneBetCount = tuneEngine.BetCount,
                TuneWinCount = tuneEngine.WinCount,
                TuneStrikeRate = tuneEngine.StrikeRate,
                TuneMaxDrawdownPercent = tuneEngine.MaxDrawdownPercent,
                TuneMaxDrawdown = tuneEngine.MaxDrawdown,
                TuneDistinctRaceDays = tuneEngine.DistinctBetDays,
                TuneDistinctCourses = tuneEngine.DistinctCourses,
                ConfirmEndingBankroll = confirmEngine.EndingBankroll,
                ConfirmProfit = confirmEngine.Profit,
                ConfirmRoi = confirmEngine.Roi,
                ConfirmBetCount = confirmEngine.BetCount,
                ConfirmWinCount = confirmEngine.WinCount,
                ConfirmStrikeRate = confirmEngine.StrikeRate,
                ConfirmMaxDrawdownPercent = confirmEngine.MaxDrawdownPercent,
                ConfirmMaxDrawdown = confirmEngine.MaxDrawdown,
                ConfirmDistinctRaceDays = confirmEngine.DistinctBetDays,
                ConfirmDistinctCourses = confirmEngine.DistinctCourses,
                ConfirmProfitConfidenceLow = profitLow,
                ConfirmRoiConfidenceLow = roiLow,
                RobustScore = confirmEngine.EndingBankroll -
                              0.25m * confirmEngine.MaxDrawdown +
                              Math.Min(0m, profitLow),
                DistinctRaceDays = tuneEngine.DistinctBetDays + confirmEngine.DistinctBetDays,
                DistinctCourses = Math.Max(tuneEngine.DistinctCourses, confirmEngine.DistinctCourses),
                FilterRestrictionCount = legFilters.Sum(CountRestrictions),
                RacesPassedRaceFilter = confirmEngine.RacesPassedRaceFilter
            };
            AppendRobustnessWarning(
                combined,
                context.MinimumBets,
                context.MinimumConfirmBets,
                context.MinimumConfirmDays,
                context.MinimumCourses);
            if (!meetsConfirm)
            {
                combined.SmallSample = true;
                string belowMinimum =
                    $"Combined confirm sample below minimum: {combined.ConfirmBetCount} bet(s), " +
                    $"{combined.ConfirmDistinctRaceDays} day(s), {combined.ConfirmDistinctCourses} meeting(s).";
                combined.Warning = string.IsNullOrWhiteSpace(combined.Warning)
                    ? belowMinimum
                    : $"{belowMinimum} {combined.Warning}";
            }

            var legResults = selected
                .Select(leg => leg.Work.Result)
                .ToList();
            combined.PortfolioLegs = legResults;
            string searchNote =
                $"Exhaustive tune core grid; {pool.Count} shortlisted tune candidates were validated individually on confirm, " +
                "and the union portfolio was built greedily on the confirm window (each added leg must change the merged wager set, choosing the best confirm robust score). " +
                "The merged union and legs are replayed with the main engine. Legs share execution/staking settings; candidate selections are merged and deduplicated.";
            if (selected.Count < requestedCount)
            {
                searchNote +=
                    $" Only {selected.Count} of {requestedCount} filters changed the merged bet set; redundant additions were stopped.";
            }

            return new DayReportFilterOptimizationResult
            {
                SnapshotKey = context.Snapshot.Summary.Key,
                ValidationStart = context.ValidationStart,
                ValidationEnd = context.ValidationEnd,
                TuneStart = context.TuneStart,
                TuneEnd = context.TuneEnd,
                ConfirmStart = context.ConfirmStart,
                ConfirmEnd = context.ConfirmEnd,
                ConfirmPercent = context.ConfirmPercent,
                EvaluatedCombinations = context.EvaluatedCombinations,
                UniqueBetSets = context.UniqueBetSets,
                ConfirmCandidatesEvaluated = pool.Count + 1,
                SearchSpaceCombinations = context.SearchSpaceCombinations,
                ExhaustiveSearchCompleted = context.EvaluatedCombinations == context.SearchSpaceCombinations,
                MinimumBets = context.MinimumBets,
                MinimumConfirmBets = context.MinimumConfirmBets,
                MinimumBetDays = context.MinimumBetDays,
                MinimumConfirmDays = context.MinimumConfirmDays,
                MinimumCourses = context.MinimumCourses,
                MultiFilterMode = true,
                RequestedFilterCount = requestedCount,
                ActualFilterCount = selected.Count,
                SearchNote = searchNote,
                Combinations = new List<DayReportOptimizedFilter> { combined },
                PortfolioLegs = legResults
            };
        }

        private static SimulatorFilterRequest BuildPortfolioFilter(
            SimulatorFilterRequest baseline,
            IReadOnlyList<SimulatorFilterRequest> legs)
            => DayReportRecommendationService.CreateCombinedPortfolio(baseline, legs);

        private static PortfolioLegData BuildPortfolioLegData(
            CandidateWork work,
            int wordCount,
            bool confirm)
        {
            var thresholds = BuildPortfolioLegThresholds(work.Filter);
            var passedBitset = new ulong[wordCount];
            var raceMasks = new List<(int RaceIndex, ulong CandidateMask)>();
            var sourceRaces = confirm ? work.Bucket.ConfirmRaces : work.Bucket.TuneRaces;
            foreach (var prepared in sourceRaces)
            {
                int raceIndex = confirm ? prepared.ConfirmIndex : prepared.TuneIndex;
                if (raceIndex < 0)
                {
                    continue;
                }

                passedBitset[raceIndex >> 6] |= 1UL << (raceIndex & 63);
                if (prepared.RawMax - prepared.RawMin < thresholds.MinProbabilitySpread)
                {
                    continue;
                }

                var candidates = prepared.Candidates;
                int candidateLimit = Math.Min(candidates.Length, 64);
                ulong mask = 0UL;
                for (int i = 0; i < candidateLimit; i++)
                {
                    ref readonly PreparedCandidate candidate = ref candidates[i];
                    if (candidate.Edge < thresholds.MinEdge ||
                        (thresholds.MaxEdge.HasValue && candidate.Edge > thresholds.MaxEdge.Value) ||
                        (decimal)candidate.Probability < thresholds.MinAiProbability ||
                        (thresholds.MaxAiProbability.HasValue &&
                         (decimal)candidate.Probability > thresholds.MaxAiProbability.Value) ||
                        candidate.DecimalOdds < thresholds.MinOdds ||
                        (thresholds.MaxOdds.HasValue && candidate.DecimalOdds > thresholds.MaxOdds.Value))
                    {
                        continue;
                    }

                    mask |= 1UL << i;
                }

                if (mask != 0UL)
                {
                    raceMasks.Add((raceIndex, mask));
                }
            }

            return new PortfolioLegData
            {
                Work = work,
                PassedBitset = passedBitset,
                RaceMasks = raceMasks
            };
        }

        private static PortfolioLegThresholds BuildPortfolioLegThresholds(
            SimulatorFilterRequest filter)
        {
            return new PortfolioLegThresholds
            {
                MinEdge = (double)(filter.MinEdgePercent / 100m),
                MaxEdge = filter.MaxEdgePercent.HasValue
                    ? (double)(filter.MaxEdgePercent.Value / 100m)
                    : null,
                MinAiProbability = Math.Clamp(
                    filter.MinAiProbabilityPercent / 100m,
                    0m,
                    1m),
                MaxAiProbability = filter.MaxAiProbabilityPercent.HasValue
                    ? Math.Clamp(filter.MaxAiProbabilityPercent.Value / 100m, 0m, 1m)
                    : null,
                MinOdds = filter.MinOdds,
                MaxOdds = filter.MaxOdds,
                MinProbabilitySpread = (double)filter.MinProbabilitySpread
            };
        }

        private static bool IsBetterUnionOutcome(
            PreparedOutcome candidate,
            PreparedOutcome current)
        {
            decimal candidateRobust = candidate.EndingBankroll - 0.25m * candidate.MaxDrawdown;
            decimal currentRobust = current.EndingBankroll - 0.25m * current.MaxDrawdown;
            if (candidateRobust != currentRobust)
            {
                return candidateRobust > currentRobust;
            }

            if (candidate.EndingBankroll != current.EndingBankroll)
            {
                return candidate.EndingBankroll > current.EndingBankroll;
            }

            if (candidate.MaxDrawdown != current.MaxDrawdown)
            {
                return candidate.MaxDrawdown < current.MaxDrawdown;
            }

            return candidate.BetCount > current.BetCount;
        }

        private static void AppendRobustnessWarning(
            DayReportOptimizedFilter result,
            int minimumBets,
            int minimumConfirmBets,
            int minimumConfirmDays,
            int minimumCourses)
        {
            var warnings = new List<string>();
            bool small = minimumBets >= 30 &&
                         (result.ConfirmBetCount < Math.Max(25, minimumConfirmBets) ||
                          result.ConfirmDistinctRaceDays < Math.Max(5, minimumConfirmDays) ||
                          result.ConfirmDistinctCourses < minimumCourses);
            if (minimumBets < 30 &&
                (result.ConfirmBetCount < minimumConfirmBets ||
                 result.ConfirmDistinctRaceDays < minimumConfirmDays ||
                 result.ConfirmDistinctCourses < minimumCourses))
            {
                small = true;
            }

            result.SmallSample = small;
            if (small)
            {
                warnings.Add(
                    $"Small confirm sample: {result.ConfirmBetCount} bet(s), " +
                    $"{result.ConfirmDistinctRaceDays} day(s), {result.ConfirmDistinctCourses} meeting(s).");
            }

            if (result.ConfirmProfitConfidenceLow < 0m)
            {
                warnings.Add("Confirm profit confidence interval includes a loss.");
            }

            result.Warning = warnings.Count == 0 ? null : string.Join(" ", warnings);
        }

        private static PreparedSettings BuildPreparedSettings(
            SimulatorFilterRequest baseline,
            decimal startingBankroll)
        {
            return new PreparedSettings
            {
                StartingBankroll = Math.Max(0m, startingBankroll),
                StakeMode = baseline.StakeMode,
                FlatStake = baseline.FlatStake,
                BankrollPercent = Math.Clamp(baseline.BankrollPercent, 0m, 100m),
                MaxStakePercentFraction = Math.Clamp(baseline.MaxStakePercent, 0m, 100m) / 100m,
                MaxDailyStakePercentFraction = Math.Clamp(baseline.MaxDailyStakePercent, 0m, 100m) / 100m,
                MaxDailyLossPercentFraction = Math.Clamp(baseline.MaxDailyLossPercent, 0m, 100m) / 100m,
                MaxStakeAmount = baseline.MaxStakeAmount,
                MinStake = baseline.MinStake,
                BetsPerRace = Math.Clamp(baseline.BetsPerRace, 1, 10),
                Commission = Math.Clamp(baseline.CommissionPercent / 100m, 0m, 1m),
                Slippage = Math.Clamp(baseline.PriceSlippagePercent / 100m, 0m, 0.90m),
                MaxKelly = Math.Clamp(baseline.MaxKellyPercent / 100m, 0m, 1m),
                KellyMultiplier = Math.Clamp(baseline.KellyMultiplier, 0m, 1m),
                PriceSource = baseline.PriceSource,
                BetSide = baseline.BetSide,
                SelectionStrategy = baseline.SelectionStrategy,
                MaxEdgeFraction = baseline.MaxEdgePercent.HasValue
                    ? (double)(baseline.MaxEdgePercent.Value / 100m)
                    : null,
                MinAiProbabilityFraction = Math.Clamp(
                    baseline.MinAiProbabilityPercent / 100m,
                    0m,
                    1m),
                MaxAiProbabilityFraction = baseline.MaxAiProbabilityPercent.HasValue
                    ? Math.Clamp(baseline.MaxAiProbabilityPercent.Value / 100m, 0m, 1m)
                    : null
            };
        }

        private static PreparedRace PrepareRace(
            SimulatorRace race,
            PreparedSettings settings)
        {
            var rows = race.Runners;
            double rawMin = double.PositiveInfinity;
            double rawMax = double.NegativeInfinity;
            foreach (var row in rows)
            {
                rawMin = Math.Min(rawMin, row.RawProbability);
                rawMax = Math.Max(rawMax, row.RawProbability);
            }

            var candidates = new List<PreparedCandidate>(rows.Count);
            foreach (var row in rows)
            {
                decimal? selectedBackOdds = ResolvePreparedPrice(row, settings.PriceSource, settings.BetSide);
                if (!selectedBackOdds.HasValue || selectedBackOdds.Value <= 1m)
                {
                    continue;
                }

                decimal adjustedOdds;
                decimal effectiveOdds;
                if (settings.BetSide == SimulatorBetSide.Lay)
                {
                    var rawLayOdds = BettingMath.CalculateDerivedLayDecimalOdds(selectedBackOdds.Value);
                    if (!rawLayOdds.HasValue || rawLayOdds.Value <= 1m)
                    {
                        continue;
                    }

                    adjustedOdds = BettingMath.ApplyPriceSlippage(
                        rawLayOdds.Value,
                        settings.Slippage,
                        SimulatorBetSide.Lay);
                    if (adjustedOdds <= 1m)
                    {
                        continue;
                    }

                    effectiveOdds = BettingMath.CalculateEffectiveLayDecimalOdds(
                        adjustedOdds,
                        settings.Commission);
                }
                else
                {
                    adjustedOdds = BettingMath.ApplyPriceSlippage(
                        selectedBackOdds.Value,
                        settings.Slippage,
                        SimulatorBetSide.Back);
                    if (adjustedOdds <= 1m)
                    {
                        continue;
                    }

                    effectiveOdds = BettingMath.CalculateEffectiveDecimalOdds(
                        adjustedOdds,
                        settings.Commission);
                }

                if (effectiveOdds <= 1m)
                {
                    continue;
                }

                double probability = Math.Clamp(row.Probability, 1e-9d, 1d - 1e-9d);
                double betWinProbability = settings.BetSide == SimulatorBetSide.Lay
                    ? 1d - probability
                    : probability;
                double marketWinProbability = BettingMath.CalculateMarketWinProbability(
                    effectiveOdds,
                    settings.BetSide);
                if (!double.IsFinite(marketWinProbability) || marketWinProbability <= 0d)
                {
                    continue;
                }

                double differential = settings.BetSide == SimulatorBetSide.Lay
                    ? marketWinProbability - probability
                    : probability - marketWinProbability;
                candidates.Add(new PreparedCandidate
                {
                    Row = row,
                    Probability = probability,
                    MarketProbability = marketWinProbability,
                    Differential = differential,
                    Edge = betWinProbability * (double)effectiveOdds - 1d,
                    DecimalOdds = adjustedOdds,
                    EffectiveDecimalOdds = effectiveOdds,
                    KellyFraction = BettingMath.CalculateKellyFraction(
                        betWinProbability,
                        (double)effectiveOdds,
                        settings.MaxKelly,
                        settings.KellyMultiplier)
                });
            }

            IEnumerable<PreparedCandidate> ordered = settings.SelectionStrategy switch
            {
                SimulatorSelectionStrategy.HighestEdge => candidates
                    .OrderByDescending(candidate => candidate.Edge)
                    .ThenByDescending(candidate => candidate.Probability),
                SimulatorSelectionStrategy.HighestKelly => candidates
                    .OrderByDescending(candidate => candidate.KellyFraction)
                    .ThenByDescending(candidate => candidate.Edge),
                SimulatorSelectionStrategy.ShortestPrice or SimulatorSelectionStrategy.MarketFavourite =>
                    candidates
                        .OrderBy(candidate => candidate.DecimalOdds)
                        .ThenByDescending(candidate => candidate.Probability),
                SimulatorSelectionStrategy.ModelTopPick => candidates
                    .OrderByDescending(candidate => candidate.Probability)
                    .ThenBy(candidate => candidate.DecimalOdds),
                _ => candidates
                    .OrderByDescending(candidate => candidate.Differential)
                    .ThenByDescending(candidate => candidate.Probability)
            };

            return new PreparedRace
            {
                Race = race,
                Candidates = ordered.ToArray(),
                RawMin = rawMin,
                RawMax = rawMax
            };
        }

        private static decimal? ResolvePreparedPrice(
            SimulatorRunnerRow row,
            SimulatorPriceSource priceSource,
            SimulatorBetSide betSide)
        {
            static decimal? Valid(decimal? price) => price is > 1m ? price : null;

            switch (priceSource)
            {
                case SimulatorPriceSource.BetfairSp:
                    return Valid(row.BetfairSp) ?? Valid(row.DecimalOdds);
                case SimulatorPriceSource.LastTraded:
                    return Valid(row.BetfairLastTradedPrice) ?? Valid(row.DecimalOdds);
                case SimulatorPriceSource.BestAvailable:
                    decimal?[] prices =
                    {
                        Valid(row.DecimalOdds),
                        Valid(row.BetfairSp),
                        Valid(row.BetfairLastTradedPrice)
                    };
                    decimal? chosen = null;
                    foreach (var price in prices)
                    {
                        if (!price.HasValue)
                        {
                            continue;
                        }

                        // For a lay, a lower derived lay price is the better
                        // (less liability for the same backer stake) quote.
                        bool better = !chosen.HasValue ||
                            (betSide == SimulatorBetSide.Lay
                                ? price.Value < chosen.Value
                                : price.Value > chosen.Value);
                        if (better)
                        {
                            chosen = price;
                        }
                    }

                    return chosen;
                default:
                    return Valid(row.DecimalOdds);
            }
        }

        private static PreparedOutcome EvaluatePrepared(
            IReadOnlyList<PreparedRace> races,
            PreparedSettings settings,
            SimulatorFilterRequest filter)
        {
            decimal bankroll = settings.StartingBankroll;
            decimal totalStaked = 0m;
            decimal peakBankroll = bankroll;
            decimal maxDrawdown = 0m;
            decimal maxDrawdownPercent = 0m;
            int wins = 0;
            int betCount = 0;
            int racesPassedRaceFilter = 0;
            var betDays = new HashSet<DateTime>();
            var betCourses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ulong selectionHash = 14695981039346656037UL;
            HashInt(ref selectionHash, (int)settings.BetSide);

            decimal maxStakePercent = settings.MaxStakePercentFraction;
            decimal maxDailyStakePercent = settings.MaxDailyStakePercentFraction;
            decimal maxDailyLossPercent = settings.MaxDailyLossPercentFraction;
            int betsToPlace = settings.BetsPerRace;
            double minEdge = (double)(filter.MinEdgePercent / 100m);
            double? maxEdge = settings.MaxEdgeFraction;
            decimal minAiProbability = settings.MinAiProbabilityFraction;
            decimal? maxAiProbability = settings.MaxAiProbabilityFraction;
            decimal minOdds = filter.MinOdds;
            decimal? maxOdds = filter.MaxOdds;
            double minProbabilitySpread = (double)filter.MinProbabilitySpread;
            var stakeMode = settings.StakeMode;

            DateTime? currentDay = null;
            decimal dayStartBankroll = settings.StartingBankroll;
            decimal dayStaked = 0m;
            decimal dayProfit = 0m;

            for (int raceIndex = 0; raceIndex < races.Count; raceIndex++)
            {
                if (bankroll <= 0m)
                {
                    break;
                }

                var prepared = races[raceIndex];
                var race = prepared.Race;
                racesPassedRaceFilter++;
                if (prepared.RawMax - prepared.RawMin < minProbabilitySpread)
                {
                    continue;
                }

                var candidates = prepared.Candidates;
                if (candidates.Length == 0)
                {
                    continue;
                }

                int raceBets = 0;
                DateTime? raceDay = race.RaceDate?.Date;
                string? courseName = race.CourseName;
                for (int candidateIndex = 0; candidateIndex < candidates.Length; candidateIndex++)
                {
                    if (raceBets >= betsToPlace || bankroll <= 0m)
                    {
                        break;
                    }

                    ref readonly PreparedCandidate candidate = ref candidates[candidateIndex];
                    if (candidate.Edge < minEdge ||
                        (maxEdge.HasValue && candidate.Edge > maxEdge.Value) ||
                        (decimal)candidate.Probability < minAiProbability ||
                        (maxAiProbability.HasValue && (decimal)candidate.Probability > maxAiProbability.Value) ||
                        candidate.DecimalOdds < minOdds ||
                        (maxOdds.HasValue && candidate.DecimalOdds > maxOdds.Value))
                    {
                        continue;
                    }

                    if (currentDay != raceDay)
                    {
                        currentDay = raceDay;
                        dayStartBankroll = bankroll;
                        dayStaked = 0m;
                        dayProfit = 0m;
                    }

                    if (maxDailyStakePercent > 0m &&
                        dayStaked >= dayStartBankroll * maxDailyStakePercent)
                    {
                        break;
                    }

                    if (maxDailyLossPercent > 0m &&
                        dayStartBankroll > 0m &&
                        dayProfit <= -dayStartBankroll * maxDailyLossPercent)
                    {
                        break;
                    }

                    decimal stake;
                    switch (stakeMode)
                    {
                        case SimulatorStakeMode.Flat:
                            stake = Math.Max(0m, settings.FlatStake);
                            if (stake <= 0m)
                            {
                                stake = 0m;
                            }
                            else
                            {
                                stake = Math.Min(stake, bankroll);
                                stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
                            }
                            break;
                        case SimulatorStakeMode.BankrollPercent:
                            stake = bankroll * settings.BankrollPercent / 100m;
                            if (stake <= 0m)
                            {
                                stake = 0m;
                            }
                            else
                            {
                                stake = Math.Min(stake, bankroll);
                                stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
                            }
                            break;
                        default:
                            stake = BettingMath.CalculateSequentialStake(
                                bankroll,
                                candidate.KellyFraction);
                            break;
                    }

                    if (stake <= 0m)
                    {
                        continue;
                    }

                    if (maxStakePercent > 0m)
                    {
                        stake = Math.Min(stake, bankroll * maxStakePercent);
                    }

                    if (settings.MaxStakeAmount.HasValue)
                    {
                        stake = Math.Min(stake, Math.Max(0m, settings.MaxStakeAmount.Value));
                    }

                    if (maxDailyStakePercent > 0m)
                    {
                        decimal remainingDaily = dayStartBankroll * maxDailyStakePercent - dayStaked;
                        stake = Math.Min(stake, Math.Max(0m, remainingDaily));
                    }

                    stake = Math.Min(stake, bankroll);
                    stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
                    if (stake <= 0m || stake < settings.MinStake)
                    {
                        continue;
                    }

                    bankroll -= stake;
                    totalStaked += stake;
                    dayStaked += stake;

                    bool won = settings.BetSide == SimulatorBetSide.Lay
                        ? !candidate.Row.Won
                        : candidate.Row.Won;
                    decimal profit;
                    if (won)
                    {
                        wins++;
                        profit = stake * (candidate.EffectiveDecimalOdds - 1m);
                        bankroll += stake * candidate.EffectiveDecimalOdds;
                    }
                    else
                    {
                        profit = -stake;
                    }

                    dayProfit += profit;
                    raceBets++;
                    betCount++;
                    peakBankroll = Math.Max(peakBankroll, bankroll);
                    decimal drawdown = peakBankroll - bankroll;
                    if (drawdown > maxDrawdown)
                    {
                        maxDrawdown = drawdown;
                        maxDrawdownPercent = peakBankroll > 0m
                            ? drawdown / peakBankroll
                            : 0m;
                    }

                    betDays.Add(race.RaceDate?.Date ?? DateTime.MinValue);
                    if (!string.IsNullOrWhiteSpace(courseName))
                    {
                        betCourses.Add(courseName.Trim());
                    }

                    HashInt(ref selectionHash, candidate.Row.RaceId);
                    HashText(ref selectionHash, candidate.Row.HorseName);
                    HashInt(ref selectionHash, candidate.Row.FinishPosition ?? 0);
                }
            }

            return new PreparedOutcome
            {
                EndingBankroll = bankroll,
                TotalStaked = totalStaked,
                MaxDrawdown = maxDrawdown,
                MaxDrawdownPercent = maxDrawdownPercent,
                BetCount = betCount,
                WinCount = wins,
                RacesPassedRaceFilter = racesPassedRaceFilter,
                DistinctBetDays = betDays.Count,
                DistinctCourses = betCourses.Count,
                SelectionSignature = $"{betCount}:{selectionHash:X16}"
            };
        }

        private static PreparedOutcome EvaluatePreparedPortfolio(
            IReadOnlyList<PreparedRace> races,
            PreparedSettings settings,
            IReadOnlyList<PortfolioLegData> legs,
            PortfolioEvalScratch scratch)
        {
            int evaluationId = scratch.EvaluationId + 1;
            if (evaluationId == int.MaxValue)
            {
                Array.Clear(scratch.Generations, 0, scratch.Generations.Length);
                evaluationId = 1;
            }

            scratch.EvaluationId = evaluationId;
            Array.Clear(scratch.PassedWords, 0, scratch.PassedWords.Length);
            foreach (var leg in legs)
            {
                var passed = leg.PassedBitset;
                for (int word = 0; word < passed.Length; word++)
                {
                    scratch.PassedWords[word] |= passed[word];
                }

                foreach (var (raceIndex, candidateMask) in leg.RaceMasks)
                {
                    if (raceIndex < 0 || raceIndex >= scratch.Generations.Length)
                    {
                        continue;
                    }

                    if (scratch.Generations[raceIndex] != evaluationId)
                    {
                        scratch.Generations[raceIndex] = evaluationId;
                        scratch.Masks[raceIndex] = candidateMask;
                    }
                    else
                    {
                        scratch.Masks[raceIndex] |= candidateMask;
                    }
                }
            }

            int racesPassedRaceFilter = 0;
            foreach (ulong word in scratch.PassedWords)
            {
                racesPassedRaceFilter += BitOperations.PopCount(word);
            }

            decimal bankroll = settings.StartingBankroll;
            decimal totalStaked = 0m;
            decimal peakBankroll = bankroll;
            decimal maxDrawdown = 0m;
            decimal maxDrawdownPercent = 0m;
            int wins = 0;
            int betCount = 0;
            var betDays = new HashSet<DateTime>();
            var betCourses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ulong selectionHash = 14695981039346656037UL;
            HashInt(ref selectionHash, (int)settings.BetSide);

            decimal maxStakePercent = settings.MaxStakePercentFraction;
            decimal maxDailyStakePercent = settings.MaxDailyStakePercentFraction;
            decimal maxDailyLossPercent = settings.MaxDailyLossPercentFraction;
            int betsToPlace = settings.BetsPerRace;
            var stakeMode = settings.StakeMode;
            DateTime? currentDay = null;
            decimal dayStartBankroll = settings.StartingBankroll;
            decimal dayStaked = 0m;
            decimal dayProfit = 0m;

            for (int raceIndex = 0; raceIndex < races.Count; raceIndex++)
            {
                if (bankroll <= 0m)
                {
                    break;
                }

                if (scratch.Generations[raceIndex] != evaluationId)
                {
                    continue;
                }

                ulong candidateMask = scratch.Masks[raceIndex];
                if (candidateMask == 0UL)
                {
                    continue;
                }

                var prepared = races[raceIndex];
                var race = prepared.Race;
                var candidates = prepared.Candidates;
                int raceBets = 0;
                DateTime? raceDay = race.RaceDate?.Date;
                string? courseName = race.CourseName;
                int candidateLimit = Math.Min(candidates.Length, 64);
                for (int candidateIndex = 0; candidateIndex < candidateLimit; candidateIndex++)
                {
                    if (raceBets >= betsToPlace || bankroll <= 0m)
                    {
                        break;
                    }

                    if ((candidateMask & (1UL << candidateIndex)) == 0UL)
                    {
                        continue;
                    }

                    ref readonly PreparedCandidate candidate = ref candidates[candidateIndex];
                    if (currentDay != raceDay)
                    {
                        currentDay = raceDay;
                        dayStartBankroll = bankroll;
                        dayStaked = 0m;
                        dayProfit = 0m;
                    }

                    if (maxDailyStakePercent > 0m &&
                        dayStaked >= dayStartBankroll * maxDailyStakePercent)
                    {
                        break;
                    }

                    if (maxDailyLossPercent > 0m &&
                        dayStartBankroll > 0m &&
                        dayProfit <= -dayStartBankroll * maxDailyLossPercent)
                    {
                        break;
                    }

                    decimal stake;
                    switch (stakeMode)
                    {
                        case SimulatorStakeMode.Flat:
                            stake = Math.Max(0m, settings.FlatStake);
                            if (stake <= 0m)
                            {
                                stake = 0m;
                            }
                            else
                            {
                                stake = Math.Min(stake, bankroll);
                                stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
                            }
                            break;
                        case SimulatorStakeMode.BankrollPercent:
                            stake = bankroll * settings.BankrollPercent / 100m;
                            if (stake <= 0m)
                            {
                                stake = 0m;
                            }
                            else
                            {
                                stake = Math.Min(stake, bankroll);
                                stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
                            }
                            break;
                        default:
                            stake = BettingMath.CalculateSequentialStake(
                                bankroll,
                                candidate.KellyFraction);
                            break;
                    }

                    if (stake <= 0m)
                    {
                        continue;
                    }

                    if (maxStakePercent > 0m)
                    {
                        stake = Math.Min(stake, bankroll * maxStakePercent);
                    }

                    if (settings.MaxStakeAmount.HasValue)
                    {
                        stake = Math.Min(stake, Math.Max(0m, settings.MaxStakeAmount.Value));
                    }

                    if (maxDailyStakePercent > 0m)
                    {
                        decimal remainingDaily = dayStartBankroll * maxDailyStakePercent - dayStaked;
                        stake = Math.Min(stake, Math.Max(0m, remainingDaily));
                    }

                    stake = Math.Min(stake, bankroll);
                    stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
                    if (stake <= 0m || stake < settings.MinStake)
                    {
                        continue;
                    }

                    bankroll -= stake;
                    totalStaked += stake;
                    dayStaked += stake;

                    bool won = settings.BetSide == SimulatorBetSide.Lay
                        ? !candidate.Row.Won
                        : candidate.Row.Won;
                    decimal profit;
                    if (won)
                    {
                        wins++;
                        profit = stake * (candidate.EffectiveDecimalOdds - 1m);
                        bankroll += stake * candidate.EffectiveDecimalOdds;
                    }
                    else
                    {
                        profit = -stake;
                    }

                    dayProfit += profit;
                    raceBets++;
                    betCount++;
                    peakBankroll = Math.Max(peakBankroll, bankroll);
                    decimal drawdown = peakBankroll - bankroll;
                    if (drawdown > maxDrawdown)
                    {
                        maxDrawdown = drawdown;
                        maxDrawdownPercent = peakBankroll > 0m
                            ? drawdown / peakBankroll
                            : 0m;
                    }

                    betDays.Add(race.RaceDate?.Date ?? DateTime.MinValue);
                    if (!string.IsNullOrWhiteSpace(courseName))
                    {
                        betCourses.Add(courseName.Trim());
                    }

                    HashInt(ref selectionHash, candidate.Row.RaceId);
                    HashText(ref selectionHash, candidate.Row.HorseName);
                    HashInt(ref selectionHash, candidate.Row.FinishPosition ?? 0);
                }
            }

            return new PreparedOutcome
            {
                EndingBankroll = bankroll,
                TotalStaked = totalStaked,
                MaxDrawdown = maxDrawdown,
                MaxDrawdownPercent = maxDrawdownPercent,
                BetCount = betCount,
                WinCount = wins,
                RacesPassedRaceFilter = racesPassedRaceFilter,
                DistinctBetDays = betDays.Count,
                DistinctCourses = betCourses.Count,
                SelectionSignature = $"{betCount}:{selectionHash:X16}"
            };
        }

        private static void HashInt(ref ulong hash, int value)
        {
            hash ^= (ulong)(uint)value;
            hash *= 1099511628211UL;
        }

        private static void HashText(ref ulong hash, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                foreach (char character in value)
                {
                    hash ^= char.ToUpperInvariant(character);
                    hash *= 1099511628211UL;
                }
            }

            hash ^= 0xFFFFUL;
            hash *= 1099511628211UL;
        }

        private static IReadOnlyList<GoingSurfaceOption> BuildGoingSurfaceOptions(
            IReadOnlyList<SimulatorRace> races)
        {
            var options = new List<GoingSurfaceOption>
            {
                new() { Going = null, Surface = null }
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "__any__|__any__" };
            foreach (string surface in races
                .Select(race => race.Surface?.Trim())
                .Where(value => !IsAny(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)!)
            {
                string key = $"__any__|{surface}";
                if (seen.Add(key))
                {
                    options.Add(new GoingSurfaceOption { Going = null, Surface = surface });
                }
            }

            foreach (string going in races
                .Select(race => race.Going?.Trim())
                .Where(value => !IsAny(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.OrdinalIgnoreCase)!)
            {
                string inferredSurface = InferSurface(going!);
                string key = $"{going}|{inferredSurface}";
                if (seen.Add(key))
                {
                    options.Add(new GoingSurfaceOption { Going = going, Surface = inferredSurface });
                }
            }

            return options;
        }

        private static string InferSurface(string going)
        {
            // British/Irish all-weather going is Standard or Standard / Slow.
            // Other going descriptions belong to turf courses.
            return going.Contains("standard", StringComparison.OrdinalIgnoreCase)
                ? "Allweather"
                : "Turf";
        }

        private static BettingSimulationSnapshot CreateSubSnapshot(
            BettingSimulationSnapshot source,
            IReadOnlyList<SimulatorRace> races)
        {
            return new BettingSimulationSnapshot
            {
                Summary = source.Summary,
                Races = races.ToList(),
                Runners = new List<SimulatorRunnerRow>(),
                RacesPreSorted = true
            };
        }

        private static List<SimulatorRace> GetSnapshotRaces(BettingSimulationSnapshot snapshot)
        {
            if (snapshot.Races is { Count: > 0 })
            {
                return snapshot.Races;
            }

            return snapshot.Runners
                .GroupBy(row => row.RaceId)
                .Select(group =>
                {
                    var first = group.First();
                    return new SimulatorRace
                    {
                        RaceId = group.Key,
                        RaceDate = first.RaceDate,
                        RaceTitle = first.RaceTitle,
                        CourseName = first.CourseName,
                        RaceType = first.RaceType,
                        Class = first.Class,
                        AgeRestriction = first.AgeRestriction,
                        Surface = first.Surface,
                        Going = first.Going,
                        DistanceYards = first.DistanceYards,
                        DistanceText = first.DistanceText,
                        RunnerCount = first.RunnerCount,
                        Runners = group.ToList()
                    };
                })
                .ToList();
        }

        private static SimulatorFilterRequest Normalize(
            SimulatorFilterRequest filter,
            BettingSimulationSnapshot snapshot)
        {
            var normalized = filter.Clone();
            normalized.SnapshotKey = snapshot.Summary.Key;
            if (normalized.BetSide == SimulatorBetSide.Both)
            {
                normalized.BetSide = SimulatorBetSide.Back;
            }

            normalized.FromDate = null;
            normalized.ToDate = null;
            normalized.Page = 1;
            normalized.PageSize = 100;
            if (normalized.StartingBankroll <= 0m)
            {
                normalized.StartingBankroll = DayReportRecommendationService.DefaultStartingBankroll;
            }

            normalized.RaceType = string.IsNullOrWhiteSpace(normalized.RaceType) ? "Any" : normalized.RaceType.Trim();
            normalized.Surface = string.IsNullOrWhiteSpace(normalized.Surface) ? "Any" : normalized.Surface.Trim();
            normalized.Going = string.IsNullOrWhiteSpace(normalized.Going) ? "Any" : normalized.Going.Trim();
            normalized.AgeRestriction = string.IsNullOrWhiteSpace(normalized.AgeRestriction)
                ? "Any"
                : normalized.AgeRestriction.Trim();
            normalized.PriceSlippagePercent = Math.Clamp(normalized.PriceSlippagePercent, 0m, 50m);
            normalized.MinProbabilitySpread = Math.Clamp(normalized.MinProbabilitySpread, 0m, 1m);
            normalized.ConfirmPercent = Math.Clamp(normalized.ConfirmPercent <= 0m ? 30m : normalized.ConfirmPercent, 10m, 50m);
            return normalized;
        }

        private static (DateTime? Start, DateTime? End) ResolveDateRange(
            BettingSimulationSnapshot snapshot,
            SimulatorFilterRequest filter)
        {
            var start = filter.FromDate?.Date
                ?? snapshot.Summary.FirstRaceDate?.Date
                ?? snapshot.Summary.ValidationStart.Date;
            var end = filter.ToDate?.Date
                ?? snapshot.Summary.LastRaceDate?.Date
                ?? snapshot.Summary.ValidationEnd.Date;
            return start > end ? (null, null) : (start, end);
        }

        private static int CompareTune(DayReportOptimizedFilter left, DayReportOptimizedFilter right)
        {
            int comparison = right.TuneEndingBankroll.CompareTo(left.TuneEndingBankroll);
            if (comparison != 0) return comparison;
            comparison = left.TuneMaxDrawdown.CompareTo(right.TuneMaxDrawdown);
            if (comparison != 0) return comparison;
            comparison = right.TuneBetCount.CompareTo(left.TuneBetCount);
            if (comparison != 0) return comparison;
            comparison = right.TuneRoi.CompareTo(left.TuneRoi);
            if (comparison != 0) return comparison;
            comparison = left.FilterRestrictionCount.CompareTo(right.FilterRestrictionCount);
            if (comparison != 0) return comparison;
            comparison = right.RacesPassedRaceFilter.CompareTo(left.RacesPassedRaceFilter);
            if (comparison != 0) return comparison;
            return string.Compare(left.Summary, right.Summary, StringComparison.Ordinal);
        }

        private static int CompareFinal(DayReportOptimizedFilter left, DayReportOptimizedFilter right)
        {
            int comparison = right.RobustScore.CompareTo(left.RobustScore);
            if (comparison != 0) return comparison;
            comparison = right.EndingBankroll.CompareTo(left.EndingBankroll);
            if (comparison != 0) return comparison;
            comparison = left.MaxDrawdownPercent.CompareTo(right.MaxDrawdownPercent);
            if (comparison != 0) return comparison;
            comparison = right.BetCount.CompareTo(left.BetCount);
            if (comparison != 0) return comparison;
            comparison = right.Roi.CompareTo(left.Roi);
            if (comparison != 0) return comparison;
            comparison = left.FilterRestrictionCount.CompareTo(right.FilterRestrictionCount);
            if (comparison != 0) return comparison;
            comparison = right.RacesPassedRaceFilter.CompareTo(left.RacesPassedRaceFilter);
            if (comparison != 0) return comparison;
            comparison = left.SmallSample.CompareTo(right.SmallSample);
            if (comparison != 0) return comparison;
            return string.Compare(left.Summary, right.Summary, StringComparison.Ordinal);
        }

        private static int CountRestrictions(SimulatorFilterRequest filter)
        {
            int count = 0;
            if (!IsAny(filter.RaceType)) count++;
            // When a specific going is selected, the inferred surface is
            // redundant (Standard means all-weather, everything else turf).
            if (!IsAny(filter.Surface) && IsAny(filter.Going)) count++;
            if (!IsAny(filter.Going)) count++;
            if (!IsAny(filter.AgeRestriction)) count++;
            if (filter.MinRunners.HasValue || filter.MaxRunners.HasValue) count++;
            if (filter.ClassMin.HasValue || filter.ClassMax.HasValue) count++;
            if (filter.MinDistanceYards.HasValue || filter.MaxDistanceYards.HasValue) count++;
            if (filter.Courses is { Count: > 0 } || !string.IsNullOrWhiteSpace(filter.CourseContains)) count++;
            if (filter.MinEdgePercent > 0m) count++;
            if (filter.MaxOdds.HasValue) count++;
            if (filter.MinOdds > 1.01m) count++;
            if (filter.MinProbabilitySpread > 0m) count++;
            if (filter.MinAiProbabilityPercent > 0m) count++;
            if (filter.MaxAiProbabilityPercent.HasValue) count++;
            return count;
        }

        private static string BuildExecutionKey(SimulatorFilterRequest filter)
        {
            return string.Join(";", new[]
            {
                ((int)filter.PriceSource).ToString(CultureInfo.InvariantCulture),
                ((int)filter.BetSide).ToString(CultureInfo.InvariantCulture),
                ((int)filter.SelectionStrategy).ToString(CultureInfo.InvariantCulture),
                filter.BetsPerRace.ToString(CultureInfo.InvariantCulture),
                ((int)filter.StakeMode).ToString(CultureInfo.InvariantCulture),
                filter.MaxKellyPercent.ToString(CultureInfo.InvariantCulture),
                filter.KellyMultiplier.ToString(CultureInfo.InvariantCulture),
                filter.FlatStake.ToString(CultureInfo.InvariantCulture),
                filter.BankrollPercent.ToString(CultureInfo.InvariantCulture),
                filter.MaxStakePercent.ToString(CultureInfo.InvariantCulture),
                filter.MaxStakeAmount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                filter.MinStake.ToString(CultureInfo.InvariantCulture),
                filter.MaxDailyStakePercent.ToString(CultureInfo.InvariantCulture),
                filter.MaxDailyLossPercent.ToString(CultureInfo.InvariantCulture),
                filter.CommissionPercent.ToString(CultureInfo.InvariantCulture),
                filter.PriceSlippagePercent.ToString(CultureInfo.InvariantCulture),
                filter.StartingBankroll.ToString(CultureInfo.InvariantCulture)
            });
        }

        public static string DescribeFilter(SimulatorFilterRequest filter)
        {
            var parts = new List<string>();
            if (filter.BetSide == SimulatorBetSide.Lay)
            {
                parts.Add("Lay");
            }

            if (!IsAny(filter.RaceType)) parts.Add(filter.RaceType!);
            if (!IsAny(filter.Surface)) parts.Add(filter.Surface!);
            if (!IsAny(filter.Going)) parts.Add(filter.Going!);
            if (!IsAny(filter.AgeRestriction)) parts.Add(filter.AgeRestriction!);
            if (filter.MinRunners.HasValue || filter.MaxRunners.HasValue)
            {
                parts.Add($"{filter.MinRunners?.ToString() ?? "0"}-{filter.MaxRunners?.ToString() ?? "∞"} runners");
            }

            if (filter.ClassMin.HasValue || filter.ClassMax.HasValue)
            {
                parts.Add($"class {filter.ClassMin?.ToString() ?? "any"}-{filter.ClassMax?.ToString() ?? "any"}");
            }

            if (filter.MinDistanceYards.HasValue || filter.MaxDistanceYards.HasValue)
            {
                parts.Add($"{filter.MinDistanceYards?.ToString() ?? "0"}-{filter.MaxDistanceYards?.ToString() ?? "∞"}y");
            }

            if (filter.Courses is { Count: > 0 })
            {
                parts.Add($"{filter.Courses.Count} course(s)");
            }

            if (!string.IsNullOrWhiteSpace(filter.CourseContains))
            {
                parts.Add($"course contains '{filter.CourseContains.Trim()}'");
            }

            parts.Add($"edge >= {filter.MinEdgePercent:0.##}%");
            parts.Add($"odds {filter.MinOdds:0.##}-{(filter.MaxOdds.HasValue ? filter.MaxOdds.Value.ToString("0.##", CultureInfo.InvariantCulture) : "∞")}");
            parts.Add($"spread >= {filter.MinProbabilitySpread:0.##}");
            parts.Add(filter.PriceSource.ToString());
            parts.Add(filter.SelectionStrategy.ToString());
            parts.Add(filter.StakeMode switch
            {
                SimulatorStakeMode.Kelly => $"Kelly {filter.MaxKellyPercent:0.##}% x{filter.KellyMultiplier:0.##}",
                SimulatorStakeMode.Flat => $"Flat {filter.FlatStake:0.##}",
                SimulatorStakeMode.BankrollPercent => $"{filter.BankrollPercent:0.##}% bankroll",
                _ => filter.StakeMode.ToString()
            });
            return string.Join(" | ", parts);
        }

        private static bool IsAny(string? value) =>
            string.IsNullOrWhiteSpace(value) ||
            string.Equals(value.Trim(), "Any", StringComparison.OrdinalIgnoreCase);
    }
}
