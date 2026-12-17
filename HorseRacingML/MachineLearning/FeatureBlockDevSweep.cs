using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Dev-only feature-block ablation against the active feature schema.
    /// The dataset is encoded once with the active blocks plus the blocks under
    /// test; the baseline keeps only the blocks active in the reference
    /// parameter and each candidate adds one block. No test retraining and no
    /// artifact persistence.
    ///
    /// Multi-seed runs train every candidate once per seed so the report can
    /// pair each candidate with the baseline from the same seed. A
    /// <c>--drop-features</c> list trains a reduced schema, and a permutation
    /// screen scores the trained baseline after shuffling individual dev
    /// feature values without retraining.
    /// </summary>
    public static class FeatureBlockDevSweep
    {
        public sealed class CandidateReport
        {
            public string Block { get; init; } = string.Empty;
            public int Seed { get; set; }
            public List<string> DroppedFeatures { get; init; } = new();
            public int FeatureKeyCount { get; init; }
            public int FeatureCount { get; init; }
            public double DevRaceLogLoss { get; init; }
            public double DevTop1Accuracy { get; init; }
            public double DevTop3Accuracy { get; init; }
            public double DevRunnerLogLoss { get; init; }
            public double DevBrier { get; init; }
            public double FullFieldRunnerLogLoss { get; init; }
            public double FullFieldBrier { get; init; }
            public int ForeignFormRaceCount { get; init; }
            public double ForeignFormRaceLogLoss { get; init; }
            public double ForeignFormTop1Accuracy { get; init; }
            public double ForeignFormTop3Accuracy { get; init; }
            public int SparseHistoryRaceCount { get; init; }
            public double SparseHistoryRaceLogLoss { get; init; }
            public double SparseHistoryTop1Accuracy { get; init; }
            public double SparseHistoryTop3Accuracy { get; init; }
            public int ForeignOrSparseRaceCount { get; init; }
            public double ForeignOrSparseRaceLogLoss { get; init; }
            public double ForeignOrSparseTop1Accuracy { get; init; }
            public double ForeignOrSparseTop3Accuracy { get; init; }
            public int? BestEpoch { get; init; }
            public double Temperature { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
        }

        public sealed class PermutationReport
        {
            public int Seed { get; init; }
            public int Rank { get; set; }
            public string Feature { get; init; } = string.Empty;
            public int Dimension { get; init; }
            public double BaselineRaceLogLoss { get; init; }
            public double PermutedRaceLogLoss { get; init; }
            /// <summary>
            /// Permuted minus baseline dev race log loss. Positive values mean
            /// shuffling the feature made the model worse, so the feature was
            /// carrying information. Negative values are dev noise.
            /// </summary>
            public double DeltaRaceLogLoss { get; init; }
            public double BaselineTop1Accuracy { get; init; }
            public double PermutedTop1Accuracy { get; init; }
            public double BaselineTop3Accuracy { get; init; }
            public double PermutedTop3Accuracy { get; init; }
            public double BaselineRunnerLogLoss { get; init; }
            public double PermutedRunnerLogLoss { get; init; }
            public double BaselineBrier { get; init; }
            public double PermutedBrier { get; init; }
            public int RaceCount { get; init; }
            public int RunnerCount { get; init; }
        }

        public sealed class SeedDelta
        {
            public int Seed { get; init; }
            public double CandidateRaceLogLoss { get; init; }
            public double BaselineRaceLogLoss { get; init; }
            public double DeltaRaceLogLoss { get; init; }
            public double CandidateTop1Accuracy { get; init; }
            public double BaselineTop1Accuracy { get; init; }
        }

        public sealed class AggregateReport
        {
            public string Candidate { get; init; } = string.Empty;
            public int SeedCount { get; init; }
            public List<int> Seeds { get; init; } = new();
            public List<SeedDelta> SeedDeltas { get; init; } = new();
            public double BaselineMeanRaceLogLoss { get; init; }
            public double CandidateMeanRaceLogLoss { get; init; }
            public double PairedDeltaMean { get; init; }
            public double PairedDeltaStdDev { get; init; }
            public double PairedDeltaStdErr { get; init; }
            public double? PairedDeltaTStat { get; init; }
            public double PairedDeltaMin { get; init; }
            public double PairedDeltaMax { get; init; }
            public double MeanTop1Accuracy { get; init; }
            public double MeanTop3Accuracy { get; init; }
        }

        public sealed class Report
        {
            public DateTime DevStart { get; init; }
            public DateTime DevEnd { get; init; }
            public int TrainRaces { get; init; }
            public int DevRaces { get; init; }
            public int TrainRows { get; init; }
            public int DevRows { get; init; }
            public string ActiveBlocks { get; init; } = string.Empty;
            // "Add" trains the active schema plus one block per candidate;
            // "Remove" trains the active schema minus one block per candidate.
            public string Mode { get; init; } = "Add";
            public int? Seed { get; init; }
            public List<int> Seeds { get; init; } = new();
            public string? DropFeatures { get; init; }
            public string? BaselineDropFeatures { get; init; }
            public List<CandidateReport> Candidates { get; init; } = new();
            public List<PermutationReport> Permutations { get; init; } = new();
            public List<AggregateReport> Aggregates { get; init; } = new();
        }

        private sealed class PlannedCandidate
        {
            public int Seed { get; init; }
            public string Name { get; init; } = string.Empty;
            public List<string> Keys { get; init; } = new();
            public List<string> DroppedFeatures { get; init; } = new();
            public bool IsBaseline { get; init; }
        }

        private sealed class DropCandidate
        {
            public string Name { get; init; } = string.Empty;
            public List<string> Keys { get; init; } = new();
            public List<string> DroppedFeatures { get; init; } = new();
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            DateTime devStart,
            DateTime devEnd,
            IReadOnlyList<FeatureBlocks> blocks,
            int seed,
            Action<string>? log = null,
            Action<Report>? progress = null,
            Report? resume = null,
            bool removeBlocks = false,
            int? maxEpochs = null)
        {
            return Run(
                configuration,
                repository,
                template,
                devStart,
                devEnd,
                blocks,
                new[] { seed },
                log,
                progress,
                resume,
                removeBlocks,
                maxEpochs: maxEpochs);
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            DateTime devStart,
            DateTime devEnd,
            IReadOnlyList<FeatureBlocks> blocks,
            IReadOnlyList<int> seeds,
            Action<string>? log = null,
            Action<Report>? progress = null,
            Report? resume = null,
            bool removeBlocks = false,
            IReadOnlyList<string>? dropFeatures = null,
            IReadOnlyList<string>? permuteFeatures = null,
            FeatureBlocks permuteBlock = FeatureBlocks.None,
            int? resumeSeed = null,
            bool permuteOnly = false,
            IReadOnlyList<string>? dropOneFeatures = null,
            FeatureBlocks dropOneBlock = FeatureBlocks.None,
            IReadOnlyList<string>? baselineDropFeatures = null,
            string? dropOneWeightsPath = null,
            int? maxEpochs = null,
            IReadOnlyList<string>? dropOneSkipFeatures = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;
            log(
                $"[blocks-dev] drop-one skip entries: " +
                $"{(dropOneSkipFeatures?.Count ?? 0)}");

            var mode = removeBlocks ? "Remove" : "Add";
            if (resume is not null &&
                !string.Equals(resume.Mode, mode, StringComparison.OrdinalIgnoreCase))
            {
                log(
                    $"[blocks-dev] checkpoint mode '{resume.Mode}' does not match '{mode}'; " +
                    "ignoring the checkpoint and starting a fresh sweep");
                resume = null;
            }

            var seedList = (seeds ?? Array.Empty<int>())
                .Where(seed => seed > 0)
                .Distinct()
                .OrderBy(seed => seed)
                .ToList();
            if (seedList.Count == 0)
            {
                seedList.Add(42);
            }

            var trainingStart = template.TrainingStartDate
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
                ?? new DateTime(2017, 1, 1);
            var trainIds = repository.GetRaceIdsBetweenDates(trainingStart, devStart.AddDays(-1));
            var devIds = repository.GetRaceIdsBetweenDates(devStart, devEnd);
            var trainSet = new HashSet<int>(trainIds);
            var devSet = new HashSet<int>(devIds);
            var allSet = new HashSet<int>(trainSet);
            allSet.UnionWith(devSet);

            var activeBlocks = FeatureBlockNames.Parse(
                template.FeatureBlocks,
                FeatureBlocks.Default);

            // Only encode the columns this sweep can actually train on: the
            // active schema plus the blocks being tested. Loading every block
            // made the cached feature matrix larger than the active one and
            // forced a full dense copy for the baseline. The value of each
            // encoded column is identical either way because feature
            // engineering itself always computes every block.
            var requiredBlocks = activeBlocks;
            foreach (var block in blocks)
            {
                requiredBlocks |= block;
            }

            var datasetConfig = new ConfigurationBuilder()
                .AddConfiguration(configuration)
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = FeatureBlockNames.Format(requiredBlocks)
                })
                .Build();
            var datasetTrainer = new HyperparameterTrainer(datasetConfig);
            log(
                $"[blocks-dev] split: train {trainSet.Count}, dev {devSet.Count}; " +
                $"loading blocks {FeatureBlockNames.Format(requiredBlocks)} once");
            // Match the production eligibility rule (Training:RequirePreOffPrice)
            // so the ablation trains/scores on the same runner population as
            // the deployed model instead of silently including unpriced runners.
            bool requireMarketPrice =
                configuration.GetValue<bool?>("Training:RequirePreOffPrice") ?? true;
            var full = datasetTrainer.LoadEncodedTrainingDataset(
                includeRaceIds: allSet,
                includeIdentifiers: true,
                minimumRaceDate: null,
                requireMarketPrice: requireMarketPrice,
                metadataRaceIds: trainSet,
                marketBlind: false);
            int trainRows = full.TrainingRaces.Sum(race => race.Runners.Count);
            int devRows = full.ValidationRaces.Sum(race => race.Runners.Count);
            log($"[blocks-dev] features {full.FeatureCount}; rows train {trainRows}, dev {devRows}");
            var blockFor = new Dictionary<string, FeatureBlocks>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in full.FeatureKeys)
            {
                var matched = FeatureBlocks.None;
                foreach (var block in FeatureBlockNames.IndividualBlocks())
                {
                    if (HyperparameterTrainer.IsFeatureInBlock(key, block))
                    {
                        matched = block;
                        break;
                    }
                }

                blockFor[key] = matched;
            }

            var baselineKeys = full.FeatureKeys
                .Where(key =>
                {
                    var matched = blockFor[key];
                    return matched == FeatureBlocks.None || activeBlocks.HasFlag(matched);
                })
                .ToList();
            var baselineDropKeyList = MatchFeatureKeys(
                baselineDropFeatures,
                full.FeatureKeys,
                "--baseline-drop-features",
                log);
            if (baselineDropKeyList.Count > 0)
            {
                var baselineDropSet = new HashSet<string>(
                    baselineDropKeyList,
                    StringComparer.OrdinalIgnoreCase);
                baselineKeys = baselineKeys
                    .Where(key => !baselineDropSet.Contains(key))
                    .ToList();
                log(
                    $"[blocks-dev] baseline schema drops {baselineDropKeyList.Count} feature(s): " +
                    string.Join(",", baselineDropKeyList));
            }

            var baselineKeySet = new HashSet<string>(baselineKeys, StringComparer.OrdinalIgnoreCase);
            log($"[blocks-dev] active schema {FeatureBlockNames.Format(activeBlocks)}: {baselineKeys.Count} feature keys");

            var dropCandidates = new List<DropCandidate>();
            var dropCandidateNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dropCandidateSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddDropCandidate(string name, IEnumerable<string> requestedFeatures)
            {
                var requested = new HashSet<string>(
                    requestedFeatures.Where(key => !string.IsNullOrWhiteSpace(key)),
                    StringComparer.OrdinalIgnoreCase);
                var actualDropped = baselineKeys.Where(key => requested.Contains(key)).ToList();
                if (actualDropped.Count == 0)
                {
                    log($"[blocks-dev] {name}: no requested features are in the active baseline schema; skipping");
                    return;
                }

                var signature = string.Join(
                    "|",
                    actualDropped.OrderBy(key => key, StringComparer.OrdinalIgnoreCase));
                if (!dropCandidateSignatures.Add(signature))
                {
                    return;
                }

                var orderedKeys = baselineKeys.Where(key => !requested.Contains(key)).ToList();
                if (orderedKeys.Count == 0)
                {
                    log($"[blocks-dev] {name}: removing those features would leave no columns; skipping");
                    return;
                }

                var uniqueName = name;
                int suffix = 2;
                while (!dropCandidateNames.Add(uniqueName))
                {
                    uniqueName = $"{name}#{suffix++}";
                }

                dropCandidates.Add(new DropCandidate
                {
                    Name = uniqueName,
                    Keys = orderedKeys,
                    DroppedFeatures = actualDropped
                });
            }

            var dropKeyList = MatchFeatureKeys(
                dropFeatures,
                full.FeatureKeys,
                "--drop-features",
                log);
            if (dropKeyList.Count > 0)
            {
                AddDropCandidate(
                    $"Drop{dropKeyList.Count}[{string.Join(",", dropKeyList)}]",
                    dropKeyList);
            }

            var dropOneKeyList = MatchFeatureKeys(
                dropOneFeatures,
                full.FeatureKeys,
                "--drop-one-features",
                log);
            if (dropOneBlock != FeatureBlocks.None)
            {
                foreach (var key in full.FeatureKeys)
                {
                    if (HyperparameterTrainer.IsFeatureInBlock(key, dropOneBlock) &&
                        !dropOneKeyList.Contains(key, StringComparer.OrdinalIgnoreCase))
                    {
                        dropOneKeyList.Add(key);
                    }
                }
            }

            if (dropOneFeatures?.Any(feature =>
                    string.Equals(feature?.Trim(), "all", StringComparison.OrdinalIgnoreCase)) == true)
            {
                // "all" expands to every feature that survives the baseline
                // drops, so a sweep can still exclude features globally. When
                // a weight-norm report is supplied, test the smallest weights
                // first because those are the most likely safe removals.
                var weightByKey = LoadFeatureWeights(dropOneWeightsPath, log);
                if (weightByKey.Count > 0)
                {
                    dropOneKeyList = baselineKeys
                        .Select((key, index) => new
                        {
                            Key = key,
                            Index = index,
                            Weight = weightByKey.TryGetValue(key, out var weight)
                                ? weight
                                : (double?)null
                        })
                        .OrderBy(item => item.Weight.HasValue ? 0 : 1)
                        .ThenBy(item => item.Weight ?? 0d)
                        .ThenBy(item => item.Index)
                        .Select(item => item.Key)
                        .ToList();
                    int knownWeights = dropOneKeyList.Count(key => weightByKey.ContainsKey(key));
                    log(
                        $"[blocks-dev] --drop-one-features all: testing " +
                        $"{dropOneKeyList.Count} active feature key(s) one at a time; " +
                        $"{knownWeights} ordered by ascending weight, " +
                        $"{dropOneKeyList.Count - knownWeights} unweighted key(s) last");
                    foreach (var key in dropOneKeyList.Take(10))
                    {
                        log(
                            $"[blocks-dev] removal order: {key} " +
                            (weightByKey.TryGetValue(key, out var weight)
                                ? $"weight {weight:F4}"
                                : "weight n/a"));
                    }
                }
                else
                {
                    dropOneKeyList = baselineKeys.ToList();
                    log(
                        $"[blocks-dev] --drop-one-features all: testing " +
                        $"{dropOneKeyList.Count} active feature key(s) one at a time");
                }
            }

            if (dropOneSkipFeatures is not null && dropOneSkipFeatures.Count > 0)
            {
                var skipKeys = new HashSet<string>(
                    dropOneSkipFeatures
                        .Where(key => !string.IsNullOrWhiteSpace(key))
                        .Select(key => key.Trim()),
                    StringComparer.OrdinalIgnoreCase);
                int beforeSkip = dropOneKeyList.Count;
                dropOneKeyList = dropOneKeyList
                    .Where(key => !skipKeys.Contains(key))
                    .ToList();
                log(
                    $"[blocks-dev] skipping {beforeSkip - dropOneKeyList.Count} " +
                    $"already-tested feature(s); {dropOneKeyList.Count} remain");
            }

            foreach (var key in dropOneKeyList)
            {
                AddDropCandidate($"Drop{key}", new[] { key });
            }

            var permuteKeyList = MatchFeatureKeys(
                permuteFeatures,
                full.FeatureKeys,
                "--permute-features",
                log);
            if (permuteBlock != FeatureBlocks.None)
            {
                foreach (var key in full.FeatureKeys)
                {
                    if (HyperparameterTrainer.IsFeatureInBlock(key, permuteBlock) &&
                        !permuteKeyList.Contains(key, StringComparer.OrdinalIgnoreCase))
                    {
                        permuteKeyList.Add(key);
                    }
                }
            }

            bool permutationMode = permuteOnly ||
                permuteKeyList.Count > 0 ||
                permuteBlock != FeatureBlocks.None;
            if (permutationMode && seedList.Count > 1)
            {
                log(
                    $"[blocks-dev] permutation mode uses one seed; keeping {seedList[0]} " +
                    $"and ignoring {string.Join(",", seedList.Skip(1))}");
                seedList = seedList.Take(1).ToList();
            }

            int inferredResumeSeed = resumeSeed
                ?? resume?.Seed
                ?? resume?.Seeds.FirstOrDefault()
                ?? template.Seed
                ?? seedList[0];
            var candidates = new List<CandidateReport>();
            var permutations = new List<PermutationReport>();
            if (resume is not null)
            {
                foreach (var candidate in resume.Candidates)
                {
                    if (candidate.Seed <= 0)
                    {
                        candidate.Seed = inferredResumeSeed;
                    }

                    candidates.Add(candidate);
                }

                permutations.AddRange(resume.Permutations);
                log(
                    $"[blocks-dev] resumed {candidates.Count} completed candidate(s) " +
                    $"from checkpoint; candidates without a seed field are treated as seed {inferredResumeSeed}");
            }

            var plan = new List<PlannedCandidate>();
            foreach (var seed in seedList)
            {
                plan.Add(new PlannedCandidate
                {
                    Seed = seed,
                    Name = "Baseline",
                    Keys = baselineKeys,
                    IsBaseline = true
                });

                if (permutationMode)
                {
                    continue;
                }

                foreach (var block in blocks)
                {
                    var blockName = FeatureBlockNames.Format(block);
                    var candidateName = removeBlocks ? $"No{blockName}" : blockName;
                    if (removeBlocks && !activeBlocks.HasFlag(block))
                    {
                        log($"[blocks-dev] {blockName}: not in the active schema; skipping removal");
                        continue;
                    }

                    var blockKeySet = new HashSet<string>(
                        full.FeatureKeys.Where(key => HyperparameterTrainer.IsFeatureInBlock(key, block)),
                        StringComparer.OrdinalIgnoreCase);
                    if (blockKeySet.Count == 0)
                    {
                        log($"[blocks-dev] {block}: no columns discovered");
                        continue;
                    }

                    List<string> orderedKeys;
                    if (removeBlocks)
                    {
                        orderedKeys = baselineKeys.Where(key => !blockKeySet.Contains(key)).ToList();
                        if (orderedKeys.Count == 0)
                        {
                            log($"[blocks-dev] {blockName}: removing it would leave no features; skipping");
                            continue;
                        }
                    }
                    else
                    {
                        var keys = new HashSet<string>(baselineKeySet, StringComparer.OrdinalIgnoreCase);
                        keys.UnionWith(blockKeySet);
                        orderedKeys = full.FeatureKeys.Where(keys.Contains).ToList();
                    }

                    plan.Add(new PlannedCandidate
                    {
                        Seed = seed,
                        Name = candidateName,
                        Keys = orderedKeys
                    });
                }

                foreach (var dropCandidate in dropCandidates)
                {
                    plan.Add(new PlannedCandidate
                    {
                        Seed = seed,
                        Name = dropCandidate.Name,
                        Keys = dropCandidate.Keys,
                        DroppedFeatures = dropCandidate.DroppedFeatures
                    });
                }
            }

            CandidateReport? FindCandidate(string name, int seed)
            {
                return candidates.FirstOrDefault(candidate =>
                    candidate.Seed == seed &&
                    string.Equals(candidate.Block, name, StringComparison.OrdinalIgnoreCase));
            }

            bool HasPermutationScreen(int seed)
            {
                return permutations.Any(permutation => permutation.Seed == seed);
            }

            bool NeedsTraining(PlannedCandidate planned)
            {
                var existing = FindCandidate(planned.Name, planned.Seed);
                if (existing is null)
                {
                    return true;
                }

                return planned.IsBaseline &&
                    planned.Seed == seedList[0] &&
                    permutationMode &&
                    !HasPermutationScreen(planned.Seed);
            }

            Report BuildReport()
            {
                return new Report
                {
                    DevStart = devStart,
                    DevEnd = devEnd,
                    TrainRaces = trainSet.Count,
                    DevRaces = devSet.Count,
                    TrainRows = trainRows,
                    DevRows = devRows,
                    ActiveBlocks = FeatureBlockNames.Format(activeBlocks),
                    Mode = mode,
                    Seed = seedList.Count == 1 ? seedList[0] : (int?)null,
                    Seeds = seedList.ToList(),
                    DropFeatures = dropKeyList.Count == 0 ? null : string.Join(",", dropKeyList),
                    BaselineDropFeatures = baselineDropKeyList.Count == 0
                        ? null
                        : string.Join(",", baselineDropKeyList),
                    Candidates = candidates.ToList(),
                    Permutations = permutations.ToList(),
                    Aggregates = BuildAggregates(candidates)
                };
            }

            int remainingRuns = plan.Count(NeedsTraining);
            int totalRuns = remainingRuns;
            int completedRuns = 0;
            var durations = new List<TimeSpan>();
            log(
                $"[blocks-dev] max epochs per candidate: " +
                (maxEpochs.HasValue
                    ? maxEpochs.Value.ToString(CultureInfo.InvariantCulture)
                    : $"template-derived ({Math.Max(10, (template.BestEpoch ?? 0) + 5)})") +
                "; early stopping on validation is enabled");
            log(
                $"[blocks-dev] plan: {remainingRuns} training run(s) across seed(s) " +
                $"{string.Join(",", seedList)}" +
                (permutationMode
                    ? $"; permutation screen for {permuteKeyList.Count} feature(s) after the baseline"
                    : string.Empty));

            foreach (var planned in plan)
            {
                var existing = FindCandidate(planned.Name, planned.Seed);
                bool needsPermutation = planned.IsBaseline &&
                    planned.Seed == seedList[0] &&
                    permutationMode &&
                    !HasPermutationScreen(planned.Seed);
                bool needsTraining = existing is null || needsPermutation;

                if (!needsTraining)
                {
                    log(
                        $"[blocks-dev] {planned.Name} seed {planned.Seed}: already present in checkpoint; skipping");
                    continue;
                }

                if (existing is not null)
                {
                    log(
                        $"[blocks-dev] {planned.Name} seed {planned.Seed}: retraining the baseline " +
                        "so the permutation screen has an in-memory model");
                    candidates.Remove(existing);
                }

                completedRuns++;
                log(
                    $"[blocks-dev] {planned.Name} seed {planned.Seed}: {planned.Keys.Count} keys; " +
                    $"training ({completedRuns}/{totalRuns}); " +
                    FormatEta(durations, remainingRuns));
                var runStarted = Stopwatch.StartNew();
                var candidate = TrainCandidate(
                    datasetTrainer,
                    full,
                    planned.Keys,
                    trainSet,
                    devSet,
                    template,
                    planned.Seed,
                    planned.Name,
                    planned.DroppedFeatures,
                    maxEpochs,
                    log,
                    needsPermutation,
                    out var trainingResult,
                    out var trainingView);
                candidates.Add(candidate);

                if (needsPermutation)
                {
                    if (trainingResult is null || trainingView is null)
                    {
                        log("[blocks-dev] permutation screen skipped: baseline training produced no model view");
                    }
                    else
                    {
                        permutations.AddRange(RunPermutationScreen(
                            trainingResult,
                            trainingView,
                            permuteKeyList,
                            planned.Seed,
                            log));
                    }
                }

                // These references keep the previous candidate's dense feature
                // copy alive. Clear them before collecting so the next
                // candidate cannot overlap a second full copy with the old one.
                trainingResult = null;
                trainingView = null;
                LogMemory(log, $"{planned.Name} seed {planned.Seed}");

                progress?.Invoke(BuildReport());
                runStarted.Stop();
                durations.Add(runStarted.Elapsed);
                remainingRuns--;
                log(
                    $"[blocks-dev] {planned.Name} seed {planned.Seed}: complete in " +
                    $"{FormatDuration(runStarted.Elapsed)}; " +
                    FormatEta(durations, remainingRuns));
            }

            var report = BuildReport();

            log("[blocks-dev] summary:");
            foreach (var candidate in candidates)
            {
                var baseline = candidates.FirstOrDefault(row =>
                    row.Seed == candidate.Seed &&
                    string.Equals(row.Block, "Baseline", StringComparison.OrdinalIgnoreCase));
                var baselineDelta = baseline is null || ReferenceEquals(candidate, baseline)
                    ? 0
                    : candidate.DevRaceLogLoss - baseline.DevRaceLogLoss;
                log(
                    $"[blocks-dev] {candidate.Block} seed {candidate.Seed}: race LL {candidate.DevRaceLogLoss:F6} " +
                    $"(delta {baselineDelta:+0.000000;-0.000000;0.000000}), " +
                    $"top1 {candidate.DevTop1Accuracy:P2}, top3 {candidate.DevTop3Accuracy:P2}, " +
                    $"runner LL {candidate.DevRunnerLogLoss:F4}, Brier {candidate.DevBrier:F4}, " +
                    $"epoch {candidate.BestEpoch}");
            }

            log("[blocks-dev] paired summary (candidate - baseline; negative means dropping/reducing the block helped):");
            foreach (var aggregate in report.Aggregates)
            {
                log(
                    $"[blocks-dev] {aggregate.Candidate}: n={aggregate.SeedCount}, " +
                    $"seeds [{string.Join(",", aggregate.Seeds)}], " +
                    $"delta mean {aggregate.PairedDeltaMean:+0.000000;-0.000000;0.000000}, " +
                    $"SD {aggregate.PairedDeltaStdDev:F6}, SE {aggregate.PairedDeltaStdErr:F6}, " +
                    $"min {aggregate.PairedDeltaMin:+0.000000;-0.000000;0.000000}, " +
                    $"max {aggregate.PairedDeltaMax:+0.000000;-0.000000;0.000000}");
            }

            if (report.Permutations.Count > 0)
            {
                log("[blocks-dev] permutation importance (dev race LL increase when values are shuffled):");
                foreach (var permutation in report.Permutations
                    .Where(row => row.Seed == seedList[0])
                    .OrderBy(row => row.Rank))
                {
                    log(
                        $"[blocks-dev] #{permutation.Rank} {permutation.Feature} " +
                        $"(dim {permutation.Dimension}): {permutation.BaselineRaceLogLoss:F6} -> " +
                        $"{permutation.PermutedRaceLogLoss:F6} " +
                        $"(delta {permutation.DeltaRaceLogLoss:+0.000000;-0.000000;0.000000}), " +
                        $"top1 {permutation.PermutedTop1Accuracy:P2}, " +
                        $"runner LL {permutation.PermutedRunnerLogLoss:F4}, " +
                        $"Brier {permutation.PermutedBrier:F4}");
                }
            }

            return report;
        }

        private static Dictionary<string, double> LoadFeatureWeights(
            string? path,
            Action<string> log)
        {
            var weights = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(path))
            {
                return weights;
            }

            if (!File.Exists(path))
            {
                log($"[blocks-dev] --drop-one-weights file not found: {path}");
                return weights;
            }

            foreach (var line in File.ReadLines(path))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0)
                {
                    continue;
                }

                var parts = trimmed.Split(
                    (char[]?)null,
                    StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 ||
                    !double.TryParse(
                        parts[^1],
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var total))
                {
                    continue;
                }

                weights[parts[0]] = total;
            }

            log(
                $"[blocks-dev] --drop-one-weights: loaded {weights.Count} " +
                $"feature weight(s) from {path}");
            return weights;
        }

        private static List<string> MatchFeatureKeys(
            IReadOnlyList<string>? requested,
            IReadOnlyList<string> available,
            string label,
            Action<string> log)
        {
            var result = new List<string>();
            if (requested is null || requested.Count == 0)
            {
                return result;
            }

            var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in available)
            {
                lookup[key] = key;
            }

            foreach (var raw in requested)
            {
                var name = raw?.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                if (lookup.TryGetValue(name, out var actual))
                {
                    if (!result.Contains(actual, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(actual);
                    }
                }
                else
                {
                    log($"[blocks-dev] {label}: feature '{name}' was not discovered in the schema; ignoring");
                }
            }

            return result;
        }

        internal static List<AggregateReport> BuildAggregates(
            IReadOnlyList<CandidateReport> candidates)
        {
            var baselines = candidates
                .Where(candidate => string.Equals(
                    candidate.Block,
                    "Baseline",
                    StringComparison.OrdinalIgnoreCase))
                .GroupBy(candidate => candidate.Seed)
                .ToDictionary(group => group.Key, group => group.First());

            var aggregates = new List<AggregateReport>();
            foreach (var group in candidates
                .Where(candidate => !string.Equals(
                    candidate.Block,
                    "Baseline",
                    StringComparison.OrdinalIgnoreCase))
                .GroupBy(candidate => candidate.Block, StringComparer.OrdinalIgnoreCase))
            {
                var deltas = group
                    .Where(candidate => baselines.ContainsKey(candidate.Seed))
                    .Select(candidate =>
                    {
                        var baseline = baselines[candidate.Seed];
                        return new SeedDelta
                        {
                            Seed = candidate.Seed,
                            CandidateRaceLogLoss = candidate.DevRaceLogLoss,
                            BaselineRaceLogLoss = baseline.DevRaceLogLoss,
                            DeltaRaceLogLoss = candidate.DevRaceLogLoss - baseline.DevRaceLogLoss,
                            CandidateTop1Accuracy = candidate.DevTop1Accuracy,
                            BaselineTop1Accuracy = baseline.DevTop1Accuracy
                        };
                    })
                    .OrderBy(delta => delta.Seed)
                    .ToList();
                if (deltas.Count == 0)
                {
                    continue;
                }

                double mean = deltas.Average(delta => delta.DeltaRaceLogLoss);
                double stdDev = deltas.Count > 1
                    ? Math.Sqrt(deltas.Sum(delta =>
                        Math.Pow(delta.DeltaRaceLogLoss - mean, 2)) / (deltas.Count - 1))
                    : 0d;
                double stdErr = deltas.Count > 0
                    ? stdDev / Math.Sqrt(deltas.Count)
                    : 0d;
                aggregates.Add(new AggregateReport
                {
                    Candidate = group.Key,
                    SeedCount = deltas.Count,
                    Seeds = deltas.Select(delta => delta.Seed).ToList(),
                    SeedDeltas = deltas,
                    BaselineMeanRaceLogLoss = deltas.Average(delta => delta.BaselineRaceLogLoss),
                    CandidateMeanRaceLogLoss = deltas.Average(delta => delta.CandidateRaceLogLoss),
                    PairedDeltaMean = mean,
                    PairedDeltaStdDev = stdDev,
                    PairedDeltaStdErr = stdErr,
                    PairedDeltaTStat = stdErr > 0d ? mean / stdErr : (double?)null,
                    PairedDeltaMin = deltas.Min(delta => delta.DeltaRaceLogLoss),
                    PairedDeltaMax = deltas.Max(delta => delta.DeltaRaceLogLoss),
                    MeanTop1Accuracy = group.Average(candidate => candidate.DevTop1Accuracy),
                    MeanTop3Accuracy = group.Average(candidate => candidate.DevTop3Accuracy)
                });
            }

            return aggregates
                .OrderBy(aggregate => aggregate.PairedDeltaMean)
                .ThenBy(aggregate => aggregate.Candidate, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string FormatDuration(TimeSpan value)
        {
            if (value.TotalHours >= 1d)
            {
                return $"{(int)value.TotalHours}h {value.Minutes}m";
            }

            if (value.TotalMinutes >= 1d)
            {
                return $"{(int)value.TotalMinutes}m {value.Seconds}s";
            }

            return $"{value.TotalSeconds:F0}s";
        }

        private static string FormatEta(IReadOnlyList<TimeSpan> durations, int remaining)
        {
            if (remaining <= 0)
            {
                return "no training runs remaining";
            }

            if (durations.Count == 0)
            {
                return $"ETA pending for {remaining} training run(s) (waiting for the first timing sample)";
            }

            double averageTicks = durations.Average(duration => (double)duration.Ticks);
            var average = TimeSpan.FromTicks((long)averageTicks);
            var eta = TimeSpan.FromTicks((long)(averageTicks * remaining));
            return $"ETA ~{FormatDuration(eta)} for {remaining} run(s) left " +
                $"(avg {FormatDuration(average)}/run)";
        }

        private static void LogMemory(Action<string> log, string label)
        {
            // The completed candidate's feature copy is already unreachable,
            // but its large arrays live on the large object heap. Ordinary
            // collections free the objects without returning the committed
            // LOH segments, so a 12-candidate sweep ratchets private memory
            // up until the process starts paging. Compact once so the segments
            // are released before the next candidate is materialised.
            GCSettings.LargeObjectHeapCompactionMode =
                GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var process = Process.GetCurrentProcess();
            log($"[blocks-dev] {label}: managed memory {GC.GetTotalMemory(false) / 1024d / 1024d:F0} MB, working set {process.WorkingSet64 / 1024d / 1024d:F0} MB");
        }

        private static CandidateReport TrainCandidate(
            HyperparameterTrainer trainer,
            HyperparameterTrainer.TrainingDataset full,
            IList<string> keys,
            ISet<int> trainSet,
            ISet<int> devSet,
            MLParameter template,
            int seed,
            string name,
            IReadOnlyList<string>? droppedFeatures,
            int? maxEpochs,
            Action<string> log,
            bool keepTrainingArtifacts,
            out HyperparameterTrainer.TrainingResult? trainingResult,
            out HyperparameterTrainer.TrainingDataset? trainingView)
        {
            // The permutation screen rewrites feature values in place, so it
            // needs its own copy. Every other candidate can use the encoded
            // sweep cache directly when the column set matches.
            var subset = FeatureBlockBenchmark.SubsetFeatures(
                full,
                keys,
                allowSharedSource: !keepTrainingArtifacts,
                allowProjection: !keepTrainingArtifacts);
            var view = HyperparameterTrainer.SplitDataset(subset, trainSet, devSet);
            var parameter = new MLParameter
            {
                RunDate = DateTime.UtcNow,
                Units = template.Units,
                Layers = template.Layers,
                Dropout = template.Dropout,
                LearningRate = template.LearningRate,
                Epochs = maxEpochs ?? Math.Max(10, (template.BestEpoch ?? 0) + 5),
                BatchSize = template.BatchSize,
                Folds = 1,
                Objective = "RaceSoftmax",
                MarketOffsetMode = template.MarketOffsetMode ?? "LogProb",
                MarketBlind = template.MarketBlind ?? false,
                RaceBatchSize = template.RaceBatchSize ?? 64,
                WinRateAlpha = template.WinRateAlpha,
                WinRateBeta = template.WinRateBeta,
                FeatureBlocks = template.FeatureBlocks,
                NormalizationMode = "PerRaceSoftmax",
                Seed = seed
            };

            log($"[blocks-dev] {name}: {keys.Count} keys / {subset.FeatureCount} dimensions; training");
            var result = trainer.Train(
                parameter,
                0,
                1,
                view,
                persistWeights: false,
                earlyStopOnValidation: true);
            var priced = ComputePricedMetrics(result);
            var foreignForm = ComputePricedMetrics(result, runner => runner.HasPriorOverseasForm);
            var sparseHistory = ComputePricedMetrics(result, runner => runner.DomesticCareerStarts <= 2);
            var foreignOrSparse = ComputePricedMetrics(
                result,
                runner => runner.HasPriorOverseasForm || runner.DomesticCareerStarts <= 2);
            log(
                $"[blocks-dev] {name}: race LL {priced.RaceLogLoss:F6}, top1 {priced.Top1Accuracy:P2}, " +
                $"top3 {priced.Top3Accuracy:P2}, runner LL {priced.RunnerLogLoss:F4}, Brier {priced.Brier:F4}, " +
                $"epoch {result.BestEpoch}");
            log(
                $"[blocks-dev] {name}: subset foreign-form races {foreignForm.RaceCount} " +
                $"LL {foreignForm.RaceLogLoss:F6} top1 {foreignForm.Top1Accuracy:P2} top3 {foreignForm.Top3Accuracy:P2}; " +
                $"sparse-history races {sparseHistory.RaceCount} " +
                $"LL {sparseHistory.RaceLogLoss:F6} top1 {sparseHistory.Top1Accuracy:P2} top3 {sparseHistory.Top3Accuracy:P2}; " +
                $"either {foreignOrSparse.RaceCount} " +
                $"LL {foreignOrSparse.RaceLogLoss:F6} top1 {foreignOrSparse.Top1Accuracy:P2} top3 {foreignOrSparse.Top3Accuracy:P2}");

            trainingResult = keepTrainingArtifacts ? result : null;
            trainingView = keepTrainingArtifacts ? view : null;
            return new CandidateReport
            {
                Block = name,
                Seed = seed,
                DroppedFeatures = droppedFeatures?.ToList() ?? new List<string>(),
                FeatureKeyCount = keys.Count,
                FeatureCount = subset.FeatureCount,
                DevRaceLogLoss = priced.RaceLogLoss,
                DevTop1Accuracy = priced.Top1Accuracy,
                DevTop3Accuracy = priced.Top3Accuracy,
                DevRunnerLogLoss = priced.RunnerLogLoss,
                DevBrier = priced.Brier,
                FullFieldRunnerLogLoss = result.ValidationLoss,
                FullFieldBrier = result.ValidationBrier,
                ForeignFormRaceCount = foreignForm.RaceCount,
                ForeignFormRaceLogLoss = foreignForm.RaceLogLoss,
                ForeignFormTop1Accuracy = foreignForm.Top1Accuracy,
                ForeignFormTop3Accuracy = foreignForm.Top3Accuracy,
                SparseHistoryRaceCount = sparseHistory.RaceCount,
                SparseHistoryRaceLogLoss = sparseHistory.RaceLogLoss,
                SparseHistoryTop1Accuracy = sparseHistory.Top1Accuracy,
                SparseHistoryTop3Accuracy = sparseHistory.Top3Accuracy,
                ForeignOrSparseRaceCount = foreignOrSparse.RaceCount,
                ForeignOrSparseRaceLogLoss = foreignOrSparse.RaceLogLoss,
                ForeignOrSparseTop1Accuracy = foreignOrSparse.Top1Accuracy,
                ForeignOrSparseTop3Accuracy = foreignOrSparse.Top3Accuracy,
                BestEpoch = result.BestEpoch,
                Temperature = result.ValidationTemperature,
                RaceCount = priced.RaceCount,
                RunnerCount = priced.RunnerCount
            };
        }

        private static List<PermutationReport> RunPermutationScreen(
            HyperparameterTrainer.TrainingResult result,
            HyperparameterTrainer.TrainingDataset view,
            IReadOnlyList<string> permuteKeys,
            int seed,
            Action<string> log)
        {
            var reports = new List<PermutationReport>();
            if (result.Model is null)
            {
                log("[permute] no in-memory model was returned by the baseline training run");
                return reports;
            }

            if (view.ValidationRaces.Count == 0)
            {
                log("[permute] no validation races were available for the permutation screen");
                return reports;
            }

            if (permuteKeys.Count == 0)
            {
                log("[permute] no matching feature keys were requested");
                return reports;
            }

            TrainedModelRuntime runtime;
            try
            {
                runtime = TrainedModelRuntime.FromModel(result.Model);
            }
            catch (Exception ex)
            {
                log($"[permute] could not build an inference runtime: {ex.Message}");
                return reports;
            }

            var offsets = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int sourceOffset = 0;
            foreach (var key in view.FeatureKeys)
            {
                offsets[key] = sourceOffset;
                sourceOffset += view.FeatureDimensions[key];
            }

            var runners = view.ValidationRaces
                .SelectMany(race => race.Runners)
                .ToList();
            RaceEvaluationMetrics baseline;
            try
            {
                baseline = ComputePricedMetrics(runtime, view.ValidationRaces);
            }
            catch (Exception ex)
            {
                log($"[permute] baseline scoring failed: {ex.Message}");
                return reports;
            }

            log(
                $"[permute] baseline seed {seed}: race LL {baseline.RaceLogLoss:F6}, " +
                $"top1 {baseline.Top1Accuracy:P2}, top3 {baseline.Top3Accuracy:P2}, " +
                $"runner LL {baseline.RunnerLogLoss:F4}, Brier {baseline.Brier:F4}, " +
                $"{baseline.RaceCount} races / {baseline.RunnerCount} priced runners");

            int keyIndex = 0;
            foreach (var key in permuteKeys.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!offsets.TryGetValue(key, out var featureOffset))
                {
                    log($"[permute] {key}: not present in the baseline schema; skipping");
                    continue;
                }

                int dimension = view.FeatureDimensions.TryGetValue(key, out var featureDimension)
                    ? featureDimension
                    : 1;
                var originals = new float[dimension][];
                for (int dimensionIndex = 0; dimensionIndex < dimension; dimensionIndex++)
                {
                    originals[dimensionIndex] = new float[runners.Count];
                    for (int runnerIndex = 0; runnerIndex < runners.Count; runnerIndex++)
                    {
                        originals[dimensionIndex][runnerIndex] =
                            runners[runnerIndex].Features[featureOffset + dimensionIndex];
                    }
                }

                var order = Enumerable.Range(0, runners.Count).ToArray();
                var random = new Random(unchecked(seed * 1000003 + keyIndex * 7919));
                for (int i = order.Length - 1; i > 0; i--)
                {
                    int j = random.Next(i + 1);
                    (order[i], order[j]) = (order[j], order[i]);
                }

                for (int runnerIndex = 0; runnerIndex < runners.Count; runnerIndex++)
                {
                    for (int dimensionIndex = 0; dimensionIndex < dimension; dimensionIndex++)
                    {
                        runners[runnerIndex].Features[featureOffset + dimensionIndex] =
                            originals[dimensionIndex][order[runnerIndex]];
                    }
                }

                RaceEvaluationMetrics permuted;
                try
                {
                    permuted = ComputePricedMetrics(runtime, view.ValidationRaces);
                }
                catch (Exception ex)
                {
                    log($"[permute] {key}: scoring failed: {ex.Message}; restoring the feature values");
                    continue;
                }
                finally
                {
                    for (int runnerIndex = 0; runnerIndex < runners.Count; runnerIndex++)
                    {
                        for (int dimensionIndex = 0; dimensionIndex < dimension; dimensionIndex++)
                        {
                            runners[runnerIndex].Features[featureOffset + dimensionIndex] =
                                originals[dimensionIndex][runnerIndex];
                        }
                    }
                }

                reports.Add(new PermutationReport
                {
                    Seed = seed,
                    Feature = key,
                    Dimension = dimension,
                    BaselineRaceLogLoss = baseline.RaceLogLoss,
                    PermutedRaceLogLoss = permuted.RaceLogLoss,
                    DeltaRaceLogLoss = permuted.RaceLogLoss - baseline.RaceLogLoss,
                    BaselineTop1Accuracy = baseline.Top1Accuracy,
                    PermutedTop1Accuracy = permuted.Top1Accuracy,
                    BaselineTop3Accuracy = baseline.Top3Accuracy,
                    PermutedTop3Accuracy = permuted.Top3Accuracy,
                    BaselineRunnerLogLoss = baseline.RunnerLogLoss,
                    PermutedRunnerLogLoss = permuted.RunnerLogLoss,
                    BaselineBrier = baseline.Brier,
                    PermutedBrier = permuted.Brier,
                    RaceCount = permuted.RaceCount,
                    RunnerCount = permuted.RunnerCount
                });
                log(
                    $"[permute] {key} (dim {dimension}): race LL " +
                    $"{baseline.RaceLogLoss:F6} -> {permuted.RaceLogLoss:F6} " +
                    $"(delta {permuted.RaceLogLoss - baseline.RaceLogLoss:+0.000000;-0.000000;0.000000}), " +
                    $"top1 {permuted.Top1Accuracy:P2}, runner LL {permuted.RunnerLogLoss:F4}, " +
                    $"Brier {permuted.Brier:F4}");
                keyIndex++;
            }

            var ranked = reports
                .OrderByDescending(report => report.DeltaRaceLogLoss)
                .ThenBy(report => report.Feature, StringComparer.OrdinalIgnoreCase)
                .ToList();
            for (int rank = 0; rank < ranked.Count; rank++)
            {
                ranked[rank].Rank = rank + 1;
            }

            return ranked;
        }

        private static RaceEvaluationMetrics ComputePricedMetrics(HyperparameterTrainer.TrainingResult result)
            => ComputePricedMetrics(result, raceQualifier: null);

        private static RaceEvaluationMetrics ComputePricedMetrics(
            HyperparameterTrainer.TrainingResult result,
            Func<HyperparameterTrainer.RunnerExample, bool>? raceQualifier)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            int count = Math.Min(
                result.ValidationPredictions.Count,
                Math.Min(
                    result.ValidationLabels.Count,
                    Math.Min(result.ValidationRaceIds.Count, result.ValidationExamples.Count)));
            HashSet<int>? qualifyingRaces = null;
            if (raceQualifier is not null)
            {
                qualifyingRaces = new HashSet<int>();
                for (int i = 0; i < count; i++)
                {
                    if (raceQualifier(result.ValidationExamples[i]))
                    {
                        qualifyingRaces.Add(result.ValidationRaceIds[i]);
                    }
                }
            }

            for (int i = 0; i < count; i++)
            {
                if (!result.ValidationExamples[i].HasMarketPrice)
                {
                    continue;
                }
                if (qualifyingRaces is not null && !qualifyingRaces.Contains(result.ValidationRaceIds[i]))
                {
                    continue;
                }

                predictions.Add(result.ValidationPredictions[i]);
                labels.Add(result.ValidationLabels[i]);
                raceIds.Add(result.ValidationRaceIds[i]);
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static RaceEvaluationMetrics ComputePricedMetrics(
            TrainedModelRuntime runtime,
            IReadOnlyList<HyperparameterTrainer.RaceExample> races)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var race in races)
            {
                if (!runtime.TryPredictEncodedRace(race.Runners, out var probabilities))
                {
                    throw new InvalidOperationException(
                        $"Could not score race {race.RaceId} with the trained baseline model.");
                }

                for (int i = 0; i < race.Runners.Count; i++)
                {
                    var runner = race.Runners[i];
                    if (!runner.HasMarketPrice)
                    {
                        continue;
                    }

                    predictions.Add((float)probabilities[i]);
                    labels.Add(runner.Label);
                    raceIds.Add(race.RaceId);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }
    }
}
