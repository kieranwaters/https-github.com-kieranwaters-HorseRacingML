using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Services
{
    /// <summary>
    /// A/B benchmark for the betting/risk suggestions. It reuses a cached
    /// simulator snapshot, augments each runner with ensemble-member
    /// disagreement computed from the matching artifact, fits uncertainty
    /// shrinkage/z-score rules on the tune window only, reports them frozen on
    /// confirm, and compares realistic execution assumptions (price source,
    /// commission, slippage, fractional Kelly, one vs several bets per race).
    /// Nothing is persisted or activated.
    /// </summary>
    public static class BettingAbBenchmark
    {
        public sealed class VariantSummary
        {
            public string Name { get; init; } = string.Empty;
            public string Preset { get; init; } = string.Empty;
            public decimal UncertaintyShrinkScale { get; init; }
            public decimal UncertaintyZScore { get; init; }
            public SimulatorPriceSource PriceSource { get; init; }
            public decimal CommissionPercent { get; init; }
            public decimal SlippagePercent { get; init; }
            public decimal KellyMultiplier { get; init; }
            public int BetsPerRace { get; init; }
            public int BetCount { get; init; }
            public int WinCount { get; init; }
            public decimal Staked { get; init; }
            public decimal Profit { get; init; }
            public decimal EndingBankroll { get; init; }
            public double Roi { get; init; }
            public decimal MaxDrawdown { get; init; }
            public decimal ProfitConfidenceLow { get; init; }
            public double RoiConfidenceLow { get; init; }
            public double ProbabilityOfProfit { get; init; }
            public double AverageEdge { get; init; }
            public decimal ExpectedProfit { get; init; }
            public double AverageClvPercent { get; init; }
            public int ClvBetCount { get; init; }
            public int DistinctBetDays { get; init; }
            public int DistinctCourses { get; init; }
        }

        public sealed class BreakdownDto
        {
            public string Group { get; init; } = string.Empty;
            public int Bets { get; init; }
            public decimal Staked { get; init; }
            public decimal Profit { get; init; }
            public double Roi { get; init; }
            public double StrikeRate { get; init; }
        }

        public sealed class VariantResult
        {
            public VariantSummary Tune { get; init; } = new();
            public VariantSummary Confirm { get; init; } = new();
        }

        public sealed class UncertaintyPreset
        {
            public string Name { get; init; } = string.Empty;
            public string Description { get; init; } = string.Empty;
            public List<VariantResult> Variants { get; init; } = new();
            public string SelectedTuneVariant { get; init; } = "Baseline";
            public VariantResult? Selected { get; init; }
            public VariantSummary? BaselineConfirm { get; init; }
        }

        public sealed class ExecutionPreset
        {
            public string Name { get; init; } = string.Empty;
            public List<SimulatorBetSummary> Variants { get; init; } = new();
            public VariantSummary? Baseline { get; init; }
            public List<BreakdownDto> ByRaceType { get; init; } = new();
            public List<BreakdownDto> BySurface { get; init; } = new();
        }

        public sealed class SimulatorBetSummary
        {
            public string Name { get; init; } = string.Empty;
            public VariantSummary Summary { get; init; } = new();
        }

        public sealed class Report
        {
            public string SnapshotKey { get; init; } = string.Empty;
            public string SnapshotSource { get; init; } = string.Empty;
            public string? ModelArtifact { get; init; }
            public string? PredictionsModelHash { get; init; }
            public int MemberCount { get; init; }
            public bool HasBetfairPrices { get; init; }
            public int Races { get; init; }
            public int Runners { get; init; }
            public DateTime TuneStart { get; init; }
            public DateTime TuneEnd { get; init; }
            public DateTime ConfirmStart { get; init; }
            public DateTime ConfirmEnd { get; init; }
            public int MatchedRunnersForUncertainty { get; init; }
            public int UnmatchedRunnersForUncertainty { get; init; }
            public double MeanMemberProbabilityStdDev { get; init; }
            public double MedianMemberProbabilityStdDev { get; init; }
            public string? UncertaintyStatus { get; init; }
            public string? UncertaintySource { get; init; }
            public List<UncertaintyPreset> UncertaintyPresets { get; init; } = new();
            public List<ExecutionPreset> ExecutionPresets { get; init; } = new();
            public Dictionary<string, double> FeatureMissingIndicatorRates { get; init; } = new();
            public double SnapshotRaceLogLoss { get; init; }
            public double SnapshotRunnerLogLoss { get; init; }
            public double SnapshotBrier { get; init; }
            public double SnapshotTop1Accuracy { get; init; }
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            BettingSimulationSnapshot snapshot,
            string? modelPath,
            decimal confirmPercent,
            bool includeUncertainty = true,
            IReadOnlyList<BettingSimulationSnapshot>? peerSnapshots = null,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
            log ??= Console.WriteLine;

            var races = snapshot.Races.Count > 0
                ? snapshot.Races
                : snapshot.Runners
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
            if (snapshot.Races.Count == 0)
            {
                snapshot.Races = races;
            }

            foreach (var race in races)
            {
                if (race.Runners is null) race.Runners = new List<SimulatorRunnerRow>();
            }

            var datedRaces = races.Where(race => race.RaceDate.HasValue).ToList();
            DateTime start = datedRaces.Count > 0
                ? datedRaces.Min(race => race.RaceDate!.Value).Date
                : snapshot.Summary.ValidationStart.Date;
            DateTime end = datedRaces.Count > 0
                ? datedRaces.Max(race => race.RaceDate!.Value).Date
                : snapshot.Summary.ValidationEnd.Date;
            int totalDays = Math.Max(1, (end - start).Days + 1);
            int tuneDays = Math.Clamp(
                (int)Math.Floor(totalDays * (1d - (double)confirmPercent / 100d)),
                1,
                Math.Max(1, totalDays - 1));
            DateTime tuneEnd = start.AddDays(tuneDays - 1);
            DateTime confirmStart = tuneEnd.AddDays(1);
            DateTime confirmEnd = end;
            bool hasConfirm = confirmStart <= confirmEnd && tuneDays < totalDays;

            log(
                $"[bet-ab] snapshot {snapshot.Summary.Key}: {races.Count} races, {races.Sum(r => r.Runners.Count)} runners, " +
                $"window {start:yyyy-MM-dd}..{end:yyyy-MM-dd}, tune {start:yyyy-MM-dd}..{tuneEnd:yyyy-MM-dd}, " +
                $"confirm {(hasConfirm ? $"{confirmStart:yyyy-MM-dd}..{confirmEnd:yyyy-MM-dd}" : "n/a")}");

            (int MemberCount, int Matched, int Unmatched, double MeanStdDev, double MedianStdDev, string? Status, Dictionary<string, double> MissingRates, string Source) uncertainty = includeUncertainty
                ? AugmentUncertainty(
                    configuration,
                    repository,
                    trainer,
                    snapshot,
                    races,
                    modelPath,
                    peerSnapshots,
                    log)
                : (
                    0,
                    0,
                    0,
                    0d,
                    0d,
                    "skipped by request",
                    new Dictionary<string, double>(),
                    "skipped");
            var (memberCount, matched, unmatched, meanSd, medianSd, status, featureMissingRates, uncertaintySource) = uncertainty;

            var baseFilter = DayReportRecommendationService.CreateRequestedFilter(
                Math.Max(1m, BettingOptions.Bind(configuration).Bankroll),
                BettingOptions.Bind(configuration));
            baseFilter.ConfirmPercent = 0m;
            baseFilter.Page = 1;
            baseFilter.PageSize = 100;
            baseFilter.BootstrapSamples = 500;
            baseFilter.FromDate = null;
            baseFilter.ToDate = null;

            var broad = baseFilter.Clone();
            broad.Surface = "Any";
            broad.RaceType = "Any";
            broad.MinRunners = null;
            broad.MaxRunners = null;
            broad.MinDistanceYards = null;
            broad.MaxDistanceYards = null;
            broad.MinOdds = 1.01m;
            broad.MaxOdds = null;
            broad.MinEdgePercent = 0.01m;
            broad.MaxEdgePercent = null;
            broad.MinAiProbabilityPercent = 0m;
            broad.MaxAiProbabilityPercent = null;
            broad.MinProbabilitySpread = 0.01m;
            broad.MaxStakePercent = 100m;
            broad.MaxDailyStakePercent = 100m;
            broad.MaxDailyLossPercent = 100m;

            var presetFilters = new List<(string Name, string Description, SimulatorFilterRequest Filter)>
            {
                ("DeployedDayReport", "Day Report default: Allweather 800-1700y, <=16 runners, edge>=10%, odds 1.01-9.99, quarter Kelly, 2% commission, BSP (SP fallback)", baseFilter),
                ("BroadAllPriced", "All priced races, edge>=0.01%, quarter Kelly, 2% commission, BSP (SP fallback)", broad)
            };

            var report = new Report
            {
                SnapshotKey = snapshot.Summary.Key,
                SnapshotSource = snapshot.Summary.Source,
                ModelArtifact = snapshot.Summary.ModelArtifact,
                PredictionsModelHash = snapshot.Summary.PredictionsModelHash,
                MemberCount = memberCount,
                HasBetfairPrices = snapshot.Summary.HasBetfairPrices,
                Races = races.Count,
                Runners = races.Sum(r => r.Runners.Count),
                TuneStart = start,
                TuneEnd = tuneEnd,
                ConfirmStart = confirmStart,
                ConfirmEnd = confirmEnd,
                MatchedRunnersForUncertainty = matched,
                UnmatchedRunnersForUncertainty = unmatched,
                MeanMemberProbabilityStdDev = meanSd,
                MedianMemberProbabilityStdDev = medianSd,
                UncertaintyStatus = status,
                UncertaintySource = uncertaintySource,
                FeatureMissingIndicatorRates = featureMissingRates,
                SnapshotRaceLogLoss = double.NaN
            };

            var snapshotMetrics = EvaluateSnapshot(snapshot, races);
            report = new Report
            {
                SnapshotKey = report.SnapshotKey,
                SnapshotSource = report.SnapshotSource,
                ModelArtifact = report.ModelArtifact,
                PredictionsModelHash = report.PredictionsModelHash,
                MemberCount = report.MemberCount,
                HasBetfairPrices = report.HasBetfairPrices,
                Races = report.Races,
                Runners = report.Runners,
                TuneStart = report.TuneStart,
                TuneEnd = report.TuneEnd,
                ConfirmStart = report.ConfirmStart,
                ConfirmEnd = report.ConfirmEnd,
                MatchedRunnersForUncertainty = report.MatchedRunnersForUncertainty,
                UnmatchedRunnersForUncertainty = report.UnmatchedRunnersForUncertainty,
                MeanMemberProbabilityStdDev = report.MeanMemberProbabilityStdDev,
                MedianMemberProbabilityStdDev = report.MedianMemberProbabilityStdDev,
                UncertaintyStatus = report.UncertaintyStatus,
                UncertaintySource = report.UncertaintySource,
                FeatureMissingIndicatorRates = report.FeatureMissingIndicatorRates,
                SnapshotRaceLogLoss = snapshotMetrics.RaceLogLoss,
                SnapshotRunnerLogLoss = snapshotMetrics.RunnerLogLoss,
                SnapshotBrier = snapshotMetrics.Brier,
                SnapshotTop1Accuracy = snapshotMetrics.Top1Accuracy
            };

            var uncertaintyPresets = new List<UncertaintyPreset>();
            if (meanSd > 0d && includeUncertainty)
            {
                var grid = new (string Name, decimal Shrink, decimal Z)[]
                {
                    ("Baseline", 0m, 0m),
                    ("Shrink0.5", 0.5m, 0m),
                    ("Shrink1.0", 1.0m, 0m),
                    ("Z0.5", 0m, 0.5m),
                    ("Z1.0", 0m, 1.0m),
                    ("Shrink0.5_Z0.5", 0.5m, 0.5m),
                    ("Shrink1.0_Z0.5", 1.0m, 0.5m),
                    ("Shrink1.0_Z1.0", 1.0m, 1.0m)
                };
                foreach (var preset in presetFilters)
                {
                    var variants = new List<VariantResult>();
                    foreach (var (name, shrink, z) in grid)
                    {
                        var tuneFilter = ApplyRange(preset.Filter, start, tuneEnd, shrink, z);
                        var tuneResult = BettingSimulationEngine.Simulate(snapshot, tuneFilter);
                        var tuneSummary = Summarize(
                            name,
                            preset.Name,
                            shrink,
                            z,
                            tuneFilter,
                            tuneResult);
                        VariantSummary confirmSummary;
                        if (hasConfirm)
                        {
                            var confirmFilter = ApplyRange(preset.Filter, confirmStart, confirmEnd, shrink, z);
                            var confirmResult = BettingSimulationEngine.Simulate(snapshot, confirmFilter);
                            confirmSummary = Summarize(
                                name,
                                preset.Name,
                                shrink,
                                z,
                                confirmFilter,
                                confirmResult);
                        }
                        else
                        {
                            confirmSummary = new VariantSummary
                            {
                                Name = name,
                                Preset = preset.Name,
                                UncertaintyShrinkScale = shrink,
                                UncertaintyZScore = z
                            };
                        }

                        variants.Add(new VariantResult
                        {
                            Tune = tuneSummary,
                            Confirm = confirmSummary
                        });
                    }

                    var tuneBaseline = variants.FirstOrDefault(variant => variant.Tune.Name == "Baseline");
                    var selectionPool = variants
                        .Where(variant =>
                            (variant.Tune.UncertaintyShrinkScale > 0m || variant.Tune.UncertaintyZScore > 0m) &&
                            variant.Tune.BetCount >= 10 &&
                            (tuneBaseline is null || variant.Tune.Profit > tuneBaseline.Tune.Profit))
                        .OrderByDescending(variant => variant.Tune.Profit)
                        .ToList();
                    var selected = selectionPool.FirstOrDefault() ?? tuneBaseline ?? variants[0];
                    var uncertaintyPreset = new UncertaintyPreset
                    {
                        Name = preset.Name,
                        Description = preset.Description,
                        Variants = variants,
                        SelectedTuneVariant = selected.Tune.Name,
                        Selected = selected,
                        BaselineConfirm = tuneBaseline?.Confirm
                    };
                    uncertaintyPresets.Add(uncertaintyPreset);
                    log(
                        $"[bet-ab] uncertainty {preset.Name}: baseline tune bets {tuneBaseline?.Tune.BetCount}, " +
                        $"P/L {tuneBaseline?.Tune.Profit:F2}, confirm P/L {tuneBaseline?.Confirm.Profit:F2}; " +
                        $"selected {selected.Tune.Name} tune P/L {selected.Tune.Profit:F2} bets {selected.Tune.BetCount}, " +
                        $"frozen confirm P/L {selected.Confirm.Profit:F2} bets {selected.Confirm.BetCount} " +
                        $"ROI {selected.Confirm.Roi:P2}");
                }
            }
            else
            {
                log($"[bet-ab] member disagreement unavailable ({status}); skipping uncertainty variants.");
            }

            var executionPresets = new List<ExecutionPreset>();
            foreach (var preset in presetFilters)
            {
                var executionVariants = new List<SimulatorBetSummary>();
                VariantSummary? baselineSummary = null;
                List<BreakdownDto> byRaceType = new();
                List<BreakdownDto> bySurface = new();
                var specs = new (string Name, SimulatorPriceSource Source, decimal Commission, decimal Slippage, decimal Kelly, int BetsPerRace)[]
                {
                    ("Baseline", preset.Filter.PriceSource, preset.Filter.CommissionPercent, preset.Filter.PriceSlippagePercent, preset.Filter.KellyMultiplier, preset.Filter.BetsPerRace),
                    ("StartingPrice", SimulatorPriceSource.StartingPrice, preset.Filter.CommissionPercent, preset.Filter.PriceSlippagePercent, preset.Filter.KellyMultiplier, 1),
                    ("BetfairSp", SimulatorPriceSource.BetfairSp, preset.Filter.CommissionPercent, preset.Filter.PriceSlippagePercent, preset.Filter.KellyMultiplier, 1),
                    ("LastTraded", SimulatorPriceSource.LastTraded, preset.Filter.CommissionPercent, preset.Filter.PriceSlippagePercent, preset.Filter.KellyMultiplier, 1),
                    ("BestAvailable", SimulatorPriceSource.BestAvailable, preset.Filter.CommissionPercent, preset.Filter.PriceSlippagePercent, preset.Filter.KellyMultiplier, 1),
                    ("BetfairSpSlippage2", SimulatorPriceSource.BetfairSp, preset.Filter.CommissionPercent, 2m, preset.Filter.KellyMultiplier, 1),
                    ("BetfairSpSlippage5", SimulatorPriceSource.BetfairSp, preset.Filter.CommissionPercent, 5m, preset.Filter.KellyMultiplier, 1),
                    ("Commission5", SimulatorPriceSource.BetfairSp, 5m, preset.Filter.PriceSlippagePercent, preset.Filter.KellyMultiplier, 1),
                    ("FullKelly", SimulatorPriceSource.BetfairSp, preset.Filter.CommissionPercent, preset.Filter.PriceSlippagePercent, 1m, 1),
                    ("ThreeBetsPerRace", SimulatorPriceSource.BetfairSp, preset.Filter.CommissionPercent, preset.Filter.PriceSlippagePercent, preset.Filter.KellyMultiplier, 3)
                };
                foreach (var spec in specs)
                {
                    var filter = preset.Filter.Clone();
                    filter.FromDate = start;
                    filter.ToDate = end;
                    filter.ConfirmPercent = 0m;
                    filter.BootstrapSamples = 500;
                    filter.UncertaintyShrinkScale = 0m;
                    filter.UncertaintyZScore = 0m;
                    filter.PriceSource = spec.Source;
                    filter.CommissionPercent = spec.Commission;
                    filter.PriceSlippagePercent = spec.Slippage;
                    filter.KellyMultiplier = spec.Kelly;
                    filter.BetsPerRace = Math.Clamp(spec.BetsPerRace, 1, 10);
                    var result = BettingSimulationEngine.Simulate(snapshot, filter);
                    var summary = Summarize(
                        spec.Name,
                        preset.Name,
                        0m,
                        0m,
                        filter,
                        result);
                    executionVariants.Add(new SimulatorBetSummary
                    {
                        Name = spec.Name,
                        Summary = summary
                    });
                    if (spec.Name == "Baseline")
                    {
                        baselineSummary = summary;
                        byRaceType = result.ByRaceType
                            .Select(row => new BreakdownDto
                            {
                                Group = row.Group,
                                Bets = row.Bets,
                                Staked = row.Staked,
                                Profit = row.Profit,
                                Roi = (double)row.Roi,
                                StrikeRate = row.StrikeRate
                            })
                            .ToList();
                        bySurface = result.BySurface
                            .Select(row => new BreakdownDto
                            {
                                Group = row.Group,
                                Bets = row.Bets,
                                Staked = row.Staked,
                                Profit = row.Profit,
                                Roi = (double)row.Roi,
                                StrikeRate = row.StrikeRate
                            })
                            .ToList();
                    }
                }

                executionPresets.Add(new ExecutionPreset
                {
                    Name = preset.Name,
                    Variants = executionVariants,
                    Baseline = baselineSummary,
                    ByRaceType = byRaceType,
                    BySurface = bySurface
                });
                log(
                    $"[bet-ab] execution {preset.Name}: baseline bets {baselineSummary?.BetCount}, " +
                    $"P/L {baselineSummary?.Profit:F2}, ROI {baselineSummary?.Roi:P2}");
            }

            return new Report
            {
                SnapshotKey = report.SnapshotKey,
                SnapshotSource = report.SnapshotSource,
                ModelArtifact = report.ModelArtifact,
                PredictionsModelHash = report.PredictionsModelHash,
                MemberCount = report.MemberCount,
                HasBetfairPrices = report.HasBetfairPrices,
                Races = report.Races,
                Runners = report.Runners,
                TuneStart = report.TuneStart,
                TuneEnd = report.TuneEnd,
                ConfirmStart = report.ConfirmStart,
                ConfirmEnd = report.ConfirmEnd,
                MatchedRunnersForUncertainty = report.MatchedRunnersForUncertainty,
                UnmatchedRunnersForUncertainty = report.UnmatchedRunnersForUncertainty,
                MeanMemberProbabilityStdDev = report.MeanMemberProbabilityStdDev,
                MedianMemberProbabilityStdDev = report.MedianMemberProbabilityStdDev,
                UncertaintyStatus = report.UncertaintyStatus,
                UncertaintySource = report.UncertaintySource,
                FeatureMissingIndicatorRates = report.FeatureMissingIndicatorRates,
                SnapshotRaceLogLoss = report.SnapshotRaceLogLoss,
                SnapshotRunnerLogLoss = report.SnapshotRunnerLogLoss,
                SnapshotBrier = report.SnapshotBrier,
                SnapshotTop1Accuracy = report.SnapshotTop1Accuracy,
                UncertaintyPresets = uncertaintyPresets,
                ExecutionPresets = executionPresets
            };
        }

        private static (
            int MemberCount,
            int Matched,
            int Unmatched,
            double MeanStdDev,
            double MedianStdDev,
            string? Status,
            Dictionary<string, double> MissingRates,
            string Source) AugmentUncertainty(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            BettingSimulationSnapshot snapshot,
            IReadOnlyList<SimulatorRace> races,
            string? modelPath,
            IReadOnlyList<BettingSimulationSnapshot>? peerSnapshots,
            Action<string> log)
        {
            var missingRates = new Dictionary<string, double>();
            if (peerSnapshots is { Count: > 0 })
            {
                return AugmentFromPeerSnapshots(snapshot, races, peerSnapshots, log);
            }

            string? resolvedPath = ResolveArtifactPath(configuration, snapshot, modelPath);
            if (string.IsNullOrWhiteSpace(resolvedPath) || !System.IO.File.Exists(resolvedPath))
            {
                return (0, 0, 0, 0d, 0d, $"matching artifact not found for snapshot predictions ({snapshot.Summary.PredictionsModelHash})", missingRates, "artifact-encoding");
            }

            var runtime = TrainedModelRuntime.TryLoad(resolvedPath, out var status);
            if (runtime is null)
            {
                return (0, 0, 0, 0d, 0d, $"artifact could not be loaded: {status}", missingRates, "artifact-encoding");
            }

            if (runtime.MemberCount < 2)
            {
                return (
                    runtime.MemberCount,
                    0,
                    0,
                    0d,
                    0d,
                    "artifact is not a multi-member ensemble; no disagreement available",
                    missingRates,
                    "artifact-encoding");
            }

            log($"[bet-ab] scoring {races.Count} validation races with {runtime.MemberCount} members from {System.IO.Path.GetFileName(resolvedPath)} for disagreement...");
            var raceIds = new HashSet<int>(races.Select(race => race.RaceId));
            var encoded = trainer.LoadEncodedTrainingDataset(
                includeRaceIds: raceIds,
                includeIdentifiers: true,
                minimumRaceDate: null,
                requireMarketPrice: false,
                metadataOverride: runtime.Model.Metadata);
            if (encoded.Races.Count == 0)
            {
                return (runtime.MemberCount, 0, 0, 0d, 0d, "encoding validation races returned no rows", missingRates, "artifact-encoding");
            }

            // Feature drift baseline: average missing-indicator values for
            // keys that carry an explicit Missing flag.
            var missingFeatureIndices = new List<(string Key, int Offset, int Dimension)>();
            int offset = 0;
            foreach (var key in encoded.FeatureKeys)
            {
                int dim = encoded.FeatureDimensions.TryGetValue(key, out var dimension) ? dimension : 0;
                if (key.EndsWith("Missing", StringComparison.OrdinalIgnoreCase) ||
                    key.EndsWith("MissingFlag", StringComparison.OrdinalIgnoreCase))
                {
                    missingFeatureIndices.Add((key, offset, dim));
                }
                offset += dim;
            }
            if (missingFeatureIndices.Count > 0)
            {
                var sums = new double[missingFeatureIndices.Count];
                long rows = 0;
                foreach (var race in encoded.Races)
                {
                    foreach (var runner in race.Runners)
                    {
                        rows++;
                        for (int m = 0; m < missingFeatureIndices.Count; m++)
                        {
                            var item = missingFeatureIndices[m];
                            if (item.Offset >= 0 && item.Offset < runner.Features.Length)
                            {
                                sums[m] += runner.Features[item.Offset];
                            }
                        }
                    }
                }
                if (rows > 0)
                {
                    for (int m = 0; m < missingFeatureIndices.Count; m++)
                    {
                        missingRates[missingFeatureIndices[m].Key] = sums[m] / rows;
                    }
                }
            }

            var rowsByRace = races.ToDictionary(
                race => race.RaceId,
                race => race.Runners);
            var usedRowIndices = new Dictionary<int, HashSet<int>>();
            var stdDevs = new List<double>();
            int matched = 0;
            int unmatched = 0;

            static string NormalizeName(string? name) =>
                string.IsNullOrWhiteSpace(name)
                    ? string.Empty
                    : new string(name.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

            foreach (var encodedRace in encoded.Races)
            {
                if (!rowsByRace.TryGetValue(encodedRace.RaceId, out var targetRows) ||
                    targetRows.Count == 0 ||
                    encodedRace.Runners.Count == 0)
                {
                    unmatched += encodedRace.Runners.Count;
                    continue;
                }

                if (!runtime.TryPredictEncodedRaceMembers(encodedRace.Runners, out var memberProbabilities) ||
                    memberProbabilities.Length < 2)
                {
                    unmatched += encodedRace.Runners.Count;
                    continue;
                }

                double marketSum = encodedRace.Runners
                    .Select(runner => runner.MarketProbability > 0d && double.IsFinite(runner.MarketProbability)
                        ? (double)runner.MarketProbability
                        : 0d)
                    .Sum();
                var used = usedRowIndices.TryGetValue(encodedRace.RaceId, out var existing)
                    ? existing
                    : (usedRowIndices[encodedRace.RaceId] = new HashSet<int>());

                int runnerCount = encodedRace.Runners.Count;
                for (int i = 0; i < runnerCount; i++)
                {
                    var runner = encodedRace.Runners[i];
                    string key = NormalizeName(runner.HorseName) + "|" +
                                 (runner.FinishPosition?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
                    int matchIndex = -1;
                    for (int r = 0; r < targetRows.Count; r++)
                    {
                        if (used.Contains(r)) continue;
                        var row = targetRows[r];
                        string rowKey = NormalizeName(row.HorseName) + "|" +
                                        (row.FinishPosition?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
                        if (string.Equals(rowKey, key, StringComparison.Ordinal))
                        {
                            matchIndex = r;
                            break;
                        }
                    }
                    if (matchIndex < 0 && targetRows.Count == runnerCount && !used.Contains(i))
                    {
                        matchIndex = i;
                    }

                    if (matchIndex < 0)
                    {
                        unmatched++;
                        continue;
                    }

                    used.Add(matchIndex);
                    var target = targetRows[matchIndex];
                    double mean = 0d;
                    int memberCount = 0;
                    for (int m = 0; m < memberProbabilities.Length; m++)
                    {
                        var memberRace = memberProbabilities[m];
                        if (memberRace.Length != runnerCount) continue;
                        double probability = memberRace[i];
                        if (double.IsFinite(probability) && probability >= 0d)
                        {
                            mean += probability;
                            memberCount++;
                        }
                    }
                    if (memberCount == 0)
                    {
                        unmatched++;
                        continue;
                    }
                    mean /= memberCount;
                    double variance = 0d;
                    for (int m = 0; m < memberProbabilities.Length; m++)
                    {
                        var memberRace = memberProbabilities[m];
                        if (memberRace.Length != runnerCount) continue;
                        double probability = memberRace[i];
                        if (double.IsFinite(probability) && probability >= 0d)
                        {
                            variance += (probability - mean) * (probability - mean);
                        }
                    }
                    double stdDev = Math.Sqrt(Math.Max(0d, variance / memberCount));
                    target.MemberProbabilityStdDev = stdDev;
                    if (marketSum > double.Epsilon &&
                        runner.MarketProbability > 0d &&
                        double.IsFinite(runner.MarketProbability))
                    {
                        target.MarketProbability = (double)runner.MarketProbability / marketSum;
                    }
                    stdDevs.Add(stdDev);
                    matched++;
                }
            }

            double meanSd = stdDevs.Count > 0 ? stdDevs.Average() : 0d;
            double medianSd = 0d;
            if (stdDevs.Count > 0)
            {
                var sorted = stdDevs.OrderBy(value => value).ToList();
                medianSd = sorted[sorted.Count / 2];
            }
            log(
                $"[bet-ab] disagreement matched {matched}/{matched + unmatched} runners, " +
                $"mean std-dev {meanSd:F5}, median {medianSd:F5}");
            return (
                runtime.MemberCount,
                matched,
                unmatched,
                meanSd,
                medianSd,
                matched > 0 ? null : "no snapshot runners matched the encoded artifact rows",
                missingRates,
                "artifact-encoding");
        }

        private static (
            int MemberCount,
            int Matched,
            int Unmatched,
            double MeanStdDev,
            double MedianStdDev,
            string? Status,
            Dictionary<string, double> MissingRates,
            string Source) AugmentFromPeerSnapshots(
            BettingSimulationSnapshot snapshot,
            IReadOnlyList<SimulatorRace> races,
            IReadOnlyList<BettingSimulationSnapshot> peerSnapshots,
            Action<string> log)
        {
            static string NormalizeName(string? name) =>
                string.IsNullOrWhiteSpace(name)
                    ? string.Empty
                    : new string(name.Trim().ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

            var peers = new List<Dictionary<int, Dictionary<string, double>>>();
            foreach (var peer in peerSnapshots)
            {
                if (peer is null) continue;
                var peerRaces = peer.Races.Count > 0
                    ? peer.Races
                    : peer.Runners.GroupBy(row => row.RaceId).Select(group => new SimulatorRace
                    {
                        RaceId = group.Key,
                        Runners = group.ToList()
                    }).ToList();
                var map = new Dictionary<int, Dictionary<string, double>>();
                foreach (var race in peerRaces)
                {
                    var runners = new Dictionary<string, double>(StringComparer.Ordinal);
                    foreach (var row in race.Runners)
                    {
                        string key = NormalizeName(row.HorseName);
                        if (key.Length == 0 || runners.ContainsKey(key)) continue;
                        if (double.IsFinite(row.Probability) && row.Probability > 0d)
                        {
                            runners[key] = row.Probability;
                        }
                    }
                    if (runners.Count > 0)
                    {
                        map[race.RaceId] = runners;
                    }
                }
                peers.Add(map);
            }

            var stdDevs = new List<double>();
            int matched = 0;
            int unmatched = 0;
            foreach (var race in races)
            {
                foreach (var row in race.Runners)
                {
                    string key = NormalizeName(row.HorseName);
                    var values = new List<double>();
                    if (double.IsFinite(row.Probability) && row.Probability > 0d)
                    {
                        values.Add(row.Probability);
                    }
                    foreach (var peer in peers)
                    {
                        if (key.Length > 0 &&
                            peer.TryGetValue(race.RaceId, out var runnerMap) &&
                            runnerMap.TryGetValue(key, out var peerProbability) &&
                            double.IsFinite(peerProbability) &&
                            peerProbability > 0d)
                        {
                            values.Add(peerProbability);
                        }
                    }

                    if (values.Count < 2)
                    {
                        row.MemberProbabilityStdDev = 0d;
                        unmatched++;
                        continue;
                    }

                    double mean = values.Average();
                    double variance = values.Sum(value => (value - mean) * (value - mean)) / values.Count;
                    double stdDev = Math.Sqrt(Math.Max(0d, variance));
                    row.MemberProbabilityStdDev = stdDev;
                    stdDevs.Add(stdDev);
                    matched++;
                }
            }

            double meanSd = stdDevs.Count > 0 ? stdDevs.Average() : 0d;
            double medianSd = 0d;
            if (stdDevs.Count > 0)
            {
                var sorted = stdDevs.OrderBy(value => value).ToList();
                medianSd = sorted[sorted.Count / 2];
            }
            string source = "cross-snapshot peer disagreement (" + peerSnapshots.Count + " peer snapshot(s))";
            log(
                $"[bet-ab] {source}: matched {matched}/{matched + unmatched} runners, " +
                $"mean std-dev {meanSd:F5}, median {medianSd:F5}");
            return (
                peerSnapshots.Count + 1,
                matched,
                unmatched,
                meanSd,
                medianSd,
                matched > 0 ? null : "no peer snapshot runners matched",
                new Dictionary<string, double>(),
                source);
        }

        private static string? ResolveArtifactPath(
            IConfiguration configuration,
            BettingSimulationSnapshot snapshot,
            string? explicitPath)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath) && System.IO.File.Exists(explicitPath))
            {
                return explicitPath;
            }

            var directory = ModelArtifactStore.ResolveDirectory(
                configuration.GetValue<string>("Training:ModelDirectory"));
            var summaryFile = snapshot.Summary.ModelArtifact;
            if (!string.IsNullOrWhiteSpace(summaryFile))
            {
                var candidate = System.IO.Path.IsPathRooted(summaryFile)
                    ? summaryFile
                    : System.IO.Path.Combine(directory, summaryFile);
                if (System.IO.File.Exists(candidate))
                {
                    return candidate;
                }
            }

            var hash = snapshot.Summary.PredictionsModelHash ?? snapshot.Summary.ModelHash;
            if (!string.IsNullOrWhiteSpace(hash) && hash.Length >= 12)
            {
                string shortHash = hash[..12];
                try
                {
                    var match = System.IO.Directory
                        .GetFiles(directory, $"*{shortHash}*.json")
                        .OrderByDescending(System.IO.File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(match))
                    {
                        return match;
                    }
                }
                catch
                {
                    // Missing directory is handled by returning null below.
                }
            }

            return null;
        }

        private static SimulatorFilterRequest ApplyRange(
            SimulatorFilterRequest source,
            DateTime from,
            DateTime to,
            decimal shrink,
            decimal z)
        {
            var filter = source.Clone();
            filter.FromDate = from;
            filter.ToDate = to;
            filter.ConfirmPercent = 0m;
            filter.UncertaintyShrinkScale = shrink;
            filter.UncertaintyZScore = z;
            filter.BootstrapSamples = 500;
            return filter;
        }

        private static VariantSummary Summarize(
            string name,
            string preset,
            decimal shrink,
            decimal z,
            SimulatorFilterRequest filter,
            BettingSimulationResult result)
        {
            var clvBets = result.Bets.Where(bet => bet.BetfairSp is > 1m).ToList();
            return new VariantSummary
            {
                Name = name,
                Preset = preset,
                UncertaintyShrinkScale = shrink,
                UncertaintyZScore = z,
                PriceSource = filter.PriceSource,
                CommissionPercent = filter.CommissionPercent,
                SlippagePercent = filter.PriceSlippagePercent,
                KellyMultiplier = filter.KellyMultiplier,
                BetsPerRace = filter.BetsPerRace,
                BetCount = result.BetCount,
                WinCount = result.WinCount,
                Staked = result.TotalStaked,
                Profit = result.Profit,
                EndingBankroll = result.EndingBankroll,
                Roi = (double)result.Roi,
                MaxDrawdown = result.MaxDrawdown,
                ProfitConfidenceLow = result.ProfitConfidenceLow,
                RoiConfidenceLow = result.RoiConfidenceLow,
                ProbabilityOfProfit = result.ProbabilityOfProfit,
                AverageEdge = result.AverageEdge,
                ExpectedProfit = result.ExpectedProfit,
                AverageClvPercent = clvBets.Count > 0 ? clvBets.Average(bet => bet.ClvPercent) : 0d,
                ClvBetCount = clvBets.Count,
                DistinctBetDays = result.DistinctBetDays,
                DistinctCourses = result.DistinctCourses
            };
        }

        private static RaceEvaluationMetrics EvaluateSnapshot(
            BettingSimulationSnapshot snapshot,
            IReadOnlyList<SimulatorRace> races)
        {
            var raceIds = new List<int>();
            var predictions = new List<float>();
            var labels = new List<float>();
            foreach (var race in races)
            {
                double sum = 0d;
                foreach (var runner in race.Runners)
                {
                    double probability = double.IsFinite(runner.Probability) && runner.Probability > 0d
                        ? runner.Probability
                        : 0d;
                    sum += probability;
                }
                foreach (var runner in race.Runners)
                {
                    raceIds.Add(race.RaceId);
                    predictions.Add((float)(sum > double.Epsilon
                        ? Math.Max(0d, runner.Probability) / sum
                        : 1d / Math.Max(1, race.Runners.Count)));
                    labels.Add(runner.Won ? 1f : 0f);
                }
            }
            return RaceMetrics.Compute(raceIds, predictions, labels);
        }
    }
}
