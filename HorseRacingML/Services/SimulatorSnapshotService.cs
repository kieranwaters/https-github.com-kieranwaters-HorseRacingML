using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Builds and publishes a simulator snapshot. This was extracted from the
    /// controller so the background job can call it directly and so Train AI,
    /// Test AI and the simulator share one snapshot shape.
    /// </summary>
    public sealed class SimulatorSnapshotService
    {
        private readonly RacingRepository _repository;
        private readonly HyperparameterTrainer _trainer;
        private readonly BettingSimulatorStore _store;
        private readonly ILogger<SimulatorSnapshotService> _logger;
        private readonly DateTime _minimumRaceDate;
        private readonly int _maxTrainingRaces;
        private readonly int _maxRunners;
        private readonly bool _keepUnpricedRunners;
        private readonly bool _requirePreOffPrice;
        private readonly int _seed;
        private readonly int _raceBatchSize;
        private readonly double _winRateAlpha;
        private readonly double _winRateBeta;
        private readonly string? _modelDirectory;

        public SimulatorSnapshotService(
            RacingRepository repository,
            HyperparameterTrainer trainer,
            BettingSimulatorStore store,
            IConfiguration configuration,
            ILogger<SimulatorSnapshotService> logger)
        {
            _repository = repository;
            _trainer = trainer;
            _store = store;
            _logger = logger;
            var training = TrainingOptions.Bind(configuration);
            _minimumRaceDate = training.SimulatorMinimumRaceDate;
            _maxTrainingRaces = Math.Max(1_000, training.SimulatorMaxTrainingRaces);
            _maxRunners = Math.Max(10_000, training.SimulatorMaxRunners);
            _keepUnpricedRunners = training.KeepUnpricedRunners;
            _requirePreOffPrice = training.RequirePreOffPrice;
            _seed = training.Seed;
            _raceBatchSize = Math.Max(1, training.RaceBatchSize);
            _winRateAlpha = training.WinRateAlpha;
            _winRateBeta = training.WinRateBeta;
            _modelDirectory = ModelArtifactStore.ResolveDirectory(training.ModelDirectory);
        }

        public async Task<(bool Success, string? Error, string? SnapshotKey)> PrepareAndStoreAsync(
            SimulatorRunRequest request,
            Action<string, int?> report,
            CancellationToken cancellationToken)
        {
            request ??= new SimulatorRunRequest();
            report ??= (_, _) => { };

            int months = Math.Clamp(
                request.Months,
                SimulatorRunRequest.MinimumMonths,
                SimulatorRunRequest.MaximumMonths);
            int? windowMonths = request.FromDate.HasValue || request.ToDate.HasValue
                ? null
                : months;
            var latestRaceDate = _repository.GetLatestRaceDate();
            var validationEnd = request.ToDate?.Date ?? latestRaceDate.Date;
            var validationStart = request.FromDate?.Date ?? validationEnd.AddMonths(-months);
            if (validationStart > validationEnd)
            {
                return (false, "The window start date must not be after the end date.", null);
            }

            report($"Preparing window {validationStart:yyyy-MM-dd} → {validationEnd:yyyy-MM-dd}", 2);

            var savedParameter = _repository.GetBestMLParameter();
            if (savedParameter is null)
            {
                return (false, "No saved AI parameters were found. Please train the AI first.", null);
            }

            var trainingStart = savedParameter.EarliestTrainingDate?.Date ?? _minimumRaceDate;
            if (trainingStart < _minimumRaceDate)
            {
                trainingStart = _minimumRaceDate;
            }

            report($"Loading validation races for {validationStart:yyyy-MM-dd} → {validationEnd:yyyy-MM-dd}", 5);
            var validationRaceIds = GetRaceIds(validationStart, validationEnd);
            if (validationRaceIds.Count == 0)
            {
                return (false,
                    $"No eligible races were found between {validationStart:yyyy-MM-dd} and {validationEnd:yyyy-MM-dd}. " +
                    $"The latest race in the database is {latestRaceDate:yyyy-MM-dd}.", null);
            }

            report(
                $"Found {validationRaceIds.Count:N0} validation races. Loading training races from {trainingStart:yyyy-MM-dd}",
                9);
            var trainingRaceIds = GetRaceIds(trainingStart, validationStart.AddDays(-1));
            if (trainingRaceIds.Count == 0)
            {
                return (false, "No eligible training data is available before the validation window.", null);
            }

            report($"Found {trainingRaceIds.Count:N0} training races", 12);

            var validationSet = new HashSet<int>(validationRaceIds);
            var trainingSet = new HashSet<int>(trainingRaceIds);
            var parameter = BuildParameter(savedParameter);
            bool usedSavedModel = false;
            string source = windowMonths.HasValue
                ? $"Simulator window ({months} {(months == 1 ? "month" : "months")})"
                : $"Simulator window ({validationStart:yyyy-MM-dd} → {validationEnd:yyyy-MM-dd})";
            HyperparameterTrainer.TrainingResult result;
            IReadOnlyList<float> predictions;
            int trainingRaceCount = trainingRaceIds.Count;
            int validationRaceCount = validationRaceIds.Count;

            // The active model is frozen after train+dev, so its weights end
            // at TrainingEndDate. A window that starts after that date can be
            // scored directly, even if it overlaps the held-out test rows.
            // Older rows may only have TestStartDate; the day before that is
            // the same train+dev cutoff. TestEndDate is a last-resort fallback
            // because using it would block the whole held-out test period.
            var cutoff = savedParameter.TrainingEndDate?.Date
                ?? savedParameter.TestStartDate?.Date.AddDays(-1)
                ?? savedParameter.TestEndDate?.Date;
            bool canUseSavedModel = request.UseSavedModel &&
                                    cutoff.HasValue &&
                                    validationStart > cutoff.Value;
            bool savedModelPredicted = false;
            HyperparameterTrainer.TrainingResult? savedResult = null;
            IReadOnlyList<float>? savedPredictions = null;
            if (canUseSavedModel)
            {
                try
                {
                    report("Loading the active model", 14);
                    var path = ModelArtifactStore.ResolveActivePath(_modelDirectory);
                    TrainedModelRuntime? runtime = null;
                    string status = "no active model artifact was found";
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        runtime = TrainedModelRuntime.TryLoad(path, out status);
                    }
                    if (runtime is null || !runtime.IsRaceSoftmax)
                    {
                        _logger.LogInformation(
                            "Simulator will retrain: {Status}",
                            runtime is null ? status : "the active model is not race-softmax");
                    }
                    else
                    {
                        // Encode only the validation races, using the saved
                        // model's own feature schema. The training history does
                        // not need to be replayed, and the categorical maps are
                        // guaranteed to match the weights.
                        var validationDataset = await RunWithHeartbeatAsync(
                            report,
                            $"Encoding {validationRaceIds.Count:N0} validation races",
                            15,
                            20,
                            () => _trainer.LoadEncodedTrainingDataset(
                                includeRaceIds: validationSet,
                                includeIdentifiers: true,
                                requireMarketPrice: !_keepUnpricedRunners,
                                marketBlind: savedParameter.MarketBlind,
                                metadataOverride: runtime.Model.Metadata),
                            cancellationToken);
                        if (validationDataset.Races.Count > 0)
                        {
                            var scoring = await RunWithHeartbeatAsync(
                                report,
                                $"Scoring {validationRaceIds.Count:N0} validation races with the active model",
                                21,
                                24,
                                () =>
                                {
                                    bool success = TryPredictWithSavedModel(
                                        runtime,
                                        path!,
                                        validationDataset,
                                        out var predictedResult,
                                        out var predictedValues);
                                    return (success, predictedResult, predictedValues);
                                },
                                cancellationToken);
                            savedModelPredicted = scoring.success;
                            savedResult = scoring.predictedResult;
                            savedPredictions = scoring.predictedValues;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // Cancellation must never be swallowed into the retrain
                    // fallback: that would keep a cancelled job running.
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(
                        ex,
                        "Saved model inference failed; the simulator will retrain a replica.");
                }
            }

            if (savedModelPredicted && savedResult is not null && savedPredictions is not null)
            {
                usedSavedModel = true;
                result = savedResult;
                predictions = savedPredictions;
                trainingRaceCount = savedParameter.TrainingRaceCount ?? trainingRaceCount;
                source = windowMonths.HasValue
                    ? $"Saved model window ({months} {(months == 1 ? "month" : "months")})"
                    : $"Saved model window ({validationStart:yyyy-MM-dd} → {validationEnd:yyyy-MM-dd})";
                report(
                    $"Scored {result.ValidationExamples.Count:N0} runners with the saved model",
                    86);
            }
            else
            {
                if (request.UseSavedModel && !canUseSavedModel)
                {
                    if (!cutoff.HasValue)
                    {
                        report(
                            "The active model has no recorded training cutoff; retraining a replica",
                            25);
                    }
                    else
                    {
                        report(
                            $"Window overlaps the model's training period " +
                            $"(the active model's training cutoff is {cutoff.Value:yyyy-MM-dd}); retraining a replica",
                            25);
                    }
                }
                else if (request.UseSavedModel && canUseSavedModel && !savedModelPredicted)
                {
                    report("Saved model could not be applied to this feature set; retraining a replica", 25);
                }

                if (trainingRaceIds.Count > _maxTrainingRaces)
                {
                    return (false,
                        $"This window would train on {trainingRaceIds.Count:N0} races, above the safety limit of " +
                        $"{_maxTrainingRaces:N0}. Narrow the window, or raise " +
                        "Training:SimulatorMaxTrainingRaces in appsettings.", null);
                }

                report("Checking the retrain size", 24);
                int estimatedRows = CountEncodedRunnerRows(trainingStart, validationStart.AddDays(-1)) +
                                    CountEncodedRunnerRows(validationStart, validationEnd);
                if (estimatedRows > _maxRunners)
                {
                    return (false, BuildRunnerLimitError(estimatedRows, validationStart, cutoff, latestRaceDate), null);
                }

                var dataset = await RunWithHeartbeatAsync(
                    report,
                    $"Encoding features for {trainingRaceIds.Count:N0} training races and " +
                    $"{validationRaceIds.Count:N0} validation races",
                    25,
                    50,
                    () => _trainer.LoadTrainingDatasetSinglePass(
                        trainingSet,
                        validationSet,
                        includeIdentifiers: true,
                        requireMarketPrice: !_keepUnpricedRunners,
                        metadataRaceIds: trainingSet,
                        marketBlind: savedParameter.MarketBlind,
                        cancellationToken: cancellationToken),
                    cancellationToken);
                if (dataset.TrainingRaces.Count == 0 || dataset.ValidationRaces.Count == 0)
                {
                    return (false, "The priced training or validation dataset was empty after preparation.", null);
                }

                if (dataset.RowCount > _maxRunners)
                {
                    return (false, BuildRunnerLimitError(dataset.RowCount, validationStart, cutoff, latestRaceDate), null);
                }

                trainingRaceCount = dataset.TrainingRaces.Count;
                validationRaceCount = dataset.ValidationRaces.Count;
                report(
                    $"Encoded {dataset.TrainingRaces.Count:N0} training races and " +
                    $"{dataset.ValidationRaces.Count:N0} validation races",
                    52);
                var temperatureOverride = savedParameter.DevTemperature.HasValue
                    ? (float)savedParameter.DevTemperature.Value
                    : 1.0f;
                result = await RunWithHeartbeatAsync(
                    report,
                    $"Training on {dataset.TrainingRaces.Count:N0} races",
                    55,
                    84,
                    // The token must reach Train itself: Task.Run's token only
                    // prevents starting the delegate, it cannot stop training
                    // once running. Train checks it between epochs/batches.
                    () => _trainer.Train(
                        parameter,
                        0,
                        1,
                        dataset,
                        persistWeights: false,
                        temperatureOverride: temperatureOverride,
                        earlyStopOnValidation: false,
                        blendModelWeight: savedParameter.BlendModelWeight ?? 1d,
                        blendMarketWeight: savedParameter.BlendMarketWeight ?? 0d,
                        cancellationToken: cancellationToken),
                    cancellationToken);

                report("Calibrating validation probabilities", 86);
                // The live runtime applies the top-level probability exponent
                // before blending/edges. Match it for the retrained replica so
                // retrain snapshots and saved-model snapshots share one space.
                result = HyperparameterTrainer.ApplyFinalProbabilityExponent(result);
                predictions = MarketBlendCalibration.ApplyFullField(
                    result.ValidationPredictions,
                    result.ValidationRaceIds,
                    result.ValidationExamples,
                    savedParameter.BlendModelWeight ?? 1d,
                    savedParameter.BlendMarketWeight ?? 0d);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var raceSummaries = await RunWithHeartbeatAsync(
                report,
                $"Loading race details for {result.ValidationRaceIds.Count:N0} races",
                88,
                93,
                () => _repository.GetRaceSummaries(result.ValidationRaceIds),
                cancellationToken);
            var snapshot = await RunWithHeartbeatAsync(
                report,
                $"Building snapshot from {result.ValidationExamples.Count:N0} runner predictions",
                94,
                96,
                () => SimulatorSnapshotBuilder.Build(
                    result,
                    predictions,
                    raceSummaries,
                    savedParameter,
                    validationStart,
                    validationEnd,
                    windowMonths,
                    trainingRaceCount,
                    validationRaceCount,
                    source,
                    usedSavedModel),
                cancellationToken);

            var key = await RunWithHeartbeatAsync(
                report,
                "Persisting the snapshot",
                97,
                99,
                () => _store.Set(snapshot),
                cancellationToken);
            report(
                $"Snapshot ready: {snapshot.Summary.ValidationRaceCount:N0} races, " +
                $"{snapshot.Summary.RunnerCount:N0} runners",
                100);
            _logger.LogInformation(
                "Simulator snapshot {Key} ready: {Races} races, {Runners} runners, saved model: {Saved}.",
                key,
                snapshot.Summary.ValidationRaceCount,
                snapshot.Summary.RunnerCount,
                usedSavedModel);
            return (true, null, key);
        }

        private MLParameter BuildParameter(MLParameter savedParameter)
        {
            return new MLParameter
            {
                Units = MLParameterValidator.EnsureUnits(savedParameter.Units, 0),
                Dropout = MLParameterValidator.EnsureDropout(savedParameter.Dropout, 0),
                Layers = MLParameterValidator.EnsureLayers(savedParameter.Layers, 0),
                LearningRate = MLParameterValidator.EnsureLearningRate(savedParameter.LearningRate, 0.005),
                Epochs = savedParameter.BestEpoch.HasValue
                    ? Math.Max(1, savedParameter.BestEpoch.Value + 1)
                    : MLParameterValidator.EnsurePositive(savedParameter.Epochs, 12),
                BatchSize = MLParameterValidator.EnsurePositive(savedParameter.BatchSize, 500),
                Objective = savedParameter.Objective ?? "Binary",
                MarketOffsetMode = savedParameter.MarketOffsetMode ?? "Logit",
                MarketBlind = savedParameter.MarketBlind ?? false,
                BlendModelWeight = savedParameter.BlendModelWeight ?? 1d,
                BlendMarketWeight = savedParameter.BlendMarketWeight ?? 0d,
                Seed = savedParameter.Seed ?? _seed,
                RaceBatchSize = savedParameter.RaceBatchSize ?? _raceBatchSize,
                WinRateAlpha = savedParameter.WinRateAlpha ?? _winRateAlpha,
                WinRateBeta = savedParameter.WinRateBeta ?? _winRateBeta,
                Folds = 1
            };
        }

        private bool TryPredictWithSavedModel(
            TrainedModelRuntime runtime,
            string path,
            HyperparameterTrainer.TrainingDataset dataset,
            out HyperparameterTrainer.TrainingResult result,
            out IReadOnlyList<float> predictions)
        {
            result = new HyperparameterTrainer.TrainingResult();
            predictions = Array.Empty<float>();

            if (!runtime.MatchesFeatureSchema(dataset.FeatureKeys, dataset.FeatureDimensions))
            {
                _logger.LogInformation(
                    "Simulator will retrain: saved model feature schema does not match the current dataset.");
                return false;
            }

            var datasetMetadata = new FeatureMetadata
            {
                Keys = dataset.FeatureKeys,
                FeatureDimensions = dataset.FeatureDimensions,
                StringMaps = dataset.StringMaps
            };
            var datasetSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(datasetMetadata);
            var models = runtime.Model.Members is { Count: > 0 }
                ? runtime.Model.Members
                : new List<TrainedModel> { runtime.Model };
            foreach (var model in models)
            {
                if (!string.IsNullOrWhiteSpace(model.FeatureSchemaHash) &&
                    !string.Equals(
                        model.FeatureSchemaHash,
                        datasetSchemaHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogInformation(
                        "Simulator will retrain: saved model categorical feature maps do not match the current dataset.");
                    return false;
                }
            }

            var examples = new List<HyperparameterTrainer.RunnerExample>();
            var raceIds = new List<int>();
            var probabilities = new List<float>();
            // A validation-only dataset keeps its encoded races in
            // TrainingRaces because LoadEncodedTrainingDataset treats the
            // included ids as its training view. A full train/validation
            // dataset exposes the held-out window through ValidationRaces.
            var scoringRaces = dataset.ValidationRaces.Count > 0
                ? dataset.ValidationRaces
                : dataset.TrainingRaces;
            foreach (var race in scoringRaces)
            {
                if (!runtime.TryPredictEncodedRace(race.Runners, out var raceProbabilities) ||
                    raceProbabilities.Length != race.Runners.Count)
                {
                    _logger.LogInformation(
                        "Simulator will retrain: saved model could not score race {RaceId}.",
                        race.RaceId);
                    return false;
                }

                for (int i = 0; i < race.Runners.Count; i++)
                {
                    var example = race.Runners[i];
                    examples.Add(example);
                    raceIds.Add(race.RaceId);
                    probabilities.Add((float)raceProbabilities[i]);
                }
            }

            result = new HyperparameterTrainer.TrainingResult
            {
                Objective = runtime.Model.Objective,
                ValidationPredictions = probabilities,
                ValidationLabels = examples.Select(example => example.Label).ToList(),
                ValidationRaceIds = raceIds,
                ValidationExamples = examples,
                ModelArtifactFileName = System.IO.Path.GetFileName(path),
                FeatureSchemaHash = runtime.Model.FeatureSchemaHash
            };
            predictions = probabilities;
            return true;
        }

        /// <summary>
        /// Runs a synchronous, CPU-heavy stage on the thread pool while
        /// reporting elapsed-time heartbeats. Without this, encoding a large
        /// history or training a replica leaves the progress bar frozen on its
        /// previous milestone for minutes.
        /// </summary>
        private static async Task<T> RunWithHeartbeatAsync<T>(
            Action<string, int?> report,
            string message,
            int startProgress,
            int endProgress,
            Func<T> work,
            CancellationToken cancellationToken)
        {
            report(message, startProgress);
            using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var heartbeat = RunProgressHeartbeatAsync(
                report,
                message,
                startProgress,
                endProgress,
                heartbeatCts.Token);
            try
            {
                return await Task.Run(work, cancellationToken);
            }
            finally
            {
                heartbeatCts.Cancel();
                try
                {
                    await heartbeat;
                }
                catch (OperationCanceledException)
                {
                    // Expected when the stage finishes or the job is cancelled.
                }
            }
        }

        private static async Task RunProgressHeartbeatAsync(
            Action<string, int?> report,
            string message,
            int startProgress,
            int endProgress,
            CancellationToken cancellationToken)
        {
            var stopwatch = Stopwatch.StartNew();
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
                    var elapsed = stopwatch.Elapsed;
                    var progress = Math.Min(
                        endProgress,
                        startProgress + (int)(elapsed.TotalSeconds / 5));
                    report($"{message} ({FormatElapsed(elapsed)})", progress);
                }
            }
            catch (OperationCanceledException)
            {
                // Normal completion path.
            }
            finally
            {
                stopwatch.Stop();
            }
        }

        private static string FormatElapsed(TimeSpan elapsed) =>
            elapsed.TotalMinutes >= 1
                ? $"{elapsed.TotalMinutes:0.0} min elapsed"
                : $"{elapsed.TotalSeconds:0} s elapsed";

        private int CountEncodedRunnerRows(DateTime startInclusive, DateTime endInclusive)
        {
            if (endInclusive < startInclusive)
            {
                return 0;
            }

            return _repository.CountRunnerRowsBetweenDates(
                startInclusive,
                endInclusive,
                _requirePreOffPrice,
                requireMarketPrice: !_keepUnpricedRunners);
        }

        private string BuildRunnerLimitError(
            int rowCount,
            DateTime validationStart,
            DateTime? cutoff,
            DateTime latestRaceDate)
        {
            var cutoffHint = cutoff.HasValue && cutoff.Value.Date < latestRaceDate.Date
                ? $" Start the window after {cutoff.Value:yyyy-MM-dd} so the active model can score it directly, or raise"
                : " Raise";
            return
                $"This window needs {rowCount:N0} runner rows to retrain before " +
                $"{validationStart:yyyy-MM-dd}, above the safety limit of {_maxRunners:N0}." +
                $"{cutoffHint} Training:SimulatorMaxRunners in appsettings.";
        }

        private List<int> GetRaceIds(DateTime startInclusive, DateTime endInclusive)
        {
            return _requirePreOffPrice
                ? _repository.GetRaceIdsWithOpeningPrice(startInclusive, endInclusive)
                : _repository.GetRaceIdsBetweenDates(startInclusive, endInclusive);
        }
    }
}
