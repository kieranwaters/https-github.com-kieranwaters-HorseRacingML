using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.Models;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.ML;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Runs the custom walk-forward training pipeline and the chronological
    /// TrainAI ensemble pipeline. Extracted from HyperparameterController so the
    /// controller and background job handlers/CLI share one implementation
    /// without constructing an MVC controller to run training.
    /// </summary>
    public sealed class TrainingOrchestrationService
    {
        private readonly RacingRepository _repository;
        private readonly HyperparameterTrainer _trainer;
        private readonly ILogger<TrainingOrchestrationService> _logger;
        private readonly BettingSimulatorStore _simulatorStore;

        private readonly decimal? _maxKellyFraction;
        private readonly decimal _commissionRate;
        private readonly bool _requireMarketEdge;
        private readonly bool _useMarketBlend;
        private readonly int _maxParallelTrials;
        private readonly DateTime _minimumMarketRaceDate;
        private readonly double _devFraction;
        private readonly double _testFraction;
        private readonly string _objective;
        private readonly string _marketOffsetMode;
        private readonly bool _marketBlind;
        private readonly double _minimumBlendImprovement;
        private readonly int _raceBatchSize;
        private readonly int _seed;
        private readonly int _seedCount;
        private readonly int _ensembleSize;
        private readonly string _ensembleCombination;
        private readonly int _marketBlindEnsembleMembers;
        private readonly bool _lightGbmEnsembleMember;
        private readonly int _lightGbmIterations;
        private readonly double _winRateAlpha;
        private readonly double _winRateBeta;
        private readonly bool _keepUnpricedRunners;
        private readonly bool _requirePreOffPrice;

        public TrainingOrchestrationService(
            RacingRepository repository,
            HyperparameterTrainer trainer,
            IConfiguration configuration,
            ILogger<TrainingOrchestrationService> logger,
            BettingSimulatorStore simulatorStore)
        {
            _repository = repository;
            _trainer = trainer;
            _logger = logger;
            _simulatorStore = simulatorStore;
            // Single source of defaults: TrainingOptions/BettingOptions mirror
            // appsettings.json, so a missing key can no longer silently fall
            // back to a divergent hard-coded value.
            var training = TrainingOptions.Bind(configuration);
            var betting = BettingOptions.Bind(configuration);
            var trainingErrors = training.Validate().ToList();
            if (trainingErrors.Count > 0)
            {
                throw new InvalidOperationException(
                    "Invalid Training configuration: " + string.Join("; ", trainingErrors));
            }

            _maxKellyFraction = betting.MaxKellyFraction;
            _commissionRate = Math.Clamp(betting.CommissionRate, 0m, 1m);
            _requireMarketEdge = training.RequireMarketEdge;
            _useMarketBlend = training.UseMarketBlend;
            _maxParallelTrials = Math.Max(1, training.MaxParallelTrials);
            _minimumMarketRaceDate = training.MinimumMarketRaceDate ?? training.MinimumRaceDate;
            _devFraction = Math.Clamp(training.DevFraction, 0.01, 0.40);
            _testFraction = Math.Clamp(training.TestFraction, 0.01, 0.40);
            _objective = training.Objective;
            _marketOffsetMode = HyperparameterTrainer.NormalizeOffsetMode(training.MarketOffsetMode);
            _marketBlind = training.MarketBlind;
            _minimumBlendImprovement = Math.Max(0d, training.MinimumBlendLogLossImprovement);
            _raceBatchSize = Math.Max(1, training.RaceBatchSize);
            _seed = training.Seed;
            _seedCount = Math.Max(1, training.SeedCount);
            _ensembleSize = Math.Clamp(training.EnsembleSize, 1, 10);
            _ensembleCombination = string.Equals(
                training.EnsembleCombination?.Trim(),
                TrainedModel.GeometricEnsembleCombination,
                StringComparison.OrdinalIgnoreCase)
                ? TrainedModel.GeometricEnsembleCombination
                : TrainedModel.ArithmeticEnsembleCombination;
            _marketBlindEnsembleMembers = Math.Clamp(training.MarketBlindEnsembleMembers, 0, 5);
            _lightGbmEnsembleMember = training.LightGbmEnsembleMember;
            _lightGbmIterations = Math.Clamp(training.LightGbmIterations, 10, 2000);
            _winRateAlpha = training.WinRateAlpha;
            _winRateBeta = training.WinRateBeta;
            _keepUnpricedRunners = training.KeepUnpricedRunners;
            _requirePreOffPrice = training.RequirePreOffPrice;
        }

        /// <summary>
        /// Optional progress callback wired by background job handlers to the
        /// job's Report callback so training milestones reach the Jobs page.
        /// </summary>
        public Action<string, int?>? ProgressSink { get; set; }

        /// <summary>
        /// True when the most recent training call produced a saved model.
        /// </summary>
        public bool LastTrainingRunSucceeded { get; private set; }

        private void LogProgress(string message)
        {
            _logger.LogInformation("{Message}", message);
            ProgressSink?.Invoke(message, null);
        }

        private List<int> GetTrainingRaceIds(DateTime startInclusive, DateTime endInclusive)
        {
            return _requirePreOffPrice
                ? _repository.GetRaceIdsWithOpeningPrice(startInclusive, endInclusive)
                : _repository.GetRaceIdsBetweenDates(startInclusive, endInclusive);
        }

        private float[] CombineEnsemblePredictions(
            IReadOnlyList<IReadOnlyList<float>> memberPredictions,
            IReadOnlyList<int> raceIds)
        {
            var combined = string.Equals(
                _ensembleCombination,
                TrainedModel.ArithmeticEnsembleCombination,
                StringComparison.OrdinalIgnoreCase)
                ? RaceMetrics.AverageProbabilities(memberPredictions, raceIds)
                : RaceMetrics.AverageLogProbabilities(memberPredictions, raceIds);
            return RaceMetrics.ApplyProbabilityExponent(
                combined,
                raceIds,
                TrainedModel.DefaultProbabilityExponent);
        }

        private static RaceEvaluationMetrics ComputeFinalPricedRaceMetrics(
            HyperparameterTrainer.TrainingResult result)
        {
            double exponent = HyperparameterTrainer.ResolveFinalProbabilityExponent(result);
            var predictions = Math.Abs(exponent - 1d) < 1e-12
                ? result.ValidationPredictions
                : RaceMetrics.ApplyProbabilityExponent(
                    result.ValidationPredictions,
                    result.ValidationRaceIds,
                    exponent);
            return ComputePricedRaceMetrics(
                predictions,
                result.ValidationLabels,
                result.ValidationRaceIds,
                result.ValidationExamples);
        }

        private static float[] ApplyFinalEnsembleExponent(
            float[] combinedPredictions,
            IReadOnlyList<int> raceIds)
        {
            return RaceMetrics.ApplyProbabilityExponent(
                combinedPredictions,
                raceIds,
                TrainedModel.DefaultProbabilityExponent);
        }

        private static MLParameter CloneParameter(MLParameter source, int seed)
            => MLParameterCloner.CloneParameter(source, seed);

        private static RaceEvaluationMetrics ComputePricedRaceMetrics(
            HyperparameterTrainer.TrainingResult result)
        {
            return ComputePricedRaceMetrics(
                result.ValidationPredictions,
                result.ValidationLabels,
                result.ValidationRaceIds,
                result.ValidationExamples);
        }

        private static RaceEvaluationMetrics ComputePricedRaceMetrics(
            IReadOnlyList<float> predictions,
            IReadOnlyList<float> labels,
            IReadOnlyList<int> raceIds,
            IReadOnlyList<HyperparameterTrainer.RunnerExample> examples)
        {
            int count = Math.Min(
                predictions.Count,
                Math.Min(labels.Count, Math.Min(raceIds.Count, examples.Count)));
            var pricedPredictions = new List<float>(count);
            var pricedLabels = new List<float>(count);
            var pricedRaceIds = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                if (!examples[i].HasMarketPrice)
                {
                    continue;
                }

                pricedPredictions.Add(predictions[i]);
                pricedLabels.Add(labels[i]);
                pricedRaceIds.Add(raceIds[i]);
            }

            return RaceMetrics.Compute(pricedRaceIds, pricedPredictions, pricedLabels);
        }

        private RaceEvaluationMetrics ComputeMarketMetrics(
            IReadOnlyList<HyperparameterTrainer.RunnerExample>? examples)
        {
            if (examples is null || examples.Count == 0)
            {
                return RaceEvaluationMetrics.Empty;
            }

            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();

            foreach (var race in examples.GroupBy(e => e.RaceId))
            {
                foreach (var entry in race)
                {
                    if (!entry.StartingPriceDecimal.HasValue ||
                        entry.StartingPriceDecimal.Value <= 1m)
                    {
                        continue;
                    }

                    decimal odds = BettingMath.CalculateEffectiveDecimalOdds(
                        entry.StartingPriceDecimal.Value,
                        _commissionRate);
                    if (odds <= 1m)
                    {
                        continue;
                    }

                    predictions.Add((float)(1.0 / (double)odds));
                    labels.Add(entry.Label);
                    raceIds.Add(entry.RaceId);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private sealed class ModelCandidate
        {
            public MLParameter Model { get; init; } = new();
            public HyperparameterTrainer.TrainingResult Result { get; init; } = null!;
            public double SelectionScore { get; init; }
        }
        public async Task RunCustomTrainingAsync(MLParameterBatch batch, CancellationToken cancellationToken = default)
        {
            LastTrainingRunSucceeded = false;

            await Task.Run(() =>
            {
                var parameters = batch.Parameters ?? new List<MLParameter>();
                _logger.LogInformation(
                    "Custom training started for {ParameterSetCount} parameter set(s).",
                    parameters.Count);
                LogProgress($"[Hyperparameter] Starting custom run for {parameters.Count} parameter set(s).");
                if (_maxParallelTrials > 1)
                {
                    LogProgress(
                        $"[Hyperparameter] MaxParallelTrials={_maxParallelTrials}. If TensorFlow.NET reports graph/session errors, set Training:MaxParallelTrials back to 1.");
                }

                // Optional single-split mode: train on everything before the
                // requested date, validate once on races from that date onward.
                // This is the "only test the last two years" equivalent of
                // running just the final walk-forward fold.
                bool singleSplit = batch.ValidationStartDate.HasValue;
                DateTime validationStart = batch.ValidationStartDate?.Date ?? default;
                if (singleSplit &&
                    (validationStart <= _minimumMarketRaceDate.Date || validationStart >= DateTime.Today))
                {
                    LogProgress(
                        $"[Hyperparameter] Validation start {validationStart:yyyy-MM-dd} must be after {_minimumMarketRaceDate:yyyy-MM-dd} and before today; nothing to train.");
                    return;
                }

                HyperparameterTrainer.TrainingDataset? dataset = null;
                if (!singleSplit)
                {
                    var pricedRaceIds = GetTrainingRaceIds(_minimumMarketRaceDate, DateTime.Today);
                    if (pricedRaceIds.Count == 0)
                    {
                        LogProgress(
                            $"[Hyperparameter] No eligible races were found on or after {_minimumMarketRaceDate:yyyy-MM-dd}; nothing to train on.");
                        return;
                    }

                    // The full history is still replayed for the rolling feature
                    // state; only eligible race rows are returned. Build the
                    // feature schema from the earliest fold's training slice so
                    // categorical maps and missing-indicator dimensions cannot
                    // be influenced by later validation folds.
                    int metadataFoldDivisor = parameters.Count == 0
                        ? 2
                        : parameters.Max(parameter => Math.Max(2, parameter.Folds));
                    int metadataRaceCount = Math.Max(1, pricedRaceIds.Count / metadataFoldDivisor);
                    var metadataRaceIds = new HashSet<int>(
                        pricedRaceIds.Take(metadataRaceCount));
                    dataset = _trainer.LoadEncodedTrainingDataset(
                        new HashSet<int>(pricedRaceIds),
                        requireMarketPrice: !_keepUnpricedRunners,
                        metadataRaceIds: metadataRaceIds,
                        marketBlind: _marketBlind);
                    if (dataset.Races.Count == 0 || dataset.RowCount == 0)
                    {
                        LogProgress("[Hyperparameter] No usable races remained after filtering; nothing to train on.");
                        return;
                    }

                    long encodedBytes = (long)dataset.RowCount * dataset.FeatureCount * sizeof(float);
                    LogProgress(
                        $"[Hyperparameter] Dataset prepared with {dataset.Races.Count} eligible races (from {_minimumMarketRaceDate:yyyy-MM-dd}), {dataset.RowCount} runner rows, {dataset.FeatureCount} features (~{encodedBytes / (1024d * 1024d * 1024d):F1} GiB encoded).");
                }

                var runs = new List<ModelRun>();
                for (int i = 0; i < parameters.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var model = parameters[i];
                    if (!singleSplit)
                    {
                        if (model.Folds <= 0)
                        {
                            LogProgress($"[Hyperparameter] Skipped model {i + 1} due to invalid fold count {model.Folds}.");
                            continue;
                        }

                        if (model.Folds < 2)
                        {
                            LogProgress($"[Hyperparameter] Forcing at least 2 folds for model {i + 1}; a single fold would train and validate on the same races.");
                            model.Folds = 2;
                        }
                    }

                    model.RunDate = DateTime.UtcNow;
                    model.EarliestTrainingDate ??= _repository.GetEarliestRaceDateBetween(_minimumMarketRaceDate, DateTime.Today);
                    model.Objective ??= _objective;
                    model.RaceBatchSize ??= _raceBatchSize;
                    model.Seed ??= _seed;
                    model.WinRateAlpha ??= _winRateAlpha;
                    model.WinRateBeta ??= _winRateBeta;
                    runs.Add(new ModelRun(model, i + 1) { SingleSplit = singleSplit });
                }

                if (singleSplit)
                {
                    var trainingRaceList = GetTrainingRaceIds(_minimumMarketRaceDate, validationStart.AddDays(-1));
                    var validationRaceList = GetTrainingRaceIds(validationStart, DateTime.Today);
                    if (trainingRaceList.Count == 0 || validationRaceList.Count == 0)
                    {
                        LogProgress(
                            $"[Hyperparameter] Date split {_minimumMarketRaceDate:yyyy-MM-dd}..{validationStart.AddDays(-1):yyyy-MM-dd} train / {validationStart:yyyy-MM-dd}..{DateTime.Today:yyyy-MM-dd} validation has an empty side; nothing to train.");
                        return;
                    }

                    var trainingRaceIds = new HashSet<int>(trainingRaceList);
                    var validationRaceIds = new HashSet<int>(validationRaceList);
                    var splitRaceIds = new HashSet<int>(trainingRaceIds);
                    splitRaceIds.UnionWith(validationRaceIds);

                    var splitSource = _trainer.LoadEncodedTrainingDataset(
                        splitRaceIds,
                        requireMarketPrice: !_keepUnpricedRunners,
                        metadataRaceIds: trainingRaceIds,
                        marketBlind: _marketBlind);
                    var splitDataset = HyperparameterTrainer.SplitDataset(
                        splitSource,
                        trainingRaceIds,
                        validationRaceIds);
                    if (splitDataset.TrainingRaces.Count == 0 || splitDataset.ValidationRaces.Count == 0)
                    {
                        LogProgress("[Hyperparameter] Date split was empty after encoding; nothing to train.");
                        return;
                    }

                    var trainingStart = _repository.GetRaceDate(trainingRaceList[0]);
                    var trainingEnd = _repository.GetRaceDate(trainingRaceList[^1]);
                    var validationEnd = _repository.GetRaceDate(validationRaceList[^1]);
                    LogProgress(
                        $"[Hyperparameter] Single date split: {splitDataset.TrainingRaces.Count} training races before {validationStart:yyyy-MM-dd}, {splitDataset.ValidationRaces.Count} validation races from {validationStart:yyyy-MM-dd}.");

                    foreach (var run in runs)
                    {
                        run.TrainingStartDate = trainingStart;
                        run.TrainingEndDate = trainingEnd;
                        run.ValidationStartDate = validationStart;
                        run.ValidationEndDate = validationEnd;
                        run.TrainingRaceCount = splitDataset.TrainingRaces.Count;
                        run.ValidationRaceCount = splitDataset.ValidationRaces.Count;
                        run.Model.EarliestTrainingDate ??= trainingStart;
                    }

                    if (_maxParallelTrials <= 1)
                    {
                        foreach (var run in runs)
                        {
                            TrainModelFold(run, 0, 1, splitDataset, cancellationToken, singleSplit: true);
                        }
                    }
                    else
                    {
                        Parallel.ForEach(
                            runs,
                            new ParallelOptions
                            {
                                MaxDegreeOfParallelism = _maxParallelTrials,
                                CancellationToken = cancellationToken
                            },
                            run => TrainModelFold(run, 0, 1, splitDataset, cancellationToken, singleSplit: true));
                    }
                }
                else
                {
                    foreach (var group in runs.GroupBy(run => run.Model.Folds).OrderBy(g => g.Key))
                    {
                        for (int fold = 1; fold < group.Key; fold++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var foldDataset = _trainer.BuildFoldTrainingDataset(dataset!, fold, group.Key);
                            var foldRuns = group.ToList();
                            if (_maxParallelTrials <= 1)
                            {
                                foreach (var run in foldRuns)
                                {
                                    TrainModelFold(run, fold, group.Key, foldDataset, cancellationToken);
                                }
                            }
                            else
                            {
                                Parallel.ForEach(
                                    foldRuns,
                                    new ParallelOptions
                                    {
                                        MaxDegreeOfParallelism = _maxParallelTrials,
                                        CancellationToken = cancellationToken
                                    },
                                    run => TrainModelFold(run, fold, group.Key, foldDataset, cancellationToken));
                            }
                        }
                    }
                }

                // Individual fold/model rows are inserted above as they finish.
                // Only the fold-average rows are inserted here.
                foreach (var run in runs.OrderBy(run => run.ModelIndex))
                {
                    if (run.SingleSplit)
                    {
                        continue;
                    }

                    run.AddAveragedRow();
                    foreach (var row in run.Rows)
                    {
                        _repository.InsertMLParameter(row);
                    }
                }

                LastTrainingRunSucceeded = true;
                _logger.LogInformation("Custom training finished.");
                LogProgress("[Hyperparameter] Custom run finished.");
            });

        }

        private sealed class ModelRun
        {
            public ModelRun(MLParameter model, int modelIndex)
            {
                Model = model;
                ModelIndex = modelIndex;
            }

            public MLParameter Model { get; }
            public int ModelIndex { get; }
            public bool SingleSplit { get; set; }
            public DateTime? TrainingStartDate { get; set; }
            public DateTime? TrainingEndDate { get; set; }
            public DateTime? ValidationStartDate { get; set; }
            public DateTime? ValidationEndDate { get; set; }
            public int TrainingRaceCount { get; set; }
            public int ValidationRaceCount { get; set; }
            public List<MLParameter> Rows { get; } = new();
            public List<HyperparameterTrainer.TrainingResult> Results { get; } = new();

            public void AddAveragedRow()
            {
                if (Results.Count == 0)
                {
                    return;
                }

                var first = Results.FirstOrDefault();
                var foldEpochs = Results
                    .Where(result => result.BestEpoch.HasValue)
                    .Select(result => result.BestEpoch!.Value)
                    .OrderBy(epoch => epoch)
                    .ToList();
                int? medianBestEpoch = foldEpochs.Count == 0
                    ? null
                    : foldEpochs[foldEpochs.Count / 2];
                Rows.Add(new MLParameter
                {
                    RunDate = Model.RunDate,
                    EarliestTrainingDate = Model.EarliestTrainingDate,
                    Units = Model.Units,
                    Dropout = Model.Dropout,
                    Layers = Model.Layers,
                    LearningRate = Model.LearningRate,
                    Epochs = Model.Epochs,
                    BatchSize = Model.BatchSize,
                    Folds = Model.Folds,
                    Fold = null,
                    TrainAccuracy = Results.Average(result => result.TrainAccuracy),
                    TrainLoss = Results.Average(result => result.TrainLoss),
                    TrainBrier = Results.Average(result => result.TrainBrier),
                    ValidationAccuracy = Results.Average(result => result.ValidationAccuracy),
                    ValidationLoss = Results.Average(result => result.ValidationLoss),
                    ValidationBrier = Results.Average(result => result.ValidationBrier),
                    DevAccuracy = Results.Average(result => result.ValidationAccuracy),
                    DevLoss = Results.Average(result => result.ValidationLoss),
                    DevBrier = Results.Average(result => result.ValidationBrier),
                    DevRaceLogLoss = Results.Average(result => result.ValidationRaceLogLoss),
                    DevTop3Accuracy = Results.Average(result => result.ValidationTop3Accuracy),
                    DevTemperature = Results.Average(result => result.ValidationTemperature),
                    Objective = first?.Objective ?? Model.Objective,
                    NormalizationMode = first?.NormalizationMode,
                    MarketOffsetScale = Results.Average(result => result.MarketOffsetScale),
                    BestEpoch = medianBestEpoch,
                    Seed = Model.Seed,
                    RaceBatchSize = Model.RaceBatchSize,
                    WinRateAlpha = Model.WinRateAlpha,
                    WinRateBeta = Model.WinRateBeta,
                    SelectedOn = "FoldAverage",
                    IsActive = false
                });
            }
        }

        private void TrainModelFold(
            ModelRun run,
            int foldIndex,
            int foldCount,
            HyperparameterTrainer.TrainingDataset foldDataset,
            CancellationToken cancellationToken = default,
            bool singleSplit = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var model = run.Model;
            LogProgress(singleSplit
                ? $"[Hyperparameter]  Model {run.ModelIndex} single date split - training in progress..."
                : $"[Hyperparameter]  Model {run.ModelIndex} walk-forward fold {foldIndex + 1}/{foldCount} - training in progress...");
            var result = _trainer.Train(
                model,
                foldIndex,
                foldCount,
                foldDataset,
                persistWeights: false,
                cancellationToken: cancellationToken);
            LogProgress(singleSplit
                ? $"[Hyperparameter]  Model {run.ModelIndex} single date split complete. Train acc: {result.TrainAccuracy:F4}, val acc: {result.ValidationAccuracy:F4}."
                : $"[Hyperparameter]  Model {run.ModelIndex} fold {foldIndex + 1}/{foldCount} complete. Train acc: {result.TrainAccuracy:F4}, val acc: {result.ValidationAccuracy:F4}.");

            run.Results.Add(result);
            var row = new MLParameter
            {
                RunDate = model.RunDate,
                EarliestTrainingDate = model.EarliestTrainingDate,
                Units = model.Units,
                Dropout = model.Dropout,
                Layers = model.Layers,
                LearningRate = model.LearningRate,
                Epochs = model.Epochs,
                BatchSize = model.BatchSize,
                Folds = singleSplit ? 1 : model.Folds,
                Fold = singleSplit ? (int?)null : foldIndex + 1,
                TrainAccuracy = result.TrainAccuracy,
                TrainLoss = result.TrainLoss,
                TrainBrier = result.TrainBrier,
                ValidationAccuracy = result.ValidationAccuracy,
                ValidationLoss = result.ValidationLoss,
                ValidationBrier = result.ValidationBrier,
                DevAccuracy = result.ValidationAccuracy,
                DevLoss = result.ValidationLoss,
                DevBrier = result.ValidationBrier,
                DevRaceLogLoss = result.ValidationRaceLogLoss,
                DevTop3Accuracy = result.ValidationTop3Accuracy,
                DevTemperature = result.ValidationTemperature,
                Objective = result.Objective,
                NormalizationMode = result.NormalizationMode,
                MarketOffsetScale = result.MarketOffsetScale,
                BestEpoch = result.BestEpoch,
                Seed = result.Seed,
                RaceBatchSize = model.RaceBatchSize,
                WinRateAlpha = model.WinRateAlpha,
                WinRateBeta = model.WinRateBeta,
                TrainingStartDate = run.TrainingStartDate,
                TrainingEndDate = run.TrainingEndDate,
                DevStartDate = run.ValidationStartDate,
                DevEndDate = run.ValidationEndDate,
                TrainingRaceCount = run.TrainingRaceCount,
                DevRaceCount = run.ValidationRaceCount,
                TrainingRowCount = result.TrainingPredictions.Count,
                DevRowCount = result.ValidationExamples.Count,
                SelectedOn = singleSplit ? "DateSplit" : "Fold",
                IsActive = false
            };

            // Persist as soon as this model/fold finishes so partial results
            // survive a long sweep or a later model failing.
            var rowId = _repository.InsertMLParameter(row);
            LogProgress(singleSplit
                ? $"[Hyperparameter] Completed model {run.ModelIndex} single date split; saved MLParameters row {rowId}."
                : $"[Hyperparameter] Completed model {run.ModelIndex} fold {foldIndex + 1}/{foldCount}; saved MLParameters row {rowId}.");
        }

        public async Task RunTrainAIAsync(MLParameterBatch batch, CancellationToken cancellationToken = default)
        {
            LastTrainingRunSucceeded = false;

            await Task.Run(() =>
            {
                var parameters = batch.Parameters ?? new List<MLParameter>();
                _logger.LogInformation(
                    "Train AI started for {ParameterSetCount} parameter set(s).",
                    parameters.Count);
                LogProgress($"[TrainAI] Starting training run for {parameters.Count} parameter set(s).");

                var allRaceIds = GetTrainingRaceIds(_minimumMarketRaceDate, DateTime.Today);
                if (allRaceIds.Count < 5)
                {
                    LogProgress(
                        $"[TrainAI] Not enough eligible races on or after {_minimumMarketRaceDate:yyyy-MM-dd} to create train/dev/test splits.");
                    return;
                }

                int testCount = Math.Max(1, (int)Math.Round(allRaceIds.Count * _testFraction));
                int devCount = Math.Max(1, (int)Math.Round(allRaceIds.Count * _devFraction));
                if (testCount + devCount >= allRaceIds.Count)
                {
                    devCount = Math.Max(1, (allRaceIds.Count - testCount) / 2);
                }
                if (testCount + devCount >= allRaceIds.Count)
                {
                    LogProgress("[TrainAI] Unable to create non-empty train/dev/test splits.");
                    return;
                }

                int testStartIndex = allRaceIds.Count - testCount;
                int devStartIndex = testStartIndex - devCount;
                var testRaceIds = new HashSet<int>(allRaceIds.Skip(testStartIndex));
                var devRaceIds = new HashSet<int>(allRaceIds.Skip(devStartIndex).Take(devCount));
                var trainingRaceIds = new HashSet<int>(allRaceIds.Take(devStartIndex));
                var trainDevRaceIds = new HashSet<int>(trainingRaceIds);
                trainDevRaceIds.UnionWith(devRaceIds);
                var allIncluded = new HashSet<int>(allRaceIds);

                LogProgress(
                    $"[TrainAI] Chronological split: {trainingRaceIds.Count} train races, {devRaceIds.Count} dev races, {testRaceIds.Count} test races.");

                // Build encoded features once. The feature schema is derived from
                // the training races only, so dev/test category values cannot
                // influence the model's columns.
                var full = _trainer.LoadEncodedTrainingDataset(
                    allIncluded,
                    includeIdentifiers: true,
                    requireMarketPrice: !_keepUnpricedRunners,
                    metadataRaceIds: trainingRaceIds,
                    marketBlind: _marketBlind);
                var devView = HyperparameterTrainer.SplitDataset(full, trainingRaceIds, devRaceIds);
                var testView = HyperparameterTrainer.SplitDataset(full, trainDevRaceIds, testRaceIds);

                int trainRows = devView.TrainingRaces.Sum(r => r.Runners.Count);
                int devRows = devView.ValidationRaces.Sum(r => r.Runners.Count);
                int testRows = testView.ValidationRaces.Sum(r => r.Runners.Count);
                LogProgress(
                    $"[TrainAI] Market window starts {_minimumMarketRaceDate:yyyy-MM-dd}; rows: train={trainRows}, dev={devRows}, test={testRows} ({(_keepUnpricedRunners ? "all runners included, unpriced marked missing" : "unpriced runners excluded")}).");

                if (trainRows == 0 || devRows == 0 || testRows == 0)
                {
                    LogProgress("[TrainAI] A train/dev/test split was empty after filtering; existing weights were left unchanged.");
                    return;
                }

                DateTime? trainStart = allRaceIds.Count > 0 ? _repository.GetRaceDate(allRaceIds[0]) : null;
                DateTime? trainEnd = devStartIndex > 0 ? _repository.GetRaceDate(allRaceIds[devStartIndex - 1]) : null;
                DateTime? devStart = devCount > 0 ? _repository.GetRaceDate(allRaceIds[devStartIndex]) : null;
                DateTime? devEnd = devCount > 0 ? _repository.GetRaceDate(allRaceIds[testStartIndex - 1]) : null;
                DateTime? testStart = testCount > 0 ? _repository.GetRaceDate(allRaceIds[testStartIndex]) : null;
                DateTime? testEnd = testCount > 0 ? _repository.GetRaceDate(allRaceIds[^1]) : null;

                int modelIndex = 0;
                int totalRuns = parameters.Count * _seedCount;
                MLParameter? bestModel = null;
                HyperparameterTrainer.TrainingResult? bestResult = null;
                ModelCandidate? bestCandidate = null;
                MarketBlendParameters? bestBlend = null;
                MarketBlendParameters? bestFairMarket = null;
                var candidates = new List<ModelCandidate>();
                double bestSelectionScore = double.MaxValue;
                double bestDevMarketLogLoss = 0;
                double bestDevMarketBrier = double.MaxValue;

                foreach (var parameter in parameters)
                {
                    for (int seedIndex = 0; seedIndex < _seedCount; seedIndex++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        modelIndex++;
                        var model = CloneParameter(parameter, _seed + seedIndex);
                        model.RunDate = DateTime.UtcNow;
                        model.EarliestTrainingDate ??= trainStart;
                        model.Folds = 1;
                        model.Fold = null;
                        model.Objective ??= _objective;
                        model.MarketOffsetMode ??= _marketOffsetMode;
                        model.MarketBlind ??= _marketBlind;
                        model.RaceBatchSize ??= _raceBatchSize;
                        model.WinRateAlpha ??= _winRateAlpha;
                        model.WinRateBeta ??= _winRateBeta;
                        model.NormalizationMode ??= string.Equals(model.Objective, "Binary", StringComparison.OrdinalIgnoreCase)
                            ? "PerRaceNormalized"
                            : "PerRaceSoftmax";
                        model.FeatureBlocks ??= FeatureBlockNames.Format(_trainer.EnabledFeatureBlocks);

                        LogProgress(
                            $"[TrainAI] Starting model {modelIndex}/{totalRuns} (seed {model.Seed}, {model.Objective}, offset: {model.MarketOffsetMode}, blind: {model.MarketBlind}, layers: {model.Layers}, units: {model.Units}, dropout: {model.Dropout}, lr: {model.LearningRate}).");

                        var result = _trainer.Train(
                            model,
                            0,
                            1,
                            devView,
                            persistWeights: false,
                            earlyStopOnValidation: true,
                            cancellationToken: cancellationToken);
                        var devMarket = ComputeMarketMetrics(result.ValidationExamples);
                        double devMarketLogLoss = devMarket.RunnerLogLoss;
                        double devMarketBrier = devMarket.Brier;
                        var devModelMetrics = ComputeFinalPricedRaceMetrics(result);
                        bool isRaceSoftmax = string.Equals(result.Objective, "RaceSoftmax", StringComparison.OrdinalIgnoreCase);

                        // The fair baseline uses the same no-vig probabilities the
                        // model sees, and the blend gate asks whether adding the
                        // model improves that baseline. Closing SP remains a
                        // separate, harder benchmark.
                        MarketBlendMetrics? devFairMarketRaw = null;
                        MarketBlendParameters? devFairMarket = null;
                        MarketBlendParameters? devBlend = null;
                        if (isRaceSoftmax && result.ValidationExamples.Count > 0)
                        {
                            // No fitting here: the raw no-vig market is the
                            // honest comparator for the model. The fitted
                            // market-only blend is kept as a diagnostic only.
                            devFairMarketRaw = MarketBlendCalibration.Evaluate(
                                result.ValidationPredictions,
                                result.ValidationLabels,
                                result.ValidationRaceIds,
                                result.ValidationExamples,
                                0d,
                                1d);
                            if (_useMarketBlend)
                            {
                                devFairMarket = MarketBlendCalibration.FitMarketOnly(
                                    result.ValidationPredictions,
                                    result.ValidationLabels,
                                    result.ValidationRaceIds,
                                    result.ValidationExamples);
                                devBlend = MarketBlendCalibration.Fit(
                                    result.ValidationPredictions,
                                    result.ValidationLabels,
                                    result.ValidationRaceIds,
                                    result.ValidationExamples);
                            }
                        }

                        model.TrainAccuracy = result.TrainAccuracy;
                        model.TrainLoss = result.TrainLoss;
                        model.TrainBrier = result.TrainBrier;
                        model.ValidationAccuracy = result.ValidationAccuracy;
                        model.ValidationLoss = result.ValidationLoss;
                        model.ValidationBrier = result.ValidationBrier;
                        model.DevAccuracy = result.ValidationAccuracy;
                        model.DevLoss = result.ValidationLoss;
                        model.DevBrier = result.ValidationBrier;
                        model.DevRaceLogLoss = devModelMetrics.RaceLogLoss;
                        model.DevTop3Accuracy = devModelMetrics.Top3Accuracy;
                        model.DevTemperature = result.ValidationTemperature;
                        model.DevMarketLogLoss = devMarketLogLoss;
                        model.DevMarketBrier = devMarketBrier;
                        model.DevMarketRaceLogLoss = devMarket.RaceLogLoss;
                        model.DevMarketTop1Accuracy = devMarket.Top1Accuracy;
                        model.DevMarketTop3Accuracy = devMarket.Top3Accuracy;
                        model.DevFairMarketLogLoss = devFairMarketRaw?.LogLoss;
                        model.DevFairMarketBrier = devFairMarketRaw?.Brier;
                        model.DevBlendLogLoss = devBlend?.Metrics.LogLoss;
                        model.DevBlendBrier = devBlend?.Metrics.Brier;
                        model.DevBlendRaceLogLoss = devBlend?.Metrics.RaceLogLoss;
                        model.BlendModelWeight = _useMarketBlend ? devBlend?.ModelWeight : 1.0;
                        model.BlendMarketWeight = _useMarketBlend ? devBlend?.MarketWeight : 0.0;
                        model.Objective = result.Objective;
                        model.NormalizationMode = result.NormalizationMode;
                        model.MarketOffsetScale = result.MarketOffsetScale;
                        model.MarketOffsetMode = result.MarketOffsetMode;
                        model.MarketBlind = result.MarketBlind;
                        model.BestEpoch = result.BestEpoch;
                        model.Seed = result.Seed;
                        model.TrainingStartDate = trainStart;
                        model.TrainingEndDate = trainEnd;
                        model.DevStartDate = devStart;
                        model.DevEndDate = devEnd;
                        model.TrainingRaceCount = trainingRaceIds.Count;
                        model.DevRaceCount = devRaceIds.Count;
                        model.TrainingRowCount = trainRows;
                        model.DevRowCount = devRows;

                        bool passedMarketGate;
                        double selectionScore;
                        if (isRaceSoftmax)
                        {
                            if (_useMarketBlend)
                            {
                                passedMarketGate = !_requireMarketEdge ||
                                    (devBlend is not null &&
                                     devFairMarket is not null &&
                                     devBlend.HasData &&
                                     devFairMarket.HasData &&
                                     devBlend.ModelWeight > 0.01d &&
                                     devBlend.Metrics.RaceLogLoss <
                                     devFairMarket.Metrics.RaceLogLoss - _minimumBlendImprovement);
                                selectionScore = devBlend?.Metrics.RaceLogLoss ?? double.MaxValue;
                            }
                            else
                            {
                                // Model-only selection, but still require an
                                // edge over the raw no-vig market. This is the
                                // prior the model actually sees, so it is the
                                // fairest gate. Closing SP remains a separate
                                // (harder) benchmark in the report.
                                passedMarketGate = !_requireMarketEdge ||
                                    (devFairMarketRaw is not null &&
                                     devModelMetrics.RaceLogLoss <
                                     devFairMarketRaw.RaceLogLoss - _minimumBlendImprovement);
                                selectionScore = devModelMetrics.RaceLogLoss;
                            }
                        }
                        else
                        {
                            passedMarketGate = !_requireMarketEdge || result.ValidationBrier < devMarketBrier;
                            selectionScore = result.ValidationBrier;
                        }

                        model.SelectedOn = passedMarketGate ? "Dev" : "MarketRejected";

                        _repository.InsertMLParameter(model);

                        var devPriced = HyperparameterTrainer.ComputePricedSubsetMetrics(result);
                        var blendText = devBlend is not null && devFairMarket is not null
                            ? $"blend race LL {devBlend.Metrics.RaceLogLoss:F4} (a={devBlend.ModelWeight:F2}, b={devBlend.MarketWeight:F2}) vs fair market {devFairMarket.Metrics.RaceLogLoss:F4}"
                            : "blend not fitted";
                        LogProgress(
                            $"[TrainAI] Model {modelIndex}: dev race LL {devModelMetrics.RaceLogLoss:F4} vs fair market {devFairMarketRaw?.RaceLogLoss:F4}, SP market {devMarket.RaceLogLoss:F4}; dev top1 {devModelMetrics.Top1Accuracy:P2} vs fair {devFairMarketRaw?.Top1Accuracy:P2} and SP {devMarket.Top1Accuracy:P2}; dev top3 {devModelMetrics.Top3Accuracy:P2} vs SP {devMarket.Top3Accuracy:P2}; dev Brier {result.ValidationBrier:F4}; temperature {result.ValidationTemperature:F2}, best epoch {result.BestEpoch}. {blendText}. Priced subset: acc {devPriced.Accuracy:P2}, log loss {devPriced.LogLoss:F4}, Brier {devPriced.Brier:F4} over {devPriced.RaceCount} races.");

                        if (result.ValidationExamples.Count == 0)
                        {
                            LogProgress("[TrainAI] No dev examples were produced; refusing to select this model.");
                            continue;
                        }

                        if (!passedMarketGate)
                        {
                            LogProgress(isRaceSoftmax
                                ? "[TrainAI] Dev race log loss did not beat the raw no-vig market baseline; model is recorded as MarketRejected and is not eligible for activation."
                                : "[TrainAI] Dev Brier did not beat the dev closing market baseline; model is recorded as MarketRejected and is not eligible for activation.");
                            continue;
                        }

                        var candidate = new ModelCandidate
                        {
                            Model = CloneParameter(model, model.Seed ?? _seed),
                            Result = result,
                            SelectionScore = selectionScore
                        };
                        candidates.Add(candidate);

                        if (selectionScore < bestSelectionScore)
                        {
                            bestModel = CloneParameter(model, model.Seed ?? _seed);
                            bestResult = result;
                            bestCandidate = candidate;
                            bestBlend = devBlend;
                            bestFairMarket = devFairMarketRaw is null
                                ? null
                                : new MarketBlendParameters
                                {
                                    ModelWeight = 0d,
                                    MarketWeight = 1d,
                                    Metrics = devFairMarketRaw
                                };
                            bestSelectionScore = selectionScore;
                            bestDevMarketLogLoss = devMarketLogLoss;
                            bestDevMarketBrier = devMarketBrier;
                            LogProgress(isRaceSoftmax
                                ? $"[TrainAI] Model {modelIndex} is the best dev model so far (race LL {bestSelectionScore:F4} vs fair {devFairMarketRaw?.RaceLogLoss:F4})."
                                : $"[TrainAI] Model {modelIndex} is the best dev model so far (Brier {bestSelectionScore:F4} vs market {bestDevMarketBrier:F4}).");
                        }
                    }
                }

                if (bestModel is null || bestResult is null)
                {
                    LogProgress("[TrainAI] No model passed the dev gates; existing weights were left unchanged.");
                }
                else
                {
                    // Freeze the epoch count selected on dev, then evaluate once
                    // on the untouched test window. No early stopping or
                    // temperature fitting is performed on test.
                    int chosenEpochs = bestResult.BestEpoch.HasValue
                        ? bestResult.BestEpoch.Value + 1
                        : bestModel.Epochs;
                    bestModel.Epochs = Math.Max(1, chosenEpochs);

                    HyperparameterTrainer.TrainingResult TrainSingleFinal()
                    {
                        var trained = _trainer.Train(
                            bestModel,
                            0,
                            1,
                            testView,
                            persistWeights: true,
                            temperatureOverride: (float)bestResult.ValidationTemperature,
                            earlyStopOnValidation: false,
                            blendModelWeight: bestBlend?.ModelWeight ?? 1d,
                            blendMarketWeight: bestBlend?.MarketWeight ?? 0d,
                            activateModel: true,
                            cancellationToken: cancellationToken);
                        // Apply the artifact's live probability exponent so the
                        // test report and simulator snapshot match deployed odds.
                        return HyperparameterTrainer.ApplyFinalProbabilityExponent(trained);
                    }

                    HyperparameterTrainer.TrainingResult testResult;
                    HyperparameterTrainer.TrainingResult? retrainedBestSingleton = null;
                    int ensembleMemberCount = 1;
                    ModelArtifact? ensembleArtifact = null;
                    RaceEvaluationMetrics? ensembleDevMetrics = null;

                    HyperparameterTrainer.TrainingResult UseRetrainedBestSingleton()
                    {
                        var retrained = retrainedBestSingleton;
                        if (retrained?.Model is not null)
                        {
                            var artifact = ModelArtifactStore.Save(
                                retrained.Model,
                                _trainer.ModelDirectory,
                                activate: true);
                            retrained.ModelArtifactFileName = artifact.FileName;
                            retrained.ModelHash = artifact.Sha256;
                            retrained.FeatureSchemaHash = artifact.FeatureSchemaHash;
                            Console.WriteLine(
                                $"[AI] Persisted and activated the already-retrained best singleton {artifact.FileName} without a second fit.");
                            return HyperparameterTrainer.ApplyFinalProbabilityExponent(retrained);
                        }

                        return TrainSingleFinal();
                    }
                    bool ensembleEligible =
                        _ensembleSize > 1 &&
                        candidates.Count > 0 &&
                        string.Equals(bestResult.Objective, "RaceSoftmax", StringComparison.OrdinalIgnoreCase) &&
                        (candidates.Count > 1 ||
                         _marketBlindEnsembleMembers > 0 ||
                         _lightGbmEnsembleMember);

                    if (!ensembleEligible)
                    {
                        testResult = TrainSingleFinal();
                    }
                    else
                    {
                        // Greedy forward selection on dev: start from the
                        // best singleton and add a candidate only when the
                        // geometric-mean ensemble's priced dev race log loss
                        // strictly improves. Standalone rank alone is not
                        // evidence that a member helps the deployed ensemble.
                        var seedCandidate = candidates
                            .OrderBy(candidate => candidate.SelectionScore)
                            .First();
                        var selected = new List<ModelCandidate> { seedCandidate };
                        var currentEnsembleMetrics = ComputeFinalPricedRaceMetrics(seedCandidate.Result);
                        while (selected.Count < _ensembleSize)
                        {
                            ModelCandidate? bestAddition = null;
                            RaceEvaluationMetrics? bestAdditionMetrics = null;
                            foreach (var poolCandidate in candidates)
                            {
                                if (selected.Contains(poolCandidate))
                                {
                                    continue;
                                }

                                var trialPredictions = selected
                                    .Select(member => member.Result.ValidationPredictions)
                                    .Append(poolCandidate.Result.ValidationPredictions)
                                    .ToList();
                                var trialMetrics = ComputePricedRaceMetrics(
                                    CombineEnsemblePredictions(
                                        trialPredictions,
                                        seedCandidate.Result.ValidationRaceIds),
                                    seedCandidate.Result.ValidationLabels,
                                    seedCandidate.Result.ValidationRaceIds,
                                    seedCandidate.Result.ValidationExamples);
                                if (trialMetrics.RaceLogLoss < currentEnsembleMetrics.RaceLogLoss - 1e-6 &&
                                    (bestAdditionMetrics is null ||
                                     trialMetrics.RaceLogLoss < bestAdditionMetrics.RaceLogLoss))
                                {
                                    bestAddition = poolCandidate;
                                    bestAdditionMetrics = trialMetrics;
                                }
                            }

                            if (bestAddition is null || bestAdditionMetrics is null)
                            {
                                break;
                            }

                            LogProgress(
                                $"[TrainAI] Greedy ensemble: adding seed {bestAddition.Model.Seed} improves dev race LL {currentEnsembleMetrics.RaceLogLoss:F4} -> {bestAdditionMetrics.RaceLogLoss:F4}.");
                            selected.Add(bestAddition);
                            currentEnsembleMetrics = bestAdditionMetrics;
                        }
                        bool shouldRetrainEnsembleMembers =
                            selected.Count > 1 ||
                            _marketBlindEnsembleMembers > 0 ||
                            _lightGbmEnsembleMember;
                        if (!shouldRetrainEnsembleMembers)
                        {
                            LogProgress("[TrainAI] Only one candidate was selected and no extra ensemble member type is enabled; persisting a single model instead.");
                            testResult = TrainSingleFinal();
                        }
                        else
                        {
                        var memberResults = new List<HyperparameterTrainer.TrainingResult>();
                        var memberModels = new List<TrainedModel>();
                        var devMemberPredictions = selected
                            .Select(candidate => candidate.Result.ValidationPredictions)
                            .ToList();
                        foreach (var candidate in selected)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var memberModel = CloneParameter(candidate.Model, candidate.Model.Seed ?? _seed);
                            memberModel.Epochs = candidate.Result.BestEpoch.HasValue
                                ? Math.Max(1, candidate.Result.BestEpoch.Value + 1)
                                : Math.Max(1, candidate.Model.Epochs);
                            bool isBestSingleton = ReferenceEquals(candidate, bestCandidate);
                            var memberResult = _trainer.Train(
                                memberModel,
                                0,
                                1,
                                testView,
                                persistWeights: false,
                                temperatureOverride: (float)candidate.Result.ValidationTemperature,
                                earlyStopOnValidation: false,
                                blendModelWeight: candidate.Model.BlendModelWeight ?? 1d,
                                blendMarketWeight: candidate.Model.BlendMarketWeight ?? 0d,
                                activateModel: false,
                                cancellationToken: cancellationToken);
                            if (memberResult.Model is null)
                            {
                                continue;
                            }
                            if (isBestSingleton)
                            {
                                // Keep the train+dev refit available so a
                                // singleton fallback can persist it directly
                                // instead of training the same model twice.
                                retrainedBestSingleton = memberResult;
                            }

                            memberResults.Add(memberResult);
                            memberModels.Add(memberResult.Model);
                        }

                        // Optional market-blind members. They share the encoded
                        // dataset but the trainer zeros every market-derived
                        // column and disables the market offset, so the member
                        // can only learn form/pace/context signal. Adding it to
                        // the ensemble diversifies away some market-prior noise.
                        for (int blindIndex = 0;
                             blindIndex < _marketBlindEnsembleMembers;
                             blindIndex++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var blindModel = CloneParameter(
                                bestModel,
                                (_seed + blindIndex) % int.MaxValue);
                            blindModel.MarketBlind = true;
                            blindModel.Objective = "RaceSoftmax";
                            blindModel.FeatureBlocks = bestModel.FeatureBlocks;
                            blindModel.Epochs = bestResult.BestEpoch.HasValue
                                ? Math.Max(1, bestResult.BestEpoch.Value + 1)
                                : Math.Max(1, bestModel.Epochs);

                            var blindDev = _trainer.Train(
                                blindModel,
                                0,
                                1,
                                devView,
                                persistWeights: false,
                                earlyStopOnValidation: true,
                                cancellationToken: cancellationToken);
                            if (blindDev.BestEpoch.HasValue)
                            {
                                blindModel.Epochs = Math.Max(1, blindDev.BestEpoch.Value + 1);
                            }

                            // A blind member is allowed to be weaker on its own:
                            // judge it by its contribution to the ensemble that
                            // will actually be deployed. This keeps a genuinely
                            // diversified form-only member even when its
                            // standalone dev loss is behind the market-aware
                            // members, while still rejecting a member that
                            // degrades the blend.
                            var blindDevReference = selected[0].Result;
                            var candidatePredictions = devMemberPredictions
                                .Append(blindDev.ValidationPredictions)
                                .ToList();
                            var candidateMetrics = RaceMetrics.Compute(
                                blindDevReference.ValidationRaceIds,
                                CombineEnsemblePredictions(
                                    candidatePredictions,
                                    blindDevReference.ValidationRaceIds),
                                blindDevReference.ValidationLabels);
                            RaceEvaluationMetrics? baselineMetrics = null;
                            if (devMemberPredictions.Count > 0)
                            {
                                baselineMetrics = RaceMetrics.Compute(
                                    blindDevReference.ValidationRaceIds,
                                    CombineEnsemblePredictions(
                                        devMemberPredictions,
                                        blindDevReference.ValidationRaceIds),
                                    blindDevReference.ValidationLabels);
                            }

                            bool improvesEnsemble = baselineMetrics is null ||
                                (candidateMetrics.RaceLogLoss < baselineMetrics.RaceLogLoss - 1e-6 &&
                                 candidateMetrics.RunnerLogLoss <= baselineMetrics.RunnerLogLoss + 0.001);
                            if (!improvesEnsemble)
                            {
                                LogProgress(
                                    $"[TrainAI] Skipping market-blind member {blindIndex + 1}: dev race LL {blindDev.ValidationRaceLogLoss:F4}; " +
                                    $"ensemble race LL {candidateMetrics.RaceLogLoss:F4} vs {baselineMetrics!.RaceLogLoss:F4}, " +
                                    $"runner LL {candidateMetrics.RunnerLogLoss:F4} vs {baselineMetrics.RunnerLogLoss:F4}.");
                                continue;
                            }

                            LogProgress(
                                $"[TrainAI] Keeping market-blind member {blindIndex + 1}: standalone dev race LL {blindDev.ValidationRaceLogLoss:F4}, " +
                                $"ensemble race LL {candidateMetrics.RaceLogLoss:F4} (baseline {baselineMetrics?.RaceLogLoss:F4}), " +
                                $"runner LL {candidateMetrics.RunnerLogLoss:F4} (baseline {baselineMetrics?.RunnerLogLoss:F4}).");
                            devMemberPredictions.Add(blindDev.ValidationPredictions);
                            var blindTest = _trainer.Train(
                                blindModel,
                                0,
                                1,
                                testView,
                                persistWeights: false,
                                temperatureOverride: (float)blindDev.ValidationTemperature,
                                earlyStopOnValidation: false,
                                blendModelWeight: 1d,
                                blendMarketWeight: 0d,
                                activateModel: false,
                                cancellationToken: cancellationToken);
                            if (blindTest.Model is null)
                            {
                                continue;
                            }

                            LogProgress(
                                $"[TrainAI] Added market-blind member {blindIndex + 1}: dev race LL {blindDev.ValidationRaceLogLoss:F4}, test race LL {RaceMetrics.Compute(blindTest.ValidationRaceIds, blindTest.ValidationPredictions, blindTest.ValidationLabels).RaceLogLoss:F4}.");
                            memberResults.Add(blindTest);
                            memberModels.Add(blindTest.Model);
                        }

                        // Optional LightGBM LambdaRank member. It is trained on
                        // exactly the same encoded feature matrix and only added
                        // when its dev race log loss is not far behind the MLP.
                        if (_lightGbmEnsembleMember && testView.Races.Count > 0)
                        {
                            try
                            {
                                var mlContext = new MLContext(seed: _seed);
                                var devLightGbmTrained = LightGbmCalibration.TrainRanker(
                                    mlContext,
                                    devView.TrainingRaces,
                                    devView.FeatureCount,
                                    _lightGbmIterations);
                                var devLightGbmModel = devLightGbmTrained.Model;
                                var devLightGbmPredictions = LightGbmCalibration.PredictCalibrated(
                                    mlContext,
                                    devLightGbmModel,
                                    devView.ValidationRaces,
                                    devLightGbmTrained.Calibration);
                                var referenceResult = selected[0].Result;
                                var devLightGbmMetrics = RaceMetrics.Compute(
                                    referenceResult.ValidationRaceIds,
                                    devLightGbmPredictions,
                                    referenceResult.ValidationLabels);

                                // Incremental gate: LightGBM is added only if
                                // it improves the actual ensemble on dev, not
                                // merely because its standalone loss is close.
                                var baselineEnsembleMetrics = RaceMetrics.Compute(
                                    referenceResult.ValidationRaceIds,
                                    CombineEnsemblePredictions(
                                        devMemberPredictions,
                                        referenceResult.ValidationRaceIds),
                                    referenceResult.ValidationLabels);
                                var candidateEnsembleMetrics = RaceMetrics.Compute(
                                    referenceResult.ValidationRaceIds,
                                    CombineEnsemblePredictions(
                                        devMemberPredictions.Append(devLightGbmPredictions).ToList(),
                                        referenceResult.ValidationRaceIds),
                                    referenceResult.ValidationLabels);
                                bool improvesEnsemble =
                                    candidateEnsembleMetrics.RaceLogLoss < baselineEnsembleMetrics.RaceLogLoss - 1e-6 &&
                                    candidateEnsembleMetrics.RunnerLogLoss <= baselineEnsembleMetrics.RunnerLogLoss + 0.001;

                                if (!improvesEnsemble)
                                {
                                    LogProgress(
                                        $"[TrainAI] Skipping LightGBM member: ensemble dev race LL {candidateEnsembleMetrics.RaceLogLoss:F4} does not improve on {baselineEnsembleMetrics.RaceLogLoss:F4}.");
                                }
                                else if (devLightGbmMetrics.RaceLogLoss >
                                    bestResult.ValidationRaceLogLoss + 0.10)
                                {
                                    LogProgress(
                                        $"[TrainAI] Skipping LightGBM member: dev race LL {devLightGbmMetrics.RaceLogLoss:F4} is too far behind {bestResult.ValidationRaceLogLoss:F4}.");
                                }
                                else
                                {
                                    var testLightGbmTrained = LightGbmCalibration.TrainRanker(
                                        mlContext,
                                        testView.TrainingRaces,
                                        testView.FeatureCount,
                                        _lightGbmIterations);
                                    var testLightGbmModel = testLightGbmTrained.Model;
                                    var testLightGbmPredictions = LightGbmCalibration.PredictCalibrated(
                                        mlContext,
                                        testLightGbmModel,
                                        testView.ValidationRaces,
                                        testLightGbmTrained.Calibration);

                                    Directory.CreateDirectory(_trainer.ModelDirectory);
                                    string lightGbmFileName =
                                        $"lightgbm-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.zip";
                                    string lightGbmPath = Path.Combine(
                                        _trainer.ModelDirectory,
                                        lightGbmFileName);
                                    LightGbmRankingModel.Save(
                                        mlContext,
                                        testLightGbmModel,
                                        testView.TrainingRaces,
                                        testView.FeatureCount,
                                        lightGbmPath);

                                    var lightGbmMember = new TrainedModel
                                    {
                                        HiddenLayers = new List<LayerWeights>(),
                                        OutputLayer = new LayerWeights(),
                                        Temperature = 1f,
                                        Objective = "RaceSoftmax",
                                        MarketOffsetScale = 0f,
                                        MarketOffsetMode = "LogProb",
                                        MarketBlind = false,
                                        LightGbmTemperature = (float)testLightGbmTrained.Calibration.Temperature,
                                        LightGbmMarketWeight = (float)testLightGbmTrained.Calibration.MarketWeight,
                                        BlendModelWeight = 1f,
                                        BlendMarketWeight = 0f,
                                        NormalizationMode = "PerRaceSoftmax",
                                        Metadata = new FeatureMetadata
                                        {
                                            Keys = new List<string>(testView.FeatureKeys),
                                            FeatureDimensions = new Dictionary<string, int>(
                                                testView.FeatureDimensions,
                                                StringComparer.OrdinalIgnoreCase),
                                            StringMaps = testView.StringMaps.ToDictionary(
                                                pair => pair.Key,
                                                pair => new Dictionary<string, int>(pair.Value),
                                                StringComparer.OrdinalIgnoreCase)
                                        },
                                        Normalization = new NormalizationParameters
                                        {
                                            Mean = new float[testView.FeatureCount],
                                            StdDev = Enumerable.Repeat(1f, testView.FeatureCount).ToArray()
                                        },
                                        LightGbmModelFile = lightGbmFileName,
                                        TrainedUtc = DateTime.UtcNow
                                    };
                                    lightGbmMember.FeatureSchemaHash =
                                        ModelArtifactStore.ComputeFeatureSchemaHash(lightGbmMember.Metadata);

                                    var testRunners = testView.ValidationRaces
                                        .SelectMany(race => race.Runners)
                                        .ToList();
                                    var lightGbmResult = new HyperparameterTrainer.TrainingResult
                                    {
                                        TrainAccuracy = 0,
                                        TrainLoss = 0,
                                        TrainBrier = 0,
                                        ValidationAccuracy = 0,
                                        ValidationLoss = 0,
                                        ValidationBrier = 0,
                                        ValidationTemperature = 1.0,
                                        Objective = "RaceSoftmax",
                                        MarketOffsetScale = 0f,
                                        MarketOffsetMode = "LogProb",
                                        MarketBlind = false,
                                        Seed = _seed,
                                        NormalizationMode = "PerRaceSoftmax",
                                        ValidationPredictions = testLightGbmPredictions,
                                        ValidationLabels = testRunners.Select(runner => runner.Label).ToArray(),
                                        ValidationRaceIds = testRunners.Select(runner => runner.RaceId).ToArray(),
                                        ValidationExamples = testRunners,
                                        Model = lightGbmMember
                                    };

                                    devMemberPredictions.Add(devLightGbmPredictions);
                                    memberResults.Add(lightGbmResult);
                                    memberModels.Add(lightGbmMember);
                                    LogProgress(
                                        $"[TrainAI] Added LightGBM member: dev race LL {devLightGbmMetrics.RaceLogLoss:F4}, " +
                                        $"calibration T={devLightGbmTrained.Calibration.Temperature:F3}, " +
                                        $"marketWeight={devLightGbmTrained.Calibration.MarketWeight:F3}, file {lightGbmFileName}.");
                                }
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning(ex, "[TrainAI] LightGBM member failed and will be skipped.");
                            }
                        }

                        if (memberModels.Count < 2)
                        {
                            LogProgress("[TrainAI] Not enough members for a seed ensemble; persisting a single model instead.");
                            testResult = UseRetrainedBestSingleton();
                        }
                        else
                        {
                            var first = memberResults[0];
                            var memberPredictions = memberResults
                                .Select(result => result.ValidationPredictions)
                                .ToList();
                            var ensemblePredictions = CombineEnsemblePredictions(
                                memberPredictions,
                                first.ValidationRaceIds);
                            var ensembleMetrics = RaceMetrics.Compute(
                                first.ValidationRaceIds,
                                ensemblePredictions,
                                first.ValidationLabels);
                            // Dev predictions come from the selected dev
                            // models, so their labels/examples must come from
                            // the dev result, not from the test result that was
                            // just retrained.
                            var devReference = selected[0].Result;
                            ensembleDevMetrics = ComputePricedRaceMetrics(
                                CombineEnsemblePredictions(
                                    devMemberPredictions,
                                    devReference.ValidationRaceIds),
                                devReference.ValidationLabels,
                                devReference.ValidationRaceIds,
                                devReference.ValidationExamples);

                            var bestSingletonDevMetrics = ComputeFinalPricedRaceMetrics(bestResult);
                            if (ensembleDevMetrics.RaceLogLoss >=
                                bestSingletonDevMetrics.RaceLogLoss - 1e-9)
                            {
                                LogProgress(
                                    $"[TrainAI] Ensemble dev race LL {ensembleDevMetrics.RaceLogLoss:F4} does not beat the best singleton {bestSingletonDevMetrics.RaceLogLoss:F4}; persisting the single model instead.");
                                ensembleDevMetrics = null;
                                testResult = UseRetrainedBestSingleton();
                            }
                            else
                            {
                            // The top-level object is a container only. It must
                            // not be one of the members: a member list that
                            // contains the top-level object would create a
                            // serialization cycle.
                            var ensemble = new TrainedModel
                            {
                                HiddenLayers = new List<LayerWeights>(),
                                OutputLayer = new LayerWeights(),
                                Temperature = 1f,
                                Objective = "RaceSoftmax",
                                MarketOffsetScale = memberModels[0].MarketOffsetScale,
                                MarketOffsetMode = memberModels[0].MarketOffsetMode,
                                MarketBlind = false,
                                BlendModelWeight = 1f,
                                BlendMarketWeight = 0f,
                                AuxiliaryWinLossWeight = memberModels[0].AuxiliaryWinLossWeight,
                                AuxiliaryFinishLossWeight = memberModels[0].AuxiliaryFinishLossWeight,
                                AuxiliaryPlaceLossWeight = memberModels[0].AuxiliaryPlaceLossWeight,
                                NormalizationMode = memberModels[0].NormalizationMode,
                                Metadata = memberModels[0].Metadata,
                                Normalization = memberModels[0].Normalization,
                                Members = memberModels,
                                EnsembleCombination = _ensembleCombination,
                                TrainedUtc = DateTime.UtcNow
                            };
                            ensemble.FeatureSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(ensemble.Metadata);
                            ensembleArtifact = ModelArtifactStore.Save(
                                ensemble,
                                _trainer.ModelDirectory,
                                activate: true);
                            ensembleMemberCount = memberModels.Count;

                            testResult = new HyperparameterTrainer.TrainingResult
                            {
                                TrainAccuracy = first.TrainAccuracy,
                                TrainLoss = first.TrainLoss,
                                TrainBrier = first.TrainBrier,
                                TrainRaceLogLoss = first.TrainRaceLogLoss,
                                TrainTop3Accuracy = first.TrainTop3Accuracy,
                                ValidationAccuracy = ensembleMetrics.Top1Accuracy,
                                ValidationLoss = ensembleMetrics.RunnerLogLoss,
                                ValidationBrier = ensembleMetrics.Brier,
                                ValidationRaceLogLoss = ensembleMetrics.RaceLogLoss,
                                ValidationTop3Accuracy = ensembleMetrics.Top3Accuracy,
                                ValidationTemperature = 1.0,
                                Objective = first.Objective,
                                AuxiliaryWinLossWeight = first.AuxiliaryWinLossWeight,
                                AuxiliaryFinishLossWeight = first.AuxiliaryFinishLossWeight,
                                AuxiliaryPlaceLossWeight = first.AuxiliaryPlaceLossWeight,
                                BestEpoch = first.BestEpoch,
                                MarketOffsetScale = first.MarketOffsetScale,
                                MarketOffsetMode = first.MarketOffsetMode,
                                MarketBlind = first.MarketBlind,
                                Seed = first.Seed,
                                NormalizationMode = first.NormalizationMode,
                                TrainingPredictions = first.TrainingPredictions,
                                TrainingLabels = first.TrainingLabels,
                                TrainingRaceIds = first.TrainingRaceIds,
                                ValidationPredictions = ensemblePredictions,
                                ValidationLabels = first.ValidationLabels,
                                ValidationRaceIds = first.ValidationRaceIds,
                                ValidationExamples = first.ValidationExamples,
                                ModelArtifactFileName = ensembleArtifact.FileName,
                                ModelHash = ensembleArtifact.Sha256,
                                FeatureSchemaHash = ensemble.FeatureSchemaHash
                            };

                            var testMemberPredictions = memberResults
                                .Select(result => result.ValidationPredictions)
                                .ToList();
                            var geometricDevMetrics = ComputePricedRaceMetrics(
                                ApplyFinalEnsembleExponent(
                                    RaceMetrics.AverageLogProbabilities(
                                        devMemberPredictions,
                                        devReference.ValidationRaceIds),
                                    devReference.ValidationRaceIds),
                                devReference.ValidationLabels,
                                devReference.ValidationRaceIds,
                                devReference.ValidationExamples);
                            var arithmeticDevMetrics = ComputePricedRaceMetrics(
                                ApplyFinalEnsembleExponent(
                                    RaceMetrics.AverageProbabilities(
                                        devMemberPredictions,
                                        devReference.ValidationRaceIds),
                                    devReference.ValidationRaceIds),
                                devReference.ValidationLabels,
                                devReference.ValidationRaceIds,
                                devReference.ValidationExamples);
                            var geometricTestMetrics = ComputePricedRaceMetrics(
                                ApplyFinalEnsembleExponent(
                                    RaceMetrics.AverageLogProbabilities(
                                        testMemberPredictions,
                                        first.ValidationRaceIds),
                                    first.ValidationRaceIds),
                                first.ValidationLabels,
                                first.ValidationRaceIds,
                                first.ValidationExamples);
                            var arithmeticTestMetrics = ComputePricedRaceMetrics(
                                ApplyFinalEnsembleExponent(
                                    RaceMetrics.AverageProbabilities(
                                        testMemberPredictions,
                                        first.ValidationRaceIds),
                                    first.ValidationRaceIds),
                                first.ValidationLabels,
                                first.ValidationRaceIds,
                                first.ValidationExamples);
                            LogProgress(
                                $"[TrainAI] Ensemble combination comparison (priced): dev geometric race LL {geometricDevMetrics.RaceLogLoss:F6} top1 {geometricDevMetrics.Top1Accuracy:P2} top3 {geometricDevMetrics.Top3Accuracy:P2} vs arithmetic race LL {arithmeticDevMetrics.RaceLogLoss:F6} top1 {arithmeticDevMetrics.Top1Accuracy:P2} top3 {arithmeticDevMetrics.Top3Accuracy:P2}; " +
                                $"test geometric race LL {geometricTestMetrics.RaceLogLoss:F6} top1 {geometricTestMetrics.Top1Accuracy:P2} top3 {geometricTestMetrics.Top3Accuracy:P2} vs arithmetic race LL {arithmeticTestMetrics.RaceLogLoss:F6} top1 {arithmeticTestMetrics.Top1Accuracy:P2} top3 {arithmeticTestMetrics.Top3Accuracy:P2}.");

                            LogProgress(
                                $"[TrainAI] Persisted a {ensembleMemberCount}-member seed ensemble ({_ensembleCombination} combination, artifact {ensembleArtifact.FileName}).");
                            }
                        }
                        }
                    }

                    var testMarket = ComputeMarketMetrics(testResult.ValidationExamples);
                    double testMarketLogLoss = testMarket.RunnerLogLoss;
                    double testMarketBrier = testMarket.Brier;
                    var testModelMetrics = ComputePricedRaceMetrics(testResult);

                    MarketBlendMetrics? testFairMarket = null;
                    MarketBlendMetrics? testBlend = null;
                    if (bestFairMarket is not null)
                    {
                        // Freeze the market-only baseline and blend weights
                        // selected on dev. Fitting either on test would tune on
                        // the holdout.
                        testFairMarket = MarketBlendCalibration.Evaluate(
                            testResult.ValidationPredictions,
                            testResult.ValidationLabels,
                            testResult.ValidationRaceIds,
                            testResult.ValidationExamples,
                            0d,
                            1d);
                    }
                    if (bestBlend is not null)
                    {
                        testBlend = MarketBlendCalibration.Evaluate(
                            testResult.ValidationPredictions,
                            testResult.ValidationLabels,
                            testResult.ValidationRaceIds,
                            testResult.ValidationExamples,
                            bestBlend.ModelWeight,
                            bestBlend.MarketWeight);
                    }

                    var bestDevMarket = ComputeMarketMetrics(bestResult.ValidationExamples);
                    var bestDevModelMetrics = ComputeFinalPricedRaceMetrics(bestResult);

                    var finalRow = CloneParameter(bestModel, bestModel.Seed ?? _seed);
                    finalRow.RunDate = DateTime.UtcNow;
                    finalRow.EarliestTrainingDate = trainStart;
                    finalRow.Folds = 1;
                    finalRow.Fold = null;
                    finalRow.Objective = testResult.Objective;
                    finalRow.NormalizationMode = testResult.NormalizationMode;
                    finalRow.MarketOffsetScale = testResult.MarketOffsetScale;
                    finalRow.MarketOffsetMode = testResult.MarketOffsetMode;
                    finalRow.MarketBlind = testResult.MarketBlind;
                    finalRow.BlendModelWeight = _useMarketBlend ? bestBlend?.ModelWeight : 1.0;
                    finalRow.BlendMarketWeight = _useMarketBlend ? bestBlend?.MarketWeight : 0.0;
                    finalRow.BestEpoch = bestResult.BestEpoch;
                    finalRow.Seed = testResult.Seed;
                    finalRow.RaceBatchSize = bestModel.RaceBatchSize;
                    finalRow.WinRateAlpha = bestModel.WinRateAlpha;
                    finalRow.WinRateBeta = bestModel.WinRateBeta;
                    finalRow.TrainAccuracy = testResult.TrainAccuracy;
                    finalRow.TrainLoss = testResult.TrainLoss;
                    finalRow.TrainBrier = testResult.TrainBrier;
                    finalRow.DevAccuracy = bestDevModelMetrics.Top1Accuracy;
                    finalRow.DevLoss = bestDevModelMetrics.RunnerLogLoss;
                    finalRow.DevBrier = bestDevModelMetrics.Brier;
                    finalRow.DevRaceLogLoss = bestDevModelMetrics.RaceLogLoss;
                    finalRow.DevTop3Accuracy = bestDevModelMetrics.Top3Accuracy;
                    if (ensembleDevMetrics is not null)
                    {
                        finalRow.DevAccuracy = ensembleDevMetrics.Top1Accuracy;
                        finalRow.DevLoss = ensembleDevMetrics.RunnerLogLoss;
                        finalRow.DevBrier = ensembleDevMetrics.Brier;
                        finalRow.DevRaceLogLoss = ensembleDevMetrics.RaceLogLoss;
                        finalRow.DevTop3Accuracy = ensembleDevMetrics.Top3Accuracy;
                    }
                    finalRow.DevTemperature = bestResult.ValidationTemperature;
                    finalRow.DevMarketLogLoss = bestDevMarketLogLoss;
                    finalRow.DevMarketBrier = bestDevMarketBrier;
                    finalRow.DevMarketRaceLogLoss = bestDevMarket.RaceLogLoss;
                    finalRow.DevMarketTop1Accuracy = bestDevMarket.Top1Accuracy;
                    finalRow.DevMarketTop3Accuracy = bestDevMarket.Top3Accuracy;
                    finalRow.DevFairMarketLogLoss = bestFairMarket?.Metrics.LogLoss;
                    finalRow.DevFairMarketBrier = bestFairMarket?.Metrics.Brier;
                    finalRow.DevBlendLogLoss = bestBlend?.Metrics.LogLoss;
                    finalRow.DevBlendBrier = bestBlend?.Metrics.Brier;
                    finalRow.DevBlendRaceLogLoss = bestBlend?.Metrics.RaceLogLoss;
                    finalRow.ValidationAccuracy = bestResult.ValidationAccuracy;
                    finalRow.ValidationLoss = bestResult.ValidationLoss;
                    finalRow.ValidationBrier = bestResult.ValidationBrier;
                    finalRow.TestAccuracy = testModelMetrics.Top1Accuracy;
                    finalRow.TestLoss = testModelMetrics.RunnerLogLoss;
                    finalRow.TestBrier = testModelMetrics.Brier;
                    finalRow.TestRaceLogLoss = testModelMetrics.RaceLogLoss;
                    finalRow.TestTop3Accuracy = testModelMetrics.Top3Accuracy;
                    finalRow.TestTemperature = testResult.ValidationTemperature;
                    finalRow.TestMarketLogLoss = testMarketLogLoss;
                    finalRow.TestMarketBrier = testMarketBrier;
                    finalRow.TestMarketRaceLogLoss = testMarket.RaceLogLoss;
                    finalRow.TestMarketTop1Accuracy = testMarket.Top1Accuracy;
                    finalRow.TestMarketTop3Accuracy = testMarket.Top3Accuracy;
                    finalRow.TestFairMarketLogLoss = testFairMarket?.LogLoss;
                    finalRow.TestFairMarketBrier = testFairMarket?.Brier;
                    finalRow.TestBlendLogLoss = testBlend?.LogLoss;
                    finalRow.TestBlendBrier = testBlend?.Brier;
                    finalRow.TestBlendRaceLogLoss = testBlend?.RaceLogLoss;
                    finalRow.TrainingStartDate = trainStart;
                    finalRow.TrainingEndDate = devEnd;
                    finalRow.DevStartDate = devStart;
                    finalRow.DevEndDate = devEnd;
                    finalRow.TestStartDate = testStart;
                    finalRow.TestEndDate = testEnd;
                    finalRow.TrainingRaceCount = trainDevRaceIds.Count;
                    finalRow.DevRaceCount = devRaceIds.Count;
                    finalRow.TestRaceCount = testRaceIds.Count;
                    finalRow.TrainingRowCount = testView.TrainingRaces.Sum(r => r.Runners.Count);
                    finalRow.DevRowCount = bestResult.ValidationExamples.Count;
                    finalRow.TestRowCount = testResult.ValidationExamples.Count;
                    finalRow.SelectedOn = "Test";
                    finalRow.ModelArtifact = testResult.ModelArtifactFileName;
                    finalRow.ModelHash = testResult.ModelHash;
                    finalRow.FeatureSchemaHash = testResult.FeatureSchemaHash;
                    finalRow.EnsembleSize = ensembleMemberCount;
                    finalRow.IsActive = true;
                    finalRow.Id = _repository.InsertMLParameter(finalRow);
                    _repository.ActivateMLParameter(
                        finalRow.Id,
                        finalRow.ModelArtifact,
                        finalRow.ModelHash,
                        finalRow.FeatureSchemaHash);

                    // Keep the held-out test predictions for the betting
                    // simulator. Filters can then be changed without retraining.
                    try
                    {
                        var testPredictions = MarketBlendCalibration.ApplyFullField(
                            testResult.ValidationPredictions,
                            testResult.ValidationRaceIds,
                            testResult.ValidationExamples,
                            finalRow.BlendModelWeight ?? 1d,
                            finalRow.BlendMarketWeight ?? 0d);
                        var testSummaries = _repository.GetRaceSummaries(testResult.ValidationRaceIds);
                        var snapshot = SimulatorSnapshotBuilder.Build(
                            testResult,
                            testPredictions,
                            testSummaries,
                            finalRow,
                            testStart ?? DateTime.Today,
                            testEnd ?? DateTime.Today,
                            months: null,
                            trainDevRaceIds.Count,
                            testRaceIds.Count,
                            "Train AI test window");
                        _simulatorStore.Set(snapshot);
                        LogProgress(
                            $"[TrainAI] Betting simulator snapshot prepared: {snapshot.Summary.ValidationRaceCount} races, {snapshot.Summary.RunnerCount} runners. Filters can now be applied without retraining.");
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "[TrainAI] Could not prepare the betting simulator snapshot.");
                    }

                    var testPriced = HyperparameterTrainer.ComputePricedSubsetMetrics(testResult);
                    var blendReport = testBlend is not null && testFairMarket is not null
                        ? $" Test blend LL {testBlend.LogLoss:F4} vs fair market {testFairMarket.LogLoss:F4}."
                        : string.Empty;
                    var reportedDevMetrics = ensembleDevMetrics ?? bestDevModelMetrics;
                    LogProgress(
                        $"[TrainAI] Persisted the best model ({bestModel.Layers} layers, {bestModel.Units} units, {testResult.Objective}, offset {testResult.MarketOffsetMode}, blind {testResult.MarketBlind}, members {ensembleMemberCount}) trained on {trainDevRaceIds.Count} races. Dev race LL: {reportedDevMetrics.RaceLogLoss:F4} (fair {bestFairMarket?.Metrics.RaceLogLoss:F4}, SP {bestDevMarket.RaceLogLoss:F4}); Test race LL: {testModelMetrics.RaceLogLoss:F4} (fair {testFairMarket?.RaceLogLoss:F4}, SP {testMarket.RaceLogLoss:F4}); Test top1 {testModelMetrics.Top1Accuracy:P2} vs SP {testMarket.Top1Accuracy:P2}; Test top3 {testModelMetrics.Top3Accuracy:P2} vs SP {testMarket.Top3Accuracy:P2}; Test Brier: {testModelMetrics.Brier:F4} (SP {testMarketBrier:F4}).{blendReport} Test priced subset: acc {testPriced.Accuracy:P2}, loss {testPriced.LogLoss:F4}, Brier {testPriced.Brier:F4} over {testPriced.RaceCount} races.");
                    LastTrainingRunSucceeded = true;
                }

                _logger.LogInformation("Train AI finished.");
                LogProgress("[TrainAI] Training run finished.");
            });

        }
    }
}
