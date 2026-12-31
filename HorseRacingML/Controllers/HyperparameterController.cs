using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using Microsoft.ML;
using HorseRacingML.Jobs;
using HorseRacingML.Models;
using System.Reflection;
using System.Threading;
using System.Text.Json;
using HorseRacingML.ML;
using HorseRacingML.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Controllers
{
    public class HyperparameterController : Controller
    {
        private readonly RacingRepository _repository;
        private readonly HyperparameterTrainer _trainer;
        private readonly BackgroundJobQueue _jobQueue;
        private readonly BackgroundJobStore _jobStore;
        private readonly ILogger<HyperparameterController> _logger;
        private readonly BettingSimulatorStore _simulatorStore;

        private readonly decimal? _maxKellyFraction;
        private readonly decimal _kellyMultiplier;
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

        public HyperparameterController(
            RacingRepository repository,
            HyperparameterTrainer trainer,
            IConfiguration configuration,
            BackgroundJobQueue jobQueue,
            BackgroundJobStore jobStore,
            ILogger<HyperparameterController> logger,
            BettingSimulatorStore simulatorStore)
        {
            _repository = repository;
            _trainer = trainer;
            _jobQueue = jobQueue;
            _jobStore = jobStore;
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
            _kellyMultiplier = Math.Clamp(betting.KellyMultiplier, 0m, 1m);
            _commissionRate = Math.Clamp(betting.CommissionRate, 0m, 1m);
            _requireMarketEdge = training.RequireMarketEdge;
            // The post-model market blend has not been better than the pure
            // model in the recent ablation runs, so selection is model-only by
            // default. Set Training:UseMarketBlend=true to restore the old path.
            _useMarketBlend = training.UseMarketBlend;
            _maxParallelTrials = Math.Max(1, training.MaxParallelTrials);
            // Selects which races are returned to the trainer; it is deliberately
            // not passed as minimumRaceDate, because the feature state still needs
            // the full history to build each runner's rolling statistics.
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
            // Unpriced runners still carry form/pace/draw information and are
            // part of the real softmax field. The shipped default keeps them
            // (Training:KeepUnpricedRunners); the market features are marked
            // missing and the market offset is zero for those runners.
            _keepUnpricedRunners = training.KeepUnpricedRunners;
            _requirePreOffPrice = training.RequirePreOffPrice;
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
            // Matches TrainedModelRuntime: members are combined unsoftened,
            // then the top-level artifact's exponent is applied once.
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

        [HttpGet]
        public IActionResult Custom()
        {
            return View(new MLParameterBatch
            {
                Parameters = new List<MLParameter>
                {
                    new MLParameter { RunDate = DateTime.UtcNow }
                }
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Custom(MLParameterBatch batch)
        {
            if (batch.ValidationStartDate.HasValue)
            {
                // A date split ignores walk-forward folds, so an empty Folds
                // cell must not block the whole run with a model-binding error.
                foreach (var key in ModelState.Keys
                             .Where(key => key.EndsWith(".Folds", StringComparison.OrdinalIgnoreCase))
                             .ToList())
                {
                    ModelState.Remove(key);
                }
            }

            if (!ModelState.IsValid)
            {
                return View(batch);
            }

            var payload = new Dictionary<string, string?>
            {
                ["batchJson"] = JsonSerializer.Serialize(batch)
            };

            if (!_jobQueue.TryEnqueue(BackgroundJobKind.CustomTraining, "Custom training", payload))
            {
                TempData["Message"] = "A training job is already running or queued.";
            }
            else
            {
                TempData["Message"] = "Custom training has been queued.";
            }

            return RedirectToAction("Index", "Home");
        }


        [HttpGet]
        public IActionResult TrainAI()
        {
            return View(new MLParameterBatch
            {
                Parameters = new List<MLParameter>
                {
                    new MLParameter { RunDate = DateTime.UtcNow }
                }
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult TrainAI(MLParameterBatch batch)
        {
            if (!ModelState.IsValid)
            {
                return View(batch);
            }

            var payload = new Dictionary<string, string?>
            {
                ["batchJson"] = JsonSerializer.Serialize(batch)
            };

            if (!_jobQueue.TryEnqueue(BackgroundJobKind.TrainAI, "Train AI", payload))
            {
                TempData["Message"] = "A training job is already running or queued.";
            }
            else
            {
                TempData["Message"] = "Training has been queued.";
            }

            return RedirectToAction("Index", "Home");
        }


        [HttpGet]
        public IActionResult TestAI()
        {
            return View(new AITestResultViewModel
            {
                ValidationStart = DateTime.Today.AddMonths(-1),
                ValidationEnd = DateTime.Today,
                SelectedValidationMonths = 1,
                StartingBankroll = 100m
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TestAI(AITestResultViewModel request, CancellationToken cancellationToken = default)
        {
            int months = request.SelectedValidationMonths;
            if (months <= 0)
            {
                months = SimulatorRunRequest.MinimumMonths;
            }
            else if (months > SimulatorRunRequest.MaximumMonths)
            {
                months = SimulatorRunRequest.MaximumMonths;
            }

            var monthLabel = months == 1 ? "month" : "months";

            var validationEnd = DateTime.Today;
            var validationStart = validationEnd.AddMonths(-months);
            var startingBankroll = request.StartingBankroll < 0 ? 0m : request.StartingBankroll;
            var viewModel = new AITestResultViewModel
            {
                ValidationStart = validationStart,
                ValidationEnd = validationEnd,
                SelectedValidationMonths = months,
                StartingBankroll = startingBankroll
            };

            var savedParameter = _repository.GetBestMLParameter();
            if (savedParameter is null)
            {
                viewModel.Message = "No saved AI parameters were found. Please train the AI before running a test.";
                return View(viewModel);
            }

            var validationRaceIds = GetTrainingRaceIds(validationStart, validationEnd);
            if (validationRaceIds.Count == 0)
            {
                viewModel.Message = $"No eligible races were found in the last {months} {monthLabel} to use for validation.";
                return View(viewModel);
            }

            // Train only on races that occurred before the validation window.
            // GetRaceIdsOutsideRange used to include races after the window,
            // which leaked future form into a historical backtest.
            var trainingRaceIds = GetTrainingRaceIds(
                _minimumMarketRaceDate,
                validationStart.AddDays(-1));
            if (trainingRaceIds.Count == 0)
            {
                viewModel.Message = "No eligible training data is available before the validation window.";
                return View(viewModel);
            }

            var validationSet = new HashSet<int>(validationRaceIds);
            var trainingSet = new HashSet<int>(trainingRaceIds);
            var dataset = _trainer.LoadTrainingDataset(
                trainingSet,
                validationSet,
                includeIdentifiers: true,
                requireMarketPrice: !_keepUnpricedRunners,
                metadataRaceIds: trainingSet,
                marketBlind: savedParameter.MarketBlind,
                cancellationToken: cancellationToken);
            if (dataset.TrainingRaces.Count == 0 || dataset.ValidationRaces.Count == 0)
            {
                viewModel.Message = "The priced training or validation dataset was empty after preparation.";
                return View(viewModel);
            }

            var parameter = new MLParameter
            {
                Units = MLParameterValidator.EnsureUnits(savedParameter.Units, 0),
                Dropout = MLParameterValidator.EnsureDropout(savedParameter.Dropout, 0),
                Layers = MLParameterValidator.EnsureLayers(savedParameter.Layers, 0),
                LearningRate = MLParameterValidator.EnsureLearningRate(savedParameter.LearningRate, 0.005),
                Epochs = savedParameter.BestEpoch.HasValue
                    ? Math.Max(1, savedParameter.BestEpoch.Value + 1)
                    : MLParameterValidator.EnsurePositive(savedParameter.Epochs, 12),
                BatchSize = MLParameterValidator.EnsurePositive(savedParameter.BatchSize, 500),
                // Old MLParameters rows predate the objective column and were
                // trained with the pointwise sigmoid objective.
                Objective = savedParameter.Objective ?? "Binary",
                // Old rows predate the offset-mode column and used log-odds.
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

            // Freeze the calibration learned during training. Fitting a new
            // temperature on the evaluation window would tune on the test set.
            // Old rows without a stored dev temperature use T=1 rather than
            // fitting calibration on the evaluation window.
            float? temperatureOverride = savedParameter.DevTemperature.HasValue
                ? (float)savedParameter.DevTemperature.Value
                : 1.0f;
            int savedEnsembleSize = Math.Clamp(savedParameter.EnsembleSize ?? 1, 1, 10);
            bool savedIsRaceSoftmax = string.Equals(
                savedParameter.Objective,
                "RaceSoftmax",
                StringComparison.OrdinalIgnoreCase);
            // The request-abort token reaches the trainer itself (checked
            // between batches), so disconnecting the browser stops the
            // retrain instead of leaving it running to completion.
            var result = await Task.Run(() =>
            {
                HyperparameterTrainer.TrainingResult TrainMember(int seed)
                {
                    var member = CloneParameter(parameter, seed);
                    member.Epochs = parameter.Epochs;
                    return _trainer.Train(
                        member,
                        0,
                        1,
                        dataset,
                        persistWeights: false,
                        temperatureOverride: temperatureOverride,
                        earlyStopOnValidation: false,
                        blendModelWeight: savedParameter.BlendModelWeight ?? 1d,
                        blendMarketWeight: savedParameter.BlendMarketWeight ?? 0d,
                        cancellationToken: cancellationToken);
                }

                if (savedEnsembleSize <= 1 || !savedIsRaceSoftmax)
                {
                    return HyperparameterTrainer.ApplyFinalProbabilityExponent(
                        TrainMember(savedParameter.Seed ?? _seed));
                }

                var memberResults = new List<HyperparameterTrainer.TrainingResult>();
                for (int i = 0; i < savedEnsembleSize; i++)
                {
                    var memberResult = TrainMember((savedParameter.Seed ?? _seed) + i);
                    if (memberResult.Model is not null)
                    {
                        memberResults.Add(memberResult);
                    }
                }

                if (memberResults.Count <= 1)
                {
                    return HyperparameterTrainer.ApplyFinalProbabilityExponent(
                        memberResults.FirstOrDefault() ?? TrainMember(savedParameter.Seed ?? _seed));
                }

                var first = memberResults[0];
                var predictions = CombineEnsemblePredictions(
                    memberResults.Select(member => member.ValidationPredictions).ToList(),
                    first.ValidationRaceIds);
                // CombineEnsemblePredictions applies the top-level ensemble
                // exponent once after combining the raw member predictions.
                var metrics = RaceMetrics.Compute(
                    first.ValidationRaceIds,
                    predictions,
                    first.ValidationLabels);
                return new HyperparameterTrainer.TrainingResult
                {
                    TrainAccuracy = first.TrainAccuracy,
                    TrainLoss = first.TrainLoss,
                    TrainBrier = first.TrainBrier,
                    TrainRaceLogLoss = first.TrainRaceLogLoss,
                    TrainTop3Accuracy = first.TrainTop3Accuracy,
                    ValidationAccuracy = metrics.Top1Accuracy,
                    ValidationLoss = metrics.RunnerLogLoss,
                    ValidationBrier = metrics.Brier,
                    ValidationRaceLogLoss = metrics.RaceLogLoss,
                    ValidationTop3Accuracy = metrics.Top3Accuracy,
                    ValidationTemperature = first.ValidationTemperature,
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
                    ValidationPredictions = predictions,
                    ValidationLabels = first.ValidationLabels,
                    ValidationRaceIds = first.ValidationRaceIds,
                    ValidationExamples = first.ValidationExamples
                };
            });
            var market = ComputeMarketMetrics(result.ValidationExamples);
            double marketLogLoss = market.RunnerLogLoss;
            double marketBrier = market.Brier;
            var modelMetrics = ComputePricedRaceMetrics(result);

            double blendModelWeight = savedParameter.BlendModelWeight ?? 1d;
            double blendMarketWeight = savedParameter.BlendMarketWeight ?? 0d;
            var fairMarket = MarketBlendCalibration.Evaluate(
                result.ValidationPredictions,
                result.ValidationLabels,
                result.ValidationRaceIds,
                result.ValidationExamples,
                0d,
                1d);
            var blend = MarketBlendCalibration.Evaluate(
                result.ValidationPredictions,
                result.ValidationLabels,
                result.ValidationRaceIds,
                result.ValidationExamples,
                blendModelWeight,
                blendMarketWeight);

            viewModel.ParameterUsed = savedParameter;
            viewModel.TrainAccuracy = result.TrainAccuracy;
            viewModel.TrainLoss = result.TrainLoss;
            viewModel.TrainBrier = result.TrainBrier;
            viewModel.ValidationAccuracy = result.ValidationAccuracy;
            viewModel.ValidationLoss = result.ValidationLoss;
            viewModel.ValidationBrier = result.ValidationBrier;
            viewModel.ValidationRaceLogLoss = modelMetrics.RaceLogLoss;
            viewModel.ValidationTop3Accuracy = modelMetrics.Top3Accuracy;
            viewModel.ValidationTemperature = result.ValidationTemperature;
            viewModel.MarketLogLoss = marketLogLoss;
            viewModel.MarketBrier = marketBrier;
            viewModel.MarketRaceLogLoss = market.RaceLogLoss;
            viewModel.MarketTop1Accuracy = market.Top1Accuracy;
            viewModel.MarketTop3Accuracy = market.Top3Accuracy;
            viewModel.FairMarketLogLoss = fairMarket.LogLoss;
            viewModel.FairMarketBrier = fairMarket.Brier;
            viewModel.FairMarketRaceLogLoss = fairMarket.RaceLogLoss;
            viewModel.BlendLogLoss = blend.LogLoss;
            viewModel.BlendBrier = blend.Brier;
            viewModel.BlendRaceLogLoss = blend.RaceLogLoss;
            viewModel.BlendModelWeight = blendModelWeight;
            viewModel.BlendMarketWeight = blendMarketWeight;
            viewModel.ValidationRaceCount = dataset.ValidationRaces.Count;
            viewModel.TrainingRaceCount = dataset.TrainingRaces.Count;
            var pricedSubset = HyperparameterTrainer.ComputePricedSubsetMetrics(result);
            var blendText = blend.RunnerCount > 0
                ? $" Blend log loss {blend.LogLoss:F4} vs fair market {fairMarket.LogLoss:F4}."
                : string.Empty;
            viewModel.Message = $"Validation over {viewModel.ValidationRaceCount} races: race log loss {modelMetrics.RaceLogLoss:F4} vs fair {fairMarket.RaceLogLoss:F4} and SP {market.RaceLogLoss:F4}; top1 {modelMetrics.Top1Accuracy:P2} vs SP {market.Top1Accuracy:P2}; top3 {modelMetrics.Top3Accuracy:P2} vs SP {market.Top3Accuracy:P2}; Brier {result.ValidationBrier:F4} vs SP {marketBrier:F4}.{blendText} Priced subset: accuracy {pricedSubset.Accuracy:P2}, log loss {pricedSubset.LogLoss:F4}, Brier {pricedSubset.Brier:F4} over {pricedSubset.RaceCount} races.";

            var blendedPredictions = MarketBlendCalibration.ApplyFullField(
                result.ValidationPredictions,
                result.ValidationRaceIds,
                result.ValidationExamples,
                blendModelWeight,
                blendMarketWeight);
            var raceSummaries = _repository.GetRaceSummaries(result.ValidationRaceIds);
            var snapshot = SimulatorSnapshotBuilder.Build(
                result,
                blendedPredictions,
                raceSummaries,
                savedParameter,
                validationStart,
                validationEnd,
                months,
                dataset.TrainingRaces.Count,
                dataset.ValidationRaces.Count,
                $"Test AI window ({months} {(months == 1 ? "month" : "months")})");

            var simulationFilter = CreateDefaultSimulatorFilter(snapshot);
            simulationFilter.StartingBankroll = startingBankroll;
            // Test AI does not display the bootstrap interval; skip it.
            simulationFilter.BootstrapSamples = 0;
            // The historical Test AI path required strictly positive value.
            // A tiny epsilon preserves that behaviour while sharing the engine.
            simulationFilter.MinEdgePercent = 0.000001m;
            viewModel.Simulation = RunValidationSimulation(snapshot, simulationFilter);

            // Publish the same runner-level predictions to the betting
            // simulator so the user can re-filter them without retraining.
            try
            {
                _simulatorStore.Set(snapshot);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not publish the Test AI prediction snapshot.");
            }

            return View(viewModel);
        }

        /// <summary>
        /// Betting simulator landing page. If a previous training/test run has
        /// already published a prediction snapshot, the default filters are
        /// applied immediately. Otherwise the prepare form is shown.
        /// </summary>
        [HttpGet]
        public IActionResult BettingSimulator(
            string? snapshotKey = null,
            int? months = null,
            DateTime? fromDate = null,
            DateTime? toDate = null,
            bool? useSavedModel = null)
        {
            var snapshot = _simulatorStore.Get(snapshotKey);
            if (snapshot is null && !string.IsNullOrWhiteSpace(snapshotKey))
            {
                snapshot = _simulatorStore.Get();
            }

            var filter = CreateDefaultSimulatorFilter(snapshot);
            filter.SnapshotKey = snapshot?.Summary.Key;

            var viewModel = BuildSimulatorView(snapshot, filter, runAnalysis: true);
            if (months.HasValue)
            {
                viewModel.Run.Months = Math.Clamp(
                    months.Value,
                    SimulatorRunRequest.MinimumMonths,
                    SimulatorRunRequest.MaximumMonths);
            }

            if (fromDate.HasValue)
            {
                viewModel.Run.FromDate = fromDate;
            }

            if (toDate.HasValue)
            {
                viewModel.Run.ToDate = toDate;
            }

            if (useSavedModel.HasValue)
            {
                viewModel.Run.UseSavedModel = useSavedModel.Value;
            }

            if (TempData["Message"] is string message)
            {
                viewModel.Message = message;
            }

            return View(viewModel);
        }

        /// <summary>
        /// Queues a fresh snapshot for the selected evaluation window. The
        /// heavy history replay/training runs on the background worker so the
        /// browser request is not held open for several minutes.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SimulatorRun(SimulatorRunRequest run)
        {
            if (!ModelState.IsValid)
            {
                var snapshot = _simulatorStore.Get();
                var invalid = BuildSimulatorView(
                    snapshot,
                    CreateDefaultSimulatorFilter(snapshot),
                    runAnalysis: false);
                invalid.Run = run;
                return View("BettingSimulator", invalid);
            }

            var payload = new Dictionary<string, string?>
            {
                ["requestJson"] = JsonSerializer.Serialize(run)
            };

            if (!_jobQueue.TryEnqueue(
                    BackgroundJobKind.SimulatorPrepare,
                    "Betting simulator snapshot",
                    payload))
            {
                TempData["Message"] =
                    "A simulator snapshot preparation is already queued or running. Check the Jobs page or refresh this page shortly.";
            }
            else
            {
                var window = run.FromDate.HasValue && run.ToDate.HasValue
                    ? $"{run.FromDate:yyyy-MM-dd} → {run.ToDate:yyyy-MM-dd}"
                    : $"{run.Months}-month window ending at the latest race date";
                TempData["Message"] =
                    $"Snapshot preparation for the {window} has been queued. " +
                    "It runs in the background; this page will update when it is ready.";
            }

            return RedirectToAction(nameof(BettingSimulator), new
            {
                months = run.Months,
                fromDate = run.FromDate?.ToString("yyyy-MM-dd"),
                toDate = run.ToDate?.ToString("yyyy-MM-dd"),
                useSavedModel = run.UseSavedModel
            });
        }

        private void PopulateSimulatorJob(BettingSimulatorViewModel viewModel)
        {
            var latestJob = _jobStore.List()
                .FirstOrDefault(job => job.Kind == BackgroundJobKind.SimulatorPrepare);
            if (latestJob is null)
            {
                return;
            }

            var runningJob = latestJob.Status == BackgroundJobStatus.Queued
                ? _jobStore.GetRunningJob()
                : null;
            viewModel.PrepareJob = new SimulatorPrepareJobViewModel
            {
                JobId = latestJob.Id,
                Status = latestJob.Status.ToString(),
                Message = latestJob.Message,
                Progress = latestJob.Progress,
                Error = latestJob.Error,
                CreatedUtc = latestJob.CreatedUtc,
                StartedUtc = latestJob.StartedUtc,
                CompletedUtc = latestJob.CompletedUtc,
                QueuePosition = latestJob.Status == BackgroundJobStatus.Queued
                    ? _jobStore.GetQueuePosition(latestJob.Id)
                    : 0,
                BlockingJobName = runningJob?.DisplayName,
                BlockingJobMessage = runningJob?.Message,
                BlockingJobProgress = runningJob?.Progress
            };
        }

        /// <summary>
        /// Re-runs the betting loop against the cached snapshot. This is a GET
        /// so the result is bookmarkable, refresh-safe and shareable.
        /// </summary>
        [AcceptVerbs("GET", "POST")]
        public IActionResult SimulatorApply(SimulatorFilterRequest filter)
        {
            filter ??= new SimulatorFilterRequest();
            var snapshot = _simulatorStore.Get(filter.SnapshotKey);
            if (snapshot is null && !string.IsNullOrWhiteSpace(filter.SnapshotKey))
            {
                snapshot = _simulatorStore.Get();
                filter.SnapshotKey = snapshot?.Summary.Key;
            }

            if (snapshot is null)
            {
                var viewModel = BuildSimulatorView(
                    null,
                    CreateDefaultSimulatorFilter(null),
                    runAnalysis: false);
                viewModel.Message =
                    "No prediction snapshot is loaded. Prepare an evaluation window first, or run Train AI/Test AI and return to this page.";
                return View("BettingSimulator", viewModel);
            }

            if (!ModelState.IsValid)
            {
                var invalid = BuildSimulatorView(snapshot, filter, runAnalysis: false);
                invalid.Result = null;
                invalid.PagedBets = Array.Empty<SimulatorBet>();
                invalid.Message = "Some filter values are invalid. Correct the highlighted fields and apply again.";
                return View("BettingSimulator", invalid);
            }

            var appliedViewModel = BuildSimulatorView(snapshot, filter, runAnalysis: true);
            if (TempData["Message"] is string savedMessage)
            {
                appliedViewModel.Message = savedMessage;
            }
            return View("BettingSimulator", appliedViewModel);
        }

        /// <summary>
        /// Downloads the full un-paged bet list for the current filters.
        /// </summary>
        [AcceptVerbs("GET", "POST")]
        public IActionResult SimulatorExport(SimulatorFilterRequest filter)
        {
            filter ??= new SimulatorFilterRequest();
            var snapshot = _simulatorStore.Get(filter.SnapshotKey);
            if (snapshot is null && !string.IsNullOrWhiteSpace(filter.SnapshotKey))
            {
                snapshot = _simulatorStore.Get();
                filter.SnapshotKey = snapshot?.Summary.Key;
            }

            if (snapshot is null)
            {
                return NotFound("No simulator snapshot is loaded.");
            }

            var result = BettingSimulationEngine.Simulate(snapshot, filter);
            var builder = new System.Text.StringBuilder();
            builder.AppendLine(
                "Date,RaceId,Race,Course,Type,Class,Runners,Horse,Side,Odds,NetOdds,BSP,LTP,AIProb,MarketProb,Edge,Differential,Stake,ExchangeStake,Profit,ExpectedProfit,BankrollAfter,Result,CLV");
            foreach (var bet in result.Bets)
            {
                builder.Append(Csv(bet.RaceDate?.ToString("yyyy-MM-dd")))
                    .Append(',').Append(bet.RaceId)
                    .Append(',').Append(Csv(bet.RaceTitle))
                    .Append(',').Append(Csv(bet.CourseName))
                    .Append(',').Append(Csv(bet.RaceType))
                    .Append(',').Append(bet.Class?.ToString() ?? string.Empty)
                    .Append(',').Append(bet.RunnerCount)
                    .Append(',').Append(Csv(bet.HorseName))
                    .Append(',').Append(bet.BetSide)
                    .Append(',').Append(bet.DecimalOdds.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.EffectiveDecimalOdds.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.BetfairSp?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)
                    .Append(',').Append(bet.BetfairLastTradedPrice?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)
                    .Append(',').Append(bet.AiProbability.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.MarketProbability.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.Edge.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.Differential.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.Stake.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.ExchangeStake.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.Profit.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.ExpectedProfit.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.BankrollAfter.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture))
                    .Append(',').Append(bet.Won ? "Won" : "Lost")
                    .Append(',').Append(bet.ClvPercent.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture))
                    .AppendLine();
            }

            var fileName = $"simulator-{snapshot.Summary.Key}-{DateTime.UtcNow:yyyyMMddHHmmss}.csv";
            return File(
                System.Text.Encoding.UTF8.GetBytes(builder.ToString()),
                "text/csv",
                fileName);

            static string Csv(string? value)
            {
                if (string.IsNullOrEmpty(value))
                {
                    return string.Empty;
                }

                return value.Contains(',') || value.Contains('"') || value.Contains('\n')
                    ? $"\"{value.Replace("\"", "\"\"")}\""
                    : value;
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SimulatorOptimizeFilter(SimulatorFilterRequest filter)
        {
            if (filter is null)
            {
                return RedirectToAction(nameof(BettingSimulator));
            }

            var snapshot = _simulatorStore.Get(filter.SnapshotKey) ?? _simulatorStore.Get();
            if (snapshot is null)
            {
                TempData["Message"] =
                    "No prediction snapshot is loaded. Prepare a window above first, then try the filter optimiser.";
                return RedirectToAction(nameof(BettingSimulator));
            }

            filter.SnapshotKey = snapshot.Summary.Key;
            // The optimiser searches single-filter legs; an already active
            // combined portfolio must not be inherited by its candidate runs.
            filter.PortfolioFilters = new List<SimulatorFilterRequest>();
            var optimization = await Task.Run(() =>
                SimulatorFilterOptimizer.Optimize(snapshot, filter));
            var viewModel = BuildSimulatorView(snapshot, filter, runAnalysis: true);
            viewModel.Optimization = optimization;
            return View("BettingSimulator", viewModel);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SimulatorApplyOptimizedFilter(string filterJson)
        {
            if (string.IsNullOrWhiteSpace(filterJson))
            {
                return RedirectToAction(nameof(BettingSimulator));
            }

            SimulatorFilterRequest? filter;
            try
            {
                filter = JsonSerializer.Deserialize<SimulatorFilterRequest>(filterJson);
            }
            catch (JsonException)
            {
                return RedirectToAction(nameof(BettingSimulator));
            }

            if (filter is null)
            {
                return RedirectToAction(nameof(BettingSimulator));
            }

            if (filter.HasPortfolio)
            {
                var snapshot = _simulatorStore.Get(filter.SnapshotKey) ?? _simulatorStore.Get();
                if (snapshot is null)
                {
                    TempData["Message"] =
                        "No prediction snapshot is loaded. Prepare a window first, then apply the combined filter.";
                    return RedirectToAction(nameof(BettingSimulator));
                }

                filter.SnapshotKey = snapshot.Summary.Key;
                var portfolioViewModel = BuildSimulatorView(snapshot, filter, runAnalysis: true);
                portfolioViewModel.Message =
                    $"Showing the combined union of {filter.PortfolioFilters.Count} filters " +
                    "(selections merged and deduplicated).";
                return View("BettingSimulator", portfolioViewModel);
            }

            return RedirectToAction(nameof(SimulatorApply), BuildSimulatorFilterRouteValues(filter));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SimulatorApplyOptimizedFilterUnion(
            List<string>? filterJson,
            bool saveAsDefault = false,
            string? snapshotKey = null)
        {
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
                    TempData["Message"] = "One of the selected filter combinations could not be read.";
                    return RedirectToAction(nameof(BettingSimulator), new { snapshotKey });
                }
            }

            if (selectedFilters.Count == 0)
            {
                TempData["Message"] = "Select at least one filter combination to combine.";
                return RedirectToAction(nameof(BettingSimulator), new { snapshotKey });
            }

            var snapshot = _simulatorStore.Get(snapshotKey) ?? _simulatorStore.Get();
            if (snapshot is null)
            {
                TempData["Message"] =
                    "No prediction snapshot is loaded. Prepare or load a snapshot first, then combine filters.";
                return RedirectToAction(nameof(BettingSimulator), new { snapshotKey });
            }

            var combined = DayReportRecommendationService.CreateCombinedPortfolio(
                selectedFilters[0],
                selectedFilters,
                selectedFilters[0].StartingBankroll);
            combined.SnapshotKey = snapshot.Summary.Key;
            combined.Page = 1;
            int legCount = combined.PortfolioFilters.Count(leg => leg is not null);
            var message = $"Showing the combined union of {legCount} selected filters (selections merged and deduplicated).";

            if (saveAsDefault)
            {
                var savedFilter = combined.Clone();
                savedFilter.SnapshotKey = null;
                DayReportFilterStore.Save(savedFilter);
                message += " Saved it as the default Day Report filter.";
            }

            var viewModel = BuildSimulatorView(snapshot, combined, runAnalysis: true);
            viewModel.Message = message;
            return View("BettingSimulator", viewModel);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SimulatorSetDayReportDefault(SimulatorFilterRequest filter)
        {
            if (filter is null)
            {
                TempData["Message"] = "No filter values were submitted.";
                return RedirectToAction(nameof(BettingSimulator));
            }

            var savedFilter = filter.Clone();
            savedFilter.Page = 1;
            savedFilter.SnapshotKey = null;
            int portfolioLegCount = savedFilter.PortfolioFilters?
                .Count(leg => leg is not null) ?? 0;
            DayReportFilterStore.Save(savedFilter);
            var message = portfolioLegCount > 1
                ? $"Saved the combined union of {portfolioLegCount} simulator filters as the default Day Report filter."
                : "Saved the applied simulator filter as the default Day Report filter.";
            TempData["Message"] = message;

            if (filter.HasPortfolio)
            {
                var snapshot = _simulatorStore.Get(filter.SnapshotKey) ?? _simulatorStore.Get();
                if (snapshot is not null)
                {
                    filter.SnapshotKey = snapshot.Summary.Key;
                    var portfolioViewModel = BuildSimulatorView(snapshot, filter, runAnalysis: true);
                    portfolioViewModel.Message = message;
                    return View("BettingSimulator", portfolioViewModel);
                }
            }

            return RedirectToAction(nameof(SimulatorApply), BuildSimulatorFilterRouteValues(filter));
        }

        private static RouteValueDictionary BuildSimulatorFilterRouteValues(SimulatorFilterRequest filter)
        {
            var values = new RouteValueDictionary();
            void Add(string name, object? value)
            {
                if (value is null)
                {
                    return;
                }

                if (value is string text && string.IsNullOrWhiteSpace(text))
                {
                    return;
                }

                values["Filter." + name] = value;
            }

            Add(nameof(filter.SnapshotKey), filter.SnapshotKey);
            Add(nameof(filter.RaceType), filter.RaceType);
            Add(nameof(filter.Surface), filter.Surface);
            Add(nameof(filter.Going), filter.Going);
            Add(nameof(filter.AgeRestriction), filter.AgeRestriction);
            Add(nameof(filter.MinRunners), filter.MinRunners);
            Add(nameof(filter.MaxRunners), filter.MaxRunners);
            Add(nameof(filter.ClassMin), filter.ClassMin);
            Add(nameof(filter.ClassMax), filter.ClassMax);
            Add(nameof(filter.CourseContains), filter.CourseContains);
            if (filter.Courses is { Count: > 0 })
            {
                values["Filter.Courses"] = filter.Courses.ToArray();
            }

            Add(nameof(filter.MinDistanceYards), filter.MinDistanceYards);
            Add(nameof(filter.MaxDistanceYards), filter.MaxDistanceYards);
            Add(nameof(filter.FromDate), filter.FromDate?.ToString("yyyy-MM-dd"));
            Add(nameof(filter.ToDate), filter.ToDate?.ToString("yyyy-MM-dd"));
            Add(nameof(filter.MinEdgePercent), filter.MinEdgePercent);
            Add(nameof(filter.MaxEdgePercent), filter.MaxEdgePercent);
            Add(nameof(filter.MinOdds), filter.MinOdds);
            Add(nameof(filter.MaxOdds), filter.MaxOdds);
            Add(nameof(filter.MinAiProbabilityPercent), filter.MinAiProbabilityPercent);
            Add(nameof(filter.MaxAiProbabilityPercent), filter.MaxAiProbabilityPercent);
            Add(nameof(filter.MinProbabilitySpread), filter.MinProbabilitySpread);
            Add(nameof(filter.CommissionPercent), filter.CommissionPercent);
            Add(nameof(filter.PriceSlippagePercent), filter.PriceSlippagePercent);
            Add(nameof(filter.BetSide), filter.BetSide);
            Add(nameof(filter.SelectionStrategy), filter.SelectionStrategy);
            Add(nameof(filter.BetsPerRace), filter.BetsPerRace);
            Add(nameof(filter.StakeMode), filter.StakeMode);
            Add(nameof(filter.StartingBankroll), filter.StartingBankroll);
            Add(nameof(filter.MaxKellyPercent), filter.MaxKellyPercent);
            Add(nameof(filter.KellyMultiplier), filter.KellyMultiplier);
            Add(nameof(filter.FlatStake), filter.FlatStake);
            Add(nameof(filter.BankrollPercent), filter.BankrollPercent);
            Add(nameof(filter.MaxStakePercent), filter.MaxStakePercent);
            Add(nameof(filter.MaxStakeAmount), filter.MaxStakeAmount);
            Add(nameof(filter.MinStake), filter.MinStake);
            Add(nameof(filter.MaxDailyStakePercent), filter.MaxDailyStakePercent);
            Add(nameof(filter.MaxDailyLossPercent), filter.MaxDailyLossPercent);
            Add(nameof(filter.ConfirmPercent), filter.ConfirmPercent);
            Add(nameof(filter.BootstrapSamples), filter.BootstrapSamples);
            Add(nameof(filter.OptimizerMinimumBets), filter.OptimizerMinimumBets);
            Add(nameof(filter.OptimizerMinimumConfirmBets), filter.OptimizerMinimumConfirmBets);
            Add(nameof(filter.OptimizerMultiFilterMode), filter.OptimizerMultiFilterMode);
            Add(nameof(filter.OptimizerFilterCount), filter.OptimizerFilterCount);
            Add(nameof(filter.Page), filter.Page);
            Add(nameof(filter.PageSize), filter.PageSize);
            return values;
        }

        [HttpGet]
        public IActionResult SimulatorJobStatus()
        {
            var latestJob = _jobStore.List()
                .FirstOrDefault(job => job.Kind == BackgroundJobKind.SimulatorPrepare);
            if (latestJob is null)
            {
                return Json(new { isActive = false, status = "None" });
            }

            bool isActive = latestJob.Status is BackgroundJobStatus.Queued
                or BackgroundJobStatus.Running;
            var runningJob = latestJob.Status == BackgroundJobStatus.Queued
                ? _jobStore.GetRunningJob()
                : null;
            int queuePosition = latestJob.Status == BackgroundJobStatus.Queued
                ? _jobStore.GetQueuePosition(latestJob.Id)
                : 0;

            Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
            Response.Headers.Pragma = "no-cache";
            return Json(new
            {
                jobId = latestJob.Id,
                isActive,
                status = latestJob.Status.ToString(),
                message = latestJob.Message,
                progress = latestJob.Progress,
                error = latestJob.Error,
                createdUtc = latestJob.CreatedUtc,
                startedUtc = latestJob.StartedUtc,
                completedUtc = latestJob.CompletedUtc,
                queuePosition,
                runningJob = runningJob is null
                    ? null
                    : new
                    {
                        displayName = runningJob.DisplayName,
                        kind = runningJob.Kind.ToString(),
                        status = runningJob.Status.ToString(),
                        message = runningJob.Message,
                        progress = runningJob.Progress,
                        startedUtc = runningJob.StartedUtc
                    }
            });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SimulatorCancel()
        {
            var latestJob = _jobStore.List()
                .FirstOrDefault(job =>
                    job.Kind == BackgroundJobKind.SimulatorPrepare &&
                    (job.Status == BackgroundJobStatus.Queued ||
                     job.Status == BackgroundJobStatus.Running));
            if (latestJob is null)
            {
                TempData["Message"] = "There is no active simulator preparation to cancel.";
            }
            else
            {
                _jobStore.RequestCancel(latestJob.Id);
                TempData["Message"] = "Cancellation requested.";
            }

            return RedirectToAction(nameof(BettingSimulator));
        }

        private BettingSimulatorViewModel BuildSimulatorView(
            BettingSimulationSnapshot? snapshot,
            SimulatorFilterRequest filter,
            bool runAnalysis)
        {
            filter ??= new SimulatorFilterRequest();
            var viewModel = new BettingSimulatorViewModel
            {
                Run = new SimulatorRunRequest
                {
                    Months = snapshot?.Summary.Months ?? 6
                },
                Filter = filter,
                Snapshot = snapshot?.Summary,
                Snapshots = _simulatorStore.List(),
                SelectedSnapshotKey = snapshot?.Summary.Key,
                Page = filter.Page,
                PageSize = filter.PageSize
            };

            PopulateSimulatorJob(viewModel);

            if (snapshot is null)
            {
                return viewModel;
            }

            viewModel.Result = BettingSimulationEngine.Simulate(snapshot, filter);
            viewModel.PageSize = Math.Clamp(filter.PageSize, 10, 1_000);
            viewModel.PageCount = Math.Max(
                1,
                (int)Math.Ceiling((double)viewModel.Result.BetCount / viewModel.PageSize));
            viewModel.Page = Math.Clamp(filter.Page, 1, viewModel.PageCount);
            viewModel.PagedBets = viewModel.Result.Bets
                .Skip((viewModel.Page - 1) * viewModel.PageSize)
                .Take(viewModel.PageSize)
                .ToList();

            if (runAnalysis)
            {
                viewModel.Comparison = SimulatorAnalytics.BuildComparison(snapshot, filter);
                viewModel.Baselines = SimulatorAnalytics.BuildBaselines(snapshot, filter);
                viewModel.WalkForward = SimulatorAnalytics.BuildWalkForward(snapshot, filter);
            }

            var activeModel = _repository.GetBestMLParameter();
            var summary = snapshot.Summary;
            string? predictionsHash = summary.PredictionsModelHash ?? summary.ModelHash;
            if (!string.IsNullOrWhiteSpace(activeModel?.ModelHash))
            {
                if (string.IsNullOrWhiteSpace(summary.PredictionsModelHash) && !summary.UsedSavedModel)
                {
                    viewModel.StaleModelWarning =
                        "This snapshot was produced by an unversioned retrained replica, so its predictions cannot be tied to the active artifact. " +
                        "Prepare a fresh snapshot from the active model before using these results for live decisions.";
                }
                else if (!string.IsNullOrWhiteSpace(predictionsHash) &&
                         !string.Equals(
                             activeModel.ModelHash,
                             predictionsHash,
                             StringComparison.OrdinalIgnoreCase))
                {
                    viewModel.StaleModelWarning =
                        "This snapshot was produced by a different model than the currently active one. " +
                        "Prepare a fresh snapshot before using these results for live decisions.";
                }
                else if (!string.IsNullOrWhiteSpace(summary.CalibrationModelHash) &&
                         !string.Equals(
                             activeModel.ModelHash,
                             summary.CalibrationModelHash,
                             StringComparison.OrdinalIgnoreCase))
                {
                    viewModel.StaleModelWarning =
                        "This snapshot was calibrated with a different model than the currently active one. " +
                        "Prepare a fresh snapshot before using these results for live decisions.";
                }
            }

            return viewModel;
        }

        private SimulatorFilterRequest CreateDefaultSimulatorFilter(
            BettingSimulationSnapshot? snapshot)
        {
            return new SimulatorFilterRequest
            {
                StartingBankroll = 100m,
                MaxKellyPercent = Math.Clamp(_maxKellyFraction ?? 0.10m, 0m, 1m) * 100m,
                KellyMultiplier = _kellyMultiplier,
                CommissionPercent = Math.Clamp(_commissionRate, 0m, 1m) * 100m,
                RaceType = "Any",
                Surface = "Any",
                Going = "Any",
                AgeRestriction = "Any",
                MinOdds = 1.01m,
                MinEdgePercent = SimulatorFilterRequest.DefaultMinimumEdgePercent,
                MinProbabilitySpread = SimulatorFilterRequest.DefaultMinimumProbabilitySpread,
                StakeMode = SimulatorStakeMode.Kelly,
                SelectionStrategy = SimulatorSelectionStrategy.HighestDifferential,
                // Prefer the exchange price when the snapshot actually carries
                // BSP/last-traded data; ResolvePrice falls back to SP for any
                // runner without an exchange price.
                PriceSource = snapshot?.Summary.HasBetfairPrices == true
                    ? SimulatorPriceSource.BetfairSp
                    : SimulatorPriceSource.StartingPrice,
                BetsPerRace = 1,
                MaxStakePercent = 100m,
                MaxDailyStakePercent = 100m,
                MaxDailyLossPercent = 100m,
                ConfirmPercent = 30m,
                BootstrapSamples = 1_000,
                Page = 1,
                PageSize = 100,
                SnapshotKey = snapshot?.Summary.Key
            };
        }


        // Result-only fields excluded when cloning a template row for a new
        // seed/run. Everything else (including fields added to MLParameter
        // in future) is copied, so a new template field cannot be silently
        // dropped the way the old hand-maintained copy risked. A unit test
        // pins that copied + excluded fields cover every MLParameter property.
        // Cloning lives in MLParameterCloner; kept as private wrappers so tests

        private static MLParameter CloneParameter(MLParameter source, int seed)
            => MLParameterCloner.CloneParameter(source, seed);

        internal static IReadOnlySet<string> CloneExcludedFieldNames => MLParameterCloner.CloneExcludedFieldNames;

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

            // RaceMetrics normalises within each race and returns both the
            // race-level and runner-level scores, so the SP baseline and the
            // model are measured on exactly the same probability space.
            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static ValidationSimulationResult RunValidationSimulation(
            BettingSimulationSnapshot snapshot,
            SimulatorFilterRequest filter)
        {
            var result = BettingSimulationEngine.Simulate(snapshot, filter);
            var bets = result.Bets
                .Select(bet => new ValidationBetResult
                {
                    RaceId = bet.RaceId,
                    RaceDate = bet.RaceDate,
                    RaceTitle = bet.RaceTitle,
                    CourseName = bet.CourseName,
                    HorseName = bet.HorseName,
                    RaceType = bet.RaceType,
                    Class = bet.Class,
                    AgeRestriction = bet.AgeRestriction,
                    Surface = bet.Surface,
                    Going = bet.Going,
                    DistanceYards = bet.DistanceYards,
                    DistanceText = bet.DistanceText,
                    RunnerCount = bet.RunnerCount is > 0 and <= byte.MaxValue
                        ? (byte)bet.RunnerCount
                        : null,
                    DecimalOdds = bet.DecimalOdds,
                    EffectiveDecimalOdds = bet.EffectiveDecimalOdds,
                    CommissionRate = Math.Clamp(filter.CommissionPercent / 100m, 0m, 1m),
                    AiDecimalOdds = BettingMath.CalculateAiDecimalOdds(bet.AiProbability),
                    AiProbability = bet.AiProbability,
                    MarketProbability = bet.MarketProbability,
                    Differential = bet.Differential,
                    Stake = bet.Stake,
                    Won = bet.Won,
                    BankrollAfter = bet.BankrollAfter
                })
                .ToList();

            return new ValidationSimulationResult
            {
                StartingBankroll = result.StartingBankroll,
                EndingBankroll = result.EndingBankroll,
                TotalStaked = result.TotalStaked,
                BetCount = result.BetCount,
                WinCount = result.WinCount,
                Bets = bets
            };
        }
    }
}
