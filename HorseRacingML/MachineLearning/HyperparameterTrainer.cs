using HorseRacingML.Data;
using HorseRacingML.Configuration;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Data.SqlTypes;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using Tensorflow;
using Tensorflow.NumPy;
using PreparedDataset = HorseRacingML.ML.HyperparameterTrainer.TrainingDataset.PreparedDataset;
using PreparedRace = HorseRacingML.ML.HyperparameterTrainer.TrainingDataset.PreparedDataset.PreparedRace;
using static Tensorflow.Binding;
using TensorShape = Tensorflow.Shape;
using System.Collections.ObjectModel;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Builds and trains a simple TensorFlow model using supplied hyperparameters.
    /// GPU is used when available. Training data is loaded from SQL Server using the
    /// HorseRacingML schema instead of randomly generated dummy values.
    /// </summary>
    public partial class HyperparameterTrainer
    {
        /// <summary>
        /// TensorFlow.NET uses a process-wide default graph/session. Two
        /// concurrent training calls can corrupt that graph and terminate the
        /// process, so all training is serialised through this gate.
        /// </summary>
        private static readonly SemaphoreSlim TrainingGate = new(1, 1);

        /// <summary>
        /// TF.NET 0.110's Graph does not implement IDisposable, so graph
        /// cleanup is scoped through this reset guard instead: declared
        /// right after the graph and before the session, it is disposed
        /// after the session on every path (success or failure) and resets
        /// the process-wide default graph so a failed candidate in a sweep
        /// does not leak native graph memory into the next one.
        /// </summary>
        private readonly struct DefaultGraphReset : IDisposable
        {
            public void Dispose()
            {
                try { Tensorflow.ops.reset_default_graph(); } catch { }
            }
        }

        private readonly string _connectionString;
        private readonly float _winRateAlpha;
        private readonly float _winRateBeta;
        private readonly float _l2WeightDecay;
        private readonly bool _layerNormalization;
        private readonly bool _residualConnections;
        private readonly string _learningRateSchedule;
        private readonly float _minimumLearningRateFactor;
        private readonly float _auxiliaryWinLossWeight;
        private readonly float _auxiliaryFinishLossWeight;
        private readonly float _auxiliaryPlaceLossWeight;
        private readonly float _pairwiseLossWeight;
        private readonly float _smoothMaxLossWeight;
        private readonly float _smoothMaxScale;
        private readonly float _closingPriceDistillWeight;
        private readonly bool _completePartialAnchorBook;
        private readonly int _fmDimension;
        private readonly bool _fmCategoricalOnly;
        private readonly float _fmL2WeightDecay;
        private readonly float _fmDropout;
        private readonly float _fmLearningRateScale;
        private readonly int _earlyStoppingPatience;
        private readonly int _evaluationFrequency;
        private readonly int _swaEpochs;
        private readonly int _liveStateCacheMinutes;
        private readonly int _liveStateLookbackDays;
        private readonly bool _batchPrefetch;
        private readonly bool _profileTraining;
        private readonly string _objective;
        private readonly bool _useMarketOffset;
        private readonly string _marketOffsetMode;
        private readonly bool _marketBlind;
        private readonly int _raceBatchSize;
        private readonly int _seed;
        private readonly double _recencyHalfLifeDays;
        private readonly int _marketAnchorMinutes;
        private readonly bool _useFullDayMarketMovement;
        private readonly FeatureBlocks _featureBlocks;
        private readonly bool _enablePaceFeatures;
        private readonly string _modelDirectory;
        private readonly LiveWeatherFeatureService _liveWeatherFeatures;
        private readonly PedigreeLookupService _pedigreeLookups;

        private readonly object _liveStateLock = new();
        private FeatureEngineeringState? _liveState;
        private DateTime _liveStateBuiltUtc;

        public HyperparameterTrainer(
            IConfiguration configuration,
            RacingTvClient? racingTvClient = null)
        {
            _connectionString = configuration.GetConnectionString("HorseRacingDb")
                ?? throw new InvalidOperationException("Connection string 'HorseRacingDb' not found.");
            // Single source of defaults (see TrainingOptions): present keys
            // win, missing keys use the shipped appsettings.json values.
            var training = TrainingOptions.Bind(configuration);
            _winRateAlpha = (float)training.WinRateAlpha;
            // A prior of alpha/beta = 1/9 is close to the base win rate. The
            // previous 1/2 prior made an unraced horse look like a 50% winner
            // and made 0/0 indistinguishable from 50/100.
            _winRateBeta = (float)training.WinRateBeta;
            _l2WeightDecay = Math.Max(0f, training.L2WeightDecay);
            _layerNormalization = training.LayerNormalization;
            _residualConnections = training.ResidualConnections;
            _learningRateSchedule = NormalizeLearningRateSchedule(training.LearningRateSchedule);
            _minimumLearningRateFactor = Math.Clamp(training.MinimumLearningRateFactor, 0f, 1f);
            _auxiliaryWinLossWeight = SanitizeLossWeight(training.AuxiliaryWinLossWeight);
            _auxiliaryFinishLossWeight = SanitizeLossWeight(training.AuxiliaryFinishLossWeight);
            _auxiliaryPlaceLossWeight = SanitizeLossWeight(training.AuxiliaryPlaceLossWeight);
            _pairwiseLossWeight = SanitizeLossWeight(training.PairwiseLossWeight);
            _smoothMaxLossWeight = SanitizeLossWeight(training.SmoothMaxLossWeight);
            _smoothMaxScale = float.IsFinite(training.SmoothMaxScale)
                ? Math.Max(0.05f, training.SmoothMaxScale)
                : 1f;
            _closingPriceDistillWeight = SanitizeLossWeight(training.ClosingPriceDistillWeight);
            _completePartialAnchorBook = training.CompletePartialAnchorBook;
            _fmDimension = Math.Clamp(training.FmDimension, 0, 64);
            _fmCategoricalOnly = training.FmCategoricalOnly;
            _fmL2WeightDecay = Math.Max(0f, training.FmL2WeightDecay);
            _fmDropout = Math.Clamp(training.FmDropout, 0f, 0.9f);
            _fmLearningRateScale = Math.Clamp(training.FmLearningRateScale, 0.01f, 1f);
            _earlyStoppingPatience = Math.Max(0, training.EarlyStoppingPatience);
            _evaluationFrequency = Math.Max(1, training.EvaluationFrequency);
            _swaEpochs = Math.Max(0, training.SwaEpochs);
            _liveStateCacheMinutes = Math.Max(1, training.LiveStateCacheMinutes);
            _liveStateLookbackDays = Math.Max(0, training.LiveStateLookbackDays);
            _batchPrefetch = training.BatchPrefetch;
            _profileTraining = training.ProfileTraining;
            _objective = training.Objective.Trim();
            _useMarketOffset = training.UseMarketOffset;
            _marketOffsetMode = NormalizeOffsetMode(training.MarketOffsetMode);
            _marketBlind = training.MarketBlind;
            _raceBatchSize = Math.Max(1, training.RaceBatchSize);
            _seed = training.Seed;
            _recencyHalfLifeDays = Math.Max(0d, training.RecencyHalfLifeDays);
            _marketAnchorMinutes = Math.Clamp(training.MarketAnchorMinutes, 0, 24 * 60);
            _useFullDayMarketMovement = training.UseFullDayMarketMovement &&
                                        training.AllowFullDayMarketMovementAblation;
            if (training.UseFullDayMarketMovement &&
                !training.AllowFullDayMarketMovementAblation)
            {
                Console.Error.WriteLine(
                    "[training] Training:UseFullDayMarketMovement is an explicitly leaky ablation " +
                    "and was ignored. Set Training:AllowFullDayMarketMovementAblation=true only " +
                    "for a deliberate ablation.");
            }
            // Controlled ablation switches. The default schema contains the
            // basic, movement, price, context, geometry, sectional and
            // breeding blocks; the remaining blocks can still be enabled
            // explicitly.
            var featureBlocks = FeatureBlockNames.Parse(
                training.FeatureBlocks,
                FeatureBlocks.Default);
            // Keep the original >= pace-features switch working.
            if (training.EnablePaceFeatures == false)
            {
                featureBlocks &= ~(FeatureBlocks.Pace | FeatureBlocks.PaceScenario);
            }
            _featureBlocks = featureBlocks;
            // Pace-scenario interactions are derived from the same rolling
            // pace rates as the Pace block, so enabling either needs the pace
            // feature pass to run.
            _enablePaceFeatures = featureBlocks.HasFlag(FeatureBlocks.Pace) ||
                                  featureBlocks.HasFlag(FeatureBlocks.PaceScenario);
            _modelDirectory = ModelArtifactStore.ResolveDirectory(training.ModelDirectory);
            _liveWeatherFeatures = new LiveWeatherFeatureService(_connectionString, configuration);
            _pedigreeLookups = new PedigreeLookupService(_connectionString, featureBlocks, racingTvClient);
        }

        internal string ModelDirectory => _modelDirectory;

        internal bool EnablePaceFeatures => _enablePaceFeatures;

        internal float AuxiliaryWinLossWeight => _auxiliaryWinLossWeight;

        internal float AuxiliaryFinishLossWeight => _auxiliaryFinishLossWeight;

        internal float AuxiliaryPlaceLossWeight => _auxiliaryPlaceLossWeight;

        internal float ClosingPriceDistillWeight => _closingPriceDistillWeight;

        internal bool CompletePartialAnchorBook => _completePartialAnchorBook;

        internal static bool TryBuildClosingPriceTargets(
            IReadOnlyList<RunnerExample> runners,
            out float[] targets)
        {
            targets = Array.Empty<float>();
            if (runners is null || runners.Count == 0)
            {
                return false;
            }

            double overround = 0d;
            for (int i = 0; i < runners.Count; i++)
            {
                decimal? sp = runners[i].StartingPriceDecimal;
                if (!sp.HasValue || sp.Value <= 1m)
                {
                    return false;
                }

                overround += 1d / (double)sp.Value;
            }

            if (overround <= double.Epsilon || !double.IsFinite(overround))
            {
                return false;
            }

            targets = new float[runners.Count];
            for (int i = 0; i < runners.Count; i++)
            {
                targets[i] = (float)((1d / (double)runners[i].StartingPriceDecimal!.Value) / overround);
            }

            return true;
        }

        public FeatureBlocks EnabledFeatureBlocks => _featureBlocks;

        internal bool UseFullDayMarketMovement => _useFullDayMarketMovement;

        internal bool IsFeatureBlockEnabled(FeatureBlocks block) => _featureBlocks.HasFlag(block);

        /// <summary>
        /// Last-resort pedigree lookup for a live runner that has no row in
        /// HorsePedigree yet (typically a first-time starter). Delegates to
        /// PedigreeLookupService so the live lookup/cache is a separate
        /// collaborator.
        /// </summary>
        internal HorsePedigree? TryFetchPedigreeFromRacingTv(int horseId, string horseName)
            => _pedigreeLookups.TryFetchPedigreeFromRacingTv(horseId, horseName);


        internal static string NormalizeOffsetMode(string? mode)
        {
            return string.Equals(mode?.Trim(), "Logit", StringComparison.OrdinalIgnoreCase)
                ? "Logit"
                : "LogProb";
        }

        internal static string NormalizeLearningRateSchedule(string? schedule)
        {
            return string.Equals(schedule?.Trim(), "Cosine", StringComparison.OrdinalIgnoreCase)
                ? "cosine"
                : "constant";
        }

        /// <summary>
        /// Sanitises an auxiliary-loss weight. Negative, NaN and infinite
        /// values disable the loss rather than poisoning the graph (a plain
        /// Math.Max would let NaN through).
        /// </summary>
        private static float SanitizeLossWeight(float value)
            => float.IsFinite(value) && value > 0f ? value : 0f;

        public sealed class EpochCheckpoint
        {
            public int Epoch { get; init; }
            public TrainedModel Model { get; init; } = new();
            public double MarketOffsetScale { get; init; }
        }

        public class TrainingResult
        {
            public double TrainAccuracy { get; set; }
            public double TrainLoss { get; set; }
            public double TrainBrier { get; set; }
            public double TrainRaceLogLoss { get; set; }
            public double TrainTop3Accuracy { get; set; }
            public double ValidationAccuracy { get; set; }
            public double ValidationLoss { get; set; }
            public double ValidationBrier { get; set; }
            public double ValidationRaceLogLoss { get; set; }
            public double ValidationTop3Accuracy { get; set; }
            public double ValidationTemperature { get; init; } = 1.0;
            public double ValidationMarketLogLoss { get; init; }
            public double ValidationMarketBrier { get; init; }
            public string Objective { get; init; } = "RaceSoftmax";
            public float AuxiliaryWinLossWeight { get; init; }
            public float AuxiliaryFinishLossWeight { get; init; }
            public float AuxiliaryPlaceLossWeight { get; init; }
            public int? BestEpoch { get; init; }
            /// <summary>
            /// Diagnostic trailing-epoch weight-average metrics. Populated only
            /// when Training:SwaEpochs is greater than zero; the primary metrics
            /// and persisted model above still come from the normal best-epoch
            /// path.
            /// </summary>
            public double? SwaValidationRaceLogLoss { get; init; }
            public double? SwaValidationTop1Accuracy { get; init; }
            public double? SwaValidationTop3Accuracy { get; init; }
            public double? SwaValidationRunnerLogLoss { get; init; }
            public double? SwaValidationBrier { get; init; }
            public double? SwaValidationTemperature { get; init; }
            public int? SwaEpochsAveraged { get; init; }
            public float MarketOffsetScale { get; init; }
            public string MarketOffsetMode { get; init; } = "Logit";
            public bool MarketBlind { get; init; }
            public int Seed { get; init; }
            public string NormalizationMode { get; init; } = "PerRaceSoftmax";
            public IReadOnlyList<float> TrainingPredictions { get; set; } = Array.Empty<float>();
            public IReadOnlyList<float> TrainingLabels { get; init; } = Array.Empty<float>();
            public IReadOnlyList<int> TrainingRaceIds { get; init; } = Array.Empty<int>();
            public IReadOnlyList<float> ValidationPredictions { get; set; } = Array.Empty<float>();
            public IReadOnlyList<float> ValidationLabels { get; init; } = Array.Empty<float>();
            public IReadOnlyList<int> ValidationRaceIds { get; init; } = Array.Empty<int>();
            public IReadOnlyList<RunnerExample> ValidationExamples { get; init; } = Array.Empty<RunnerExample>();
            public string? ModelArtifactFileName { get; set; }
            public string? ModelHash { get; set; }
            public string? FeatureSchemaHash { get; set; }
            /// <summary>
            /// Optional in-memory model snapshots captured at requested epochs.
            /// </summary>
            public IReadOnlyList<EpochCheckpoint> EpochCheckpoints { get; init; } = Array.Empty<EpochCheckpoint>();
            /// <summary>
            /// In-memory model produced by this training run. It is populated
            /// even when <c>persistWeights</c> is false so the caller can build
            /// a seed ensemble from several dev-selected members.
            /// </summary>
            public TrainedModel? Model { get; init; }
        }

        /// <summary>
        /// Resolves the base probability exponent that the deployed inference
        /// runtime will apply to this result. Single-model results use the
        /// artifact's own exponent; ensemble results use the top-level
        /// artifact exponent (or the default) because members are not
        /// softened individually.
        /// </summary>
        public static double ResolveFinalProbabilityExponent(
            TrainingResult result,
            double? topLevelOverride = null)
        {
            if (result is null ||
                !string.Equals(result.Objective, "RaceSoftmax", StringComparison.OrdinalIgnoreCase))
            {
                return 1d;
            }

            if (topLevelOverride.HasValue)
            {
                return topLevelOverride.Value;
            }

            if (result.Model is not null && !result.Model.IsEnsemble)
            {
                return result.Model.ProbabilityExponent;
            }

            return TrainedModel.DefaultProbabilityExponent;
        }

        /// <summary>
        /// Applies the runtime's base final-race softening to a training
        /// result and refreshes its reported metrics. Use this on final
        /// single-model or combined-ensemble predictions before reporting or
        /// publishing a simulator snapshot; never apply it to ensemble member
        /// predictions before combination.
        /// </summary>
        public static TrainingResult ApplyFinalProbabilityExponent(
            TrainingResult result,
            double? topLevelOverride = null)
        {
            if (result is null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            double exponent = ResolveFinalProbabilityExponent(result, topLevelOverride);
            if (Math.Abs(exponent - 1d) < 1e-12)
            {
                return result;
            }

            result.ValidationPredictions = RaceMetrics.ApplyProbabilityExponent(
                result.ValidationPredictions,
                result.ValidationRaceIds,
                exponent);
            if (result.ValidationPredictions.Count > 0)
            {
                var validation = RaceMetrics.Compute(
                    result.ValidationRaceIds,
                    result.ValidationPredictions,
                    result.ValidationLabels);
                result.ValidationAccuracy = validation.Top1Accuracy;
                result.ValidationTop3Accuracy = validation.Top3Accuracy;
                result.ValidationLoss = validation.RunnerLogLoss;
                result.ValidationBrier = validation.Brier;
                result.ValidationRaceLogLoss = validation.RaceLogLoss;
            }

            if (result.TrainingPredictions.Count > 0)
            {
                result.TrainingPredictions = RaceMetrics.ApplyProbabilityExponent(
                    result.TrainingPredictions,
                    result.TrainingRaceIds,
                    exponent);
                var training = RaceMetrics.Compute(
                    result.TrainingRaceIds,
                    result.TrainingPredictions,
                    result.TrainingLabels);
                result.TrainAccuracy = training.Top1Accuracy;
                result.TrainTop3Accuracy = training.Top3Accuracy;
                result.TrainLoss = training.RunnerLogLoss;
                result.TrainBrier = training.Brier;
                result.TrainRaceLogLoss = training.RaceLogLoss;
            }

            return result;
        }


        public TrainingDataset LoadTrainingDataset(bool includeIdentifiers = false)
        {
            return LoadEncodedTrainingDataset(includeIdentifiers: includeIdentifiers);
        }

        /// <summary>
        /// Loads the history in compact form. When no saved schema is supplied
        /// the feature schema is accumulated and encoded races are staged in a
        /// temporary spool during a single chronological feature-engineering
        /// pass. Once the schema is complete the staged rows are replayed into
        /// float vectors and the large per-runner dictionaries are still
        /// released race-by-race instead of being retained for the whole
        /// history.
        /// </summary>
        public TrainingDataset LoadEncodedTrainingDataset(
            ISet<int>? includeRaceIds = null,
            bool includeIdentifiers = false,
            DateTime? minimumRaceDate = null,
            bool requireMarketPrice = false,
            ISet<int>? metadataRaceIds = null,
            bool? marketBlind = null,
            FeatureMetadata? metadataOverride = null,
            CancellationToken cancellationToken = default)
        {
            DatasetFeatureMetadata metadata;
            List<RaceExample> races;
            if (metadataOverride is not null)
            {
                // Saved-model inference uses the artifact's own schema. This
                // avoids replaying the training history just to rediscover the
                // categorical maps and guarantees the encoder matches the
                // weights it is about to feed.
                metadata = new DatasetFeatureMetadata(
                    metadataOverride.Keys.ToList(),
                    new Dictionary<string, int>(
                        metadataOverride.FeatureDimensions,
                        StringComparer.OrdinalIgnoreCase),
                    metadataOverride.StringMaps.ToDictionary(
                        pair => pair.Key,
                        pair => new Dictionary<string, int>(pair.Value),
                        StringComparer.OrdinalIgnoreCase));
                races = EncodeRacesFromDatabase(
                    metadata,
                    includeRaceIds,
                    null,
                    includeIdentifiers,
                    minimumRaceDate,
                    requireMarketPrice,
                    cancellationToken);
            }
            else
            {
                bool metadataBlind = marketBlind ?? _marketBlind;
                bool metadataFromAllIncluded = metadataRaceIds is null;
                bool includeAll = includeRaceIds is null;
                ISet<int>? combinedIncludeRaceIds;
                if (includeAll)
                {
                    combinedIncludeRaceIds = null;
                }
                else if (metadataFromAllIncluded)
                {
                    combinedIncludeRaceIds = includeRaceIds;
                }
                else
                {
                    var combined = new HashSet<int>(includeRaceIds!);
                    combined.UnionWith(metadataRaceIds!);
                    combinedIncludeRaceIds = combined;
                }

                var accumulator = new FeatureMetadataAccumulator(metadataBlind, _featureBlocks);
                using var spool = new PreparedRaceSpool(_featureBlocks);
                ProcessPreparedRaces(
                    combinedIncludeRaceIds,
                    null,
                    includeIdentifiers,
                    minimumRaceDate,
                    race =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (metadataFromAllIncluded || metadataRaceIds!.Contains(race.RaceId))
                        {
                            foreach (var row in race.Rows)
                            {
                                accumulator.ObserveRow(row);
                            }
                        }

                        if (includeAll || includeRaceIds!.Contains(race.RaceId))
                        {
                            spool.WriteRace(race);
                        }
                    },
                    requireMarketPrice);

                metadata = accumulator.Build();
                races = new List<RaceExample>();
                foreach (var preparedRace in spool.ReadRaces())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    races.Add(EncodeRace(
                        preparedRace,
                        metadata.FeatureKeys,
                        metadata.FeatureDimensions,
                        metadata.StringMaps));
                }
            }

            var normalization = new NormalizationParameters
            {
                Mean = new float[metadata.FeatureCount],
                StdDev = new float[metadata.FeatureCount]
            };

            return new TrainingDataset(
                races,
                new List<RaceExample>(),
                metadata.FeatureKeys,
                metadata.FeatureDimensions,
                metadata.StringMaps,
                normalization);
        }

        /// <summary>
        /// Splits an already-encoded chronological dataset without copying any
        /// feature vectors. The lists only hold references to the same compact
        /// <see cref="RaceExample"/> instances.
        /// </summary>
        public static TrainingDataset SplitDataset(
            TrainingDataset source,
            ISet<int> trainingRaceIds,
            ISet<int> validationRaceIds)
        {
            if (source is null)
                throw new ArgumentNullException(nameof(source));
            if (trainingRaceIds is null)
                throw new ArgumentNullException(nameof(trainingRaceIds));
            if (validationRaceIds is null)
                throw new ArgumentNullException(nameof(validationRaceIds));

            var trainingRaces = source.Races
                .Where(race => trainingRaceIds.Contains(race.RaceId))
                .ToList();
            var validationRaces = source.Races
                .Where(race => validationRaceIds.Contains(race.RaceId))
                .ToList();

            return new TrainingDataset(
                trainingRaces,
                validationRaces,
                source.FeatureKeys,
                source.FeatureDimensions,
                source.StringMaps,
                source.Normalization,
                source.FeatureIndices);
        }

        public TrainingResult Train(
            MLParameter param,
            int foldIndex,
            int foldCount,
            bool persistWeights = true,
            bool activateModel = false,
            CancellationToken cancellationToken = default)
        {
            TrainingGate.Wait(cancellationToken);
            try
            {
                var dataset = LoadTrainingDataset();
                return TrainCore(
                    param,
                    foldIndex,
                    foldCount,
                    dataset,
                    persistWeights,
                    cancellationToken: cancellationToken,
                    activateModel: activateModel);
            }
            finally
            {
                TrainingGate.Release();
            }
        }
        public record PricedSubsetMetrics(double Accuracy, double LogLoss, double Brier, int RaceCount, int RunnerCount);

        /// <summary>
        /// Evaluates only the runners that had a pre-off price and only races
        /// whose winner was priced. Predictions are renormalised within each
        /// race. This is a diagnostic subset: live rows have prices for every
        /// runner, so the full-field metric remains the closer deployment proxy.
        /// </summary>
        public static PricedSubsetMetrics ComputePricedSubsetMetrics(TrainingResult result)
        {
            if (result is null)
                throw new ArgumentNullException(nameof(result));

            var predictions = result.ValidationPredictions;
            var labels = result.ValidationLabels;
            var raceIds = result.ValidationRaceIds;
            var examples = result.ValidationExamples;
            int count = predictions.Count;
            if (count == 0 || labels.Count != count || raceIds.Count != count || examples.Count != count)
            {
                return new PricedSubsetMetrics(0, 0, 0, 0, 0);
            }

            double logLoss = 0;
            double brier = 0;
            int runnerCount = 0;
            int raceCount = 0;
            int correct = 0;

            foreach (var group in raceIds.Select((raceId, index) => (raceId, index)).GroupBy(x => x.raceId))
            {
                var indices = group
                    .Select(x => x.index)
                    .Where(i => examples[i].HasMarketPrice)
                    .ToList();
                if (indices.Count < 2)
                {
                    continue;
                }

                var trueIndices = indices.Where(i => labels[i] >= 0.5f).ToList();
                if (trueIndices.Count == 0)
                {
                    // The winner had no price; a priced-subset accuracy or loss
                    // cannot be interpreted for this race.
                    continue;
                }

                double sum = 0;
                foreach (var i in indices)
                {
                    if (float.IsFinite(predictions[i]) && predictions[i] > 0f)
                    {
                        sum += predictions[i];
                    }
                }
                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    continue;
                }

                int bestIndex = indices[0];
                double bestProbability = double.NegativeInfinity;
                foreach (var i in indices)
                {
                    double probability = Math.Max(0f, predictions[i]) / sum;
                    if (probability > bestProbability)
                    {
                        bestProbability = probability;
                        bestIndex = i;
                    }

                    double q = Math.Clamp(probability, 1e-7, 1d - 1e-7);
                    double y = labels[i];
                    logLoss -= y * Math.Log(q) + (1d - y) * Math.Log(1d - q);
                    brier += (q - y) * (q - y);
                    runnerCount++;
                }

                raceCount++;
                if (trueIndices.Contains(bestIndex))
                {
                    correct++;
                }
            }

            if (runnerCount == 0 || raceCount == 0)
            {
                return new PricedSubsetMetrics(0, 0, 0, 0, 0);
            }

            return new PricedSubsetMetrics(
                (double)correct / raceCount,
                logLoss / runnerCount,
                brier / runnerCount,
                raceCount,
                runnerCount);
        }

        private static double ComputeWinnerAccuracy(IReadOnlyList<int> raceIds,
            IReadOnlyList<float> preds, IReadOnlyList<float> labels)
        {
            var grouped = raceIds.Select((raceId, idx) => new { raceId, idx })
                                 .GroupBy(x => x.raceId);

            int correct = 0;
            int total = 0;

            foreach (var group in grouped)
            {
                total++;
                var bestPred = group.OrderByDescending(g => preds[g.idx]).First().idx;
                var trueIdx = group.OrderByDescending(g => labels[g.idx]).First().idx;
                if (bestPred == trueIdx) correct++;
            }

            return total == 0 ? 0 : (double)correct / total;
        }


        private TrainingDataset BuildTrainingDataset(
        PreparedDataset trainingPrepared,
        PreparedDataset validationPrepared)
        {
            if (trainingPrepared is null)
                throw new ArgumentNullException(nameof(trainingPrepared));
            if (validationPrepared is null)
                throw new ArgumentNullException(nameof(validationPrepared));

            var metadataSource = trainingPrepared.RowCount > 0 ? trainingPrepared : validationPrepared;
            var metadataRows = trainingPrepared.RowCount > 0
                ? trainingPrepared.Rows.ToList()
                : metadataSource.Rows.ToList();

            var metadata = BuildFeatureMetadata(metadataSource, metadataRows, _marketBlind);
            int featureCount = metadata.FeatureCount;
            var trainRaces = EncodeRaces(trainingPrepared.Races, metadata.FeatureKeys, metadata.FeatureDimensions, metadata.StringMaps);
            var validationRaces = EncodeRaces(validationPrepared.Races, metadata.FeatureKeys, metadata.FeatureDimensions, metadata.StringMaps);

            var normalization = new NormalizationParameters
            {
                Mean = new float[featureCount],
                StdDev = new float[featureCount]
            };

            return new TrainingDataset(trainRaces, validationRaces, metadata.FeatureKeys, metadata.FeatureDimensions, metadata.StringMaps, normalization);
        }

        public TrainingResult Train(
            MLParameter param,
            TrainingDataset.PreparedDataset dataset,
            int foldIndex,
            int foldCount,
            bool persistWeights = true,
            float? temperatureOverride = null,
            bool activateModel = false,
            CancellationToken cancellationToken = default)
        {
            var trainingDataset = BuildFoldTrainingDataset(dataset, foldIndex, foldCount);
            return Train(
                param,
                foldIndex,
                foldCount,
                trainingDataset,
                persistWeights,
                temperatureOverride,
                cancellationToken: cancellationToken,
                activateModel: activateModel);
        }

        /// <summary>
        /// Slices the prepared chronological rows for one walk-forward fold and
        /// encodes them once. A hyperparameter sweep can cache the result and reuse
        /// it for every model with the same fold layout.
        /// </summary>
        public TrainingDataset BuildFoldTrainingDataset(
            TrainingDataset.PreparedDataset dataset,
            int foldIndex,
            int foldCount)
        {
            if (dataset is null)
                throw new ArgumentNullException(nameof(dataset));

            int totalRaces = dataset.Races.Count;
            if (foldCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(foldCount));
            if (foldIndex < 0 || foldIndex >= foldCount)
                throw new ArgumentOutOfRangeException(nameof(foldIndex));

            int foldSize = totalRaces / foldCount;
            int valStart = foldIndex * foldSize;
            int valEnd = foldIndex == foldCount - 1 ? totalRaces : valStart + foldSize;

            if (valStart <= 0)
            {
                throw new InvalidOperationException("Walk-forward fold has no earlier races to train on.");
            }

            // The prepared rows come from a single chronological pass, and every row's
            // features only depend on races that occurred before it. Re-preparing the
            // database for a fold would therefore reproduce exactly these values, so
            // slice the prepared rows instead of scanning and engineering the whole
            // history again for every fold and every model.
            var trainingPrepared = new TrainingDataset.PreparedDataset(
                dataset.Races.Take(valStart).ToList());
            var validationPrepared = valEnd > valStart
                ? new TrainingDataset.PreparedDataset(
                    dataset.Races.Skip(valStart).Take(valEnd - valStart).ToList())
                : new TrainingDataset.PreparedDataset(
                    new List<TrainingDataset.PreparedDataset.PreparedRace>());

            return BuildTrainingDataset(trainingPrepared, validationPrepared);
        }

        /// <summary>
        /// Slices an already-encoded chronological dataset for a walk-forward
        /// fold. This is the low-memory counterpart used by the training
        /// screens: no dictionaries are rebuilt and no feature vectors are
        /// copied.
        /// </summary>
        public TrainingDataset BuildFoldTrainingDataset(
            TrainingDataset dataset,
            int foldIndex,
            int foldCount)
        {
            if (dataset is null)
                throw new ArgumentNullException(nameof(dataset));

            int totalRaces = dataset.Races.Count;
            if (foldCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(foldCount));
            if (foldIndex < 0 || foldIndex >= foldCount)
                throw new ArgumentOutOfRangeException(nameof(foldIndex));

            int foldSize = totalRaces / foldCount;
            int valStart = foldIndex * foldSize;
            int valEnd = foldIndex == foldCount - 1 ? totalRaces : valStart + foldSize;

            if (valStart <= 0)
            {
                throw new InvalidOperationException("Walk-forward fold has no earlier races to train on.");
            }

            var trainingRaces = dataset.Races.Take(valStart).ToList();
            var validationRaces = valEnd > valStart
                ? dataset.Races.Skip(valStart).Take(valEnd - valStart).ToList()
                : new List<RaceExample>();

            return new TrainingDataset(
                trainingRaces,
                validationRaces,
                dataset.FeatureKeys,
                dataset.FeatureDimensions,
                dataset.StringMaps,
                dataset.Normalization,
                dataset.FeatureIndices);
        }

        public TrainingResult Train(
            MLParameter param,
            int foldIndex,
            int foldCount,
            TrainingDataset dataset,
            bool persistWeights = true,
            float? temperatureOverride = null,
            bool earlyStopOnValidation = true,
            double blendModelWeight = 1d,
            double blendMarketWeight = 0d,
            bool activateModel = false,
            CancellationToken cancellationToken = default,
            IReadOnlyCollection<int>? checkpointEpochs = null)
        {
            TrainingGate.Wait(cancellationToken);
            try
            {
                return TrainCore(
                    param,
                    foldIndex,
                    foldCount,
                    dataset,
                    persistWeights,
                    temperatureOverride,
                    earlyStopOnValidation,
                    blendModelWeight,
                    blendMarketWeight,
                    activateModel,
                    cancellationToken,
                    checkpointEpochs);
            }
            finally
            {
                TrainingGate.Release();
            }
        }

        private TrainingResult TrainCore(
            MLParameter param,
            int foldIndex,
            int foldCount,
            TrainingDataset dataset,
            bool persistWeights = true,
            float? temperatureOverride = null,
            bool earlyStopOnValidation = true,
            double blendModelWeight = 1d,
            double blendMarketWeight = 0d,
            bool activateModel = false,
            CancellationToken cancellationToken = default,
            IReadOnlyCollection<int>? checkpointEpochs = null)
        {
            if (dataset is null)
                throw new ArgumentNullException(nameof(dataset));

            var objective = string.IsNullOrWhiteSpace(param.Objective) ? _objective : param.Objective;
            if (!string.Equals(objective, "Binary", StringComparison.OrdinalIgnoreCase))
            {
                return TrainRaceSoftmax(
                    param,
                    dataset,
                    persistWeights,
                    temperatureOverride,
                    earlyStopOnValidation,
                    blendModelWeight,
                    blendMarketWeight,
                    activateModel,
                    cancellationToken,
                    checkpointEpochs);
            }

            var gpus = tf.config.list_physical_devices("GPU");
            if (gpus.Length > 0)
            {
                try { tf.config.experimental.set_memory_growth(gpus[0], true); } catch { }
            }

            int binarySeed = param.Seed ?? _seed;

            _ = foldIndex;
            _ = foldCount;

            var trainExamples = dataset.TrainingRaces
                .SelectMany(r => r.Runners)
                .ToList();
            var valExamples = dataset.ValidationRaces
                .SelectMany(r => r.Runners)
                .ToList();

            int featureCount = dataset.FeatureCount;
            var trainLabels = trainExamples.Select(r => r.Label).ToArray();
            var trainRaceIds = trainExamples.Select(r => r.RaceId).ToArray();
            var valLabels = valExamples.Select(r => r.Label).ToArray();
            var valRaceIds = valExamples.Select(r => r.RaceId).ToArray();

            var means = new float[featureCount];
            var stdDevs = new float[featureCount];

            if (trainExamples.Count > 0)
            {
                for (int j = 0; j < featureCount; j++)
                {
                    double sum = 0;
                    for (int i = 0; i < trainExamples.Count; i++)
                    {
                        sum += trainExamples[i].Features[j];
                    }
                    means[j] = (float)(sum / trainExamples.Count);
                }

                for (int j = 0; j < featureCount; j++)
                {
                    double variance = 0;
                    for (int i = 0; i < trainExamples.Count; i++)
                    {
                        double diff = trainExamples[i].Features[j] - means[j];
                        variance += diff * diff;
                    }
                    stdDevs[j] = (float)Math.Sqrt(variance / trainExamples.Count);
                    if (stdDevs[j] == 0f)
                    {
                        stdDevs[j] = 1f;
                    }
                }
            }
            else
            {
                for (int j = 0; j < featureCount; j++)
                {
                    stdDevs[j] = 1f;
                }
            }

            // Normalise one batch at a time rather than materialising a full
            // float[,] copy of the history and then a second full NDArray copy.
            // The encoded feature vectors are already compact, so peak memory
            // stays close to the dataset itself.
            static void FillBatch(
                IReadOnlyList<RunnerExample> source,
                int start,
                int count,
                int featureCount,
                float[] means,
                float[] stdDevs,
                float[,] features,
                float[,] labels)
            {
                for (int i = 0; i < count; i++)
                {
                    var example = source[start + i];
                    var row = example.Features;
                    for (int j = 0; j < featureCount; j++)
                    {
                        features[i, j] = (row[j] - means[j]) / stdDevs[j];
                    }
                    labels[i, 0] = example.Label;
                }
            }

            var graph = tf.Graph().as_default();
            // Reset scoped to this method (see DefaultGraphReset): also runs
            // on failure paths, which previously skipped it entirely.
            using var graphReset = new DefaultGraphReset();
            try { tf.set_random_seed(binarySeed); }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[train] set_random_seed({binarySeed}) failed; this run will not be reproducible: {ex.Message}");
            }

            var x = tf.placeholder(tf.float32, shape: new TensorShape(-1, featureCount), name: "x");
            var y = tf.placeholder(tf.float32, shape: new TensorShape(-1, 1), name: "y");
            var finishTarget = tf.placeholder(tf.float32, shape: new TensorShape(-1, 1), name: "finishTarget");
            var finishMask = tf.placeholder(tf.float32, shape: new TensorShape(-1, 1), name: "finishMask");
            Tensor trainingLayer = x;
            Tensor inferenceLayer = x;
            int inputDim = featureCount;
            var hiddenWeightVars = new List<ResourceVariable>();
            var hiddenBiasVars = new List<ResourceVariable>();
            for (int i = 0; i < param.Layers; i++)
            {
                // He initialisation. N(0, 1) (the previous default) made the initial
                // activations and logits enormous for 300+ features, so the network
                // spent its first epochs recovering instead of learning.
                var stdDev = (float)Math.Sqrt(2.0 / Math.Max(1, inputDim));
                var w = tf.Variable(tf.random.normal((inputDim, param.Units), stddev: stdDev), name: $"w{i}");
                var b = tf.Variable(tf.zeros(param.Units), name: $"b{i}");
                hiddenWeightVars.Add(w);
                hiddenBiasVars.Add(b);
                trainingLayer = tf.nn.relu(tf.matmul(trainingLayer, w) + b);
                inferenceLayer = tf.nn.relu(tf.matmul(inferenceLayer, w) + b);
                if (param.Dropout > 0)
                {
                    trainingLayer = tf.nn.dropout(trainingLayer, rate: (float)param.Dropout);
                }
                inputDim = param.Units;
            }

            var wOut = tf.Variable(tf.random.normal((inputDim, 1), stddev: (float)Math.Sqrt(1.0 / Math.Max(1, inputDim))), name: "wOut");
            var bOut = tf.Variable(tf.zeros(1), name: "bOut");
            var trainingLogits = tf.matmul(trainingLayer, wOut) + bOut;
            var inferenceLogits = tf.matmul(inferenceLayer, wOut) + bOut;

            // The binary objective already supervises the winner label, so only
            // the finishing-position auxiliary head is added here. RaceSoftmax
            // also receives an auxiliary pointwise win head.
            float binaryAuxFinishWeight = _auxiliaryFinishLossWeight;
            ResourceVariable? wAuxFinish = null;
            ResourceVariable? bAuxFinish = null;
            Tensor auxFinishLoss = tf.constant(0f);
            if (binaryAuxFinishWeight > 0f)
            {
                float auxStdDev = (float)Math.Sqrt(1.0 / Math.Max(1, inputDim));
                wAuxFinish = tf.Variable(
                    tf.random.normal((inputDim, 1), stddev: auxStdDev),
                    name: "wAuxFinish");
                bAuxFinish = tf.Variable(tf.zeros(1), name: "bAuxFinish");
                var auxFinishLogits = tf.matmul(trainingLayer, wAuxFinish) + bAuxFinish;
                var perRunnerFinishLoss = tf.nn.sigmoid_cross_entropy_with_logits(
                    labels: finishTarget,
                    logits: auxFinishLogits);
                auxFinishLoss = tf.reduce_sum(perRunnerFinishLoss * finishMask) /
                                tf.maximum(tf.reduce_sum(finishMask), tf.constant(1f));
            }

            var trainingDataLoss = tf.reduce_mean(tf.nn.sigmoid_cross_entropy_with_logits(labels: y, logits: trainingLogits));
            var evaluationLoss = tf.reduce_mean(tf.nn.sigmoid_cross_entropy_with_logits(labels: y, logits: inferenceLogits));
            Tensor l2Penalty = tf.constant(0f);
            foreach (var weight in hiddenWeightVars)
            {
                l2Penalty += tf.reduce_sum(tf.square(weight));
            }
            l2Penalty += tf.reduce_sum(tf.square(wOut));
            if (wAuxFinish is not null)
            {
                l2Penalty += tf.reduce_sum(tf.square(wAuxFinish));
            }
            var totalLoss = trainingDataLoss + (l2Penalty * _l2WeightDecay);
            if (binaryAuxFinishWeight > 0f)
            {
                totalLoss = totalLoss + (binaryAuxFinishWeight * auxFinishLoss);
            }
            var optimizer = tf.train.AdamOptimizer((float)param.LearningRate).minimize(totalLoss);

            // Inference always uses the non-dropout branch so validation metrics
            // and persisted predictions are deterministic and match the live
            // forward pass in AIOddsCalculator.
            var prediction = tf.sigmoid(inferenceLogits);
            var rnd = new Random(binarySeed);
            var trainableVariables = tf.trainable_variables();
            using var sess = tf.Session(graph);
            sess.run(tf.global_variables_initializer());

            var trainPreds = new float[trainLabels.Length];
            var valPreds = new float[valLabels.Length];
            var epochPredBuffer = new float[trainLabels.Length];

            double ComputeDatasetMetrics(IReadOnlyList<RunnerExample> examples, float[] preds)
            {
                int count = examples.Count;
                if (preds.Length != count)
                    throw new ArgumentException("Prediction buffer size must match example count.", nameof(preds));

                if (count == 0)
                {
                    return 0;
                }

                const int evalBatchSize = 8192;
                double weightedLoss = 0;
                int totalExamples = 0;

                for (int start = 0; start < count; start += evalBatchSize)
                {
                    int batchCount = Math.Min(evalBatchSize, count - start);
                    var featureBatch = new float[batchCount, featureCount];
                    var labelBatch = new float[batchCount, 1];
                    FillBatch(examples, start, batchCount, featureCount, means, stdDevs, featureBatch, labelBatch);

                    var results = sess.run(new[] { evaluationLoss, prediction },
                        new FeedItem(x, np.array(featureBatch, dtype: tf.float32)),
                        new FeedItem(y, np.array(labelBatch, dtype: tf.float32)));

                    var chunkLoss = results[0].ToArray<float>()[0];
                    var chunkPreds = results[1].ToArray<float>();
                    Array.Copy(chunkPreds, 0, preds, start, batchCount);
                    weightedLoss += chunkLoss * batchCount;
                    totalExamples += batchCount;
                }

                return totalExamples > 0 ? weightedLoss / totalExamples : 0;
            }

            double trainLoss = 0;
            double valLoss = 0;
            double trainBrier = 0;
            double valBrier = 0;
            double trainAcc = 0;
            double valAcc = 0;
            double validationTemperature = 1.0;
            int bestEpoch = -1;
            double bestValidationLoss = double.MaxValue;
            NDArray[]? bestVariableValues = null;
            var valEpochPredBuffer = new float[valLabels.Length];
            HyperparameterStarted(param, trainLabels.Length, valLabels.Length, featureCount);

            try
            {
                if (param.BatchSize <= 0)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(param.BatchSize),
                        param.BatchSize,
                        "Batch size must be greater than zero.");
                }

                for (int epoch = 0; epoch < param.Epochs; epoch++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var indices = new int[trainExamples.Count];
                    for (int i = 0; i < indices.Length; i++)
                    {
                        indices[i] = i;
                    }
                    for (int i = indices.Length - 1; i > 0; i--)
                    {
                        int j = rnd.Next(i + 1);
                        (indices[i], indices[j]) = (indices[j], indices[i]);
                    }
                    for (int start = 0; start < indices.Length; start += param.BatchSize)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        int batchCount = Math.Min(param.BatchSize, indices.Length - start);
                        if (batchCount <= 0)
                        {
                            continue;
                        }

                        // Build and normalise only the current mini-batch. The
                        // previous path first copied every training row into a
                        // full float[,] and then into a full NDArray.
                        var batchFeatures = new float[batchCount, featureCount];
                        var batchLabels = new float[batchCount, 1];
                        var batchFinishTargets = new float[batchCount, 1];
                        var batchFinishMask = new float[batchCount, 1];
                        for (int i = 0; i < batchCount; i++)
                        {
                            var example = trainExamples[indices[start + i]];
                            var row = example.Features;
                            for (int j = 0; j < featureCount; j++)
                            {
                                batchFeatures[i, j] = (row[j] - means[j]) / stdDevs[j];
                            }
                            batchLabels[i, 0] = example.Label;
                            if (example.HasFinishTarget)
                            {
                                batchFinishTargets[i, 0] = example.FinishTarget;
                                batchFinishMask[i, 0] = 1f;
                            }
                        }

                        if (binaryAuxFinishWeight > 0f)
                        {
                            sess.run(
                                optimizer,
                                new FeedItem(x, np.array(batchFeatures, dtype: tf.float32)),
                                new FeedItem(y, np.array(batchLabels, dtype: tf.float32)),
                                new FeedItem(finishTarget, np.array(batchFinishTargets, dtype: tf.float32)),
                                new FeedItem(finishMask, np.array(batchFinishMask, dtype: tf.float32)));
                        }
                        else
                        {
                            sess.run(
                                optimizer,
                                new FeedItem(x, np.array(batchFeatures, dtype: tf.float32)),
                                new FeedItem(y, np.array(batchLabels, dtype: tf.float32)));
                        }
                    }

                    bool shouldLog = ((epoch + 1) % _evaluationFrequency == 0) || epoch == param.Epochs - 1;
                    if (shouldLog)
                    {
                        _ = ComputeDatasetMetrics(trainExamples, epochPredBuffer);
                        NormalizePerRace(epochPredBuffer, trainRaceIds);
                        var epochLoss = RaceSoftmaxCalibration.ComputeLogLossScore(epochPredBuffer, trainLabels);
                        var epochAcc = trainLabels.Length > 0 ? ComputeWinnerAccuracy(trainRaceIds, epochPredBuffer, trainLabels) : 0;
                        Console.WriteLine($"Epoch {epoch + 1}/{param.Epochs} - per-race loss: {epochLoss:F4} - winner acc: {epochAcc:F4}");
                    }

                    if (earlyStopOnValidation && valLabels.Length > 0)
                    {
                        _ = ComputeDatasetMetrics(valExamples, valEpochPredBuffer);
                        NormalizePerRace(valEpochPredBuffer, valRaceIds);
                        double epochValidationLoss = RaceSoftmaxCalibration.ComputeLogLossScore(valEpochPredBuffer, valLabels);

                        if (double.IsFinite(epochValidationLoss) &&
                            (bestVariableValues is null || epochValidationLoss < bestValidationLoss - 1e-6))
                        {
                            bestValidationLoss = epochValidationLoss;
                            bestEpoch = epoch;
                            bestVariableValues = sess.run(trainableVariables);
                        }
                        else if (_earlyStoppingPatience > 0 &&
                                 bestEpoch >= 0 &&
                                 epoch - bestEpoch >= _earlyStoppingPatience)
                        {
                            Console.WriteLine(
                                $"Early stopping at epoch {epoch + 1}/{param.Epochs}; best validation loss {bestValidationLoss:F4} at epoch {bestEpoch + 1}.");
                            break;
                        }
                    }
                }

                if (!earlyStopOnValidation)
                {
                    bestEpoch = param.Epochs - 1;
                }

                if (bestVariableValues is not null && trainableVariables.Length > 0)
                {
                    var restoreOps = trainableVariables
                        .Select((variable, index) => tf.assign(variable, bestVariableValues[index]))
                        .ToArray();
                    sess.run(restoreOps);
                }

                _ = ComputeDatasetMetrics(trainExamples, trainPreds);
                _ = ComputeDatasetMetrics(valExamples, valPreds);

                // The live pipeline normalises probabilities within each race
                // before they are used, so validation and early stopping must
                // use the same probability space.
                NormalizePerRace(trainPreds, trainRaceIds);
                NormalizePerRace(valPreds, valRaceIds);

                validationTemperature = temperatureOverride.HasValue
                    ? temperatureOverride.Value
                    : (valPreds.Length > 0 && valLabels.Length == valPreds.Length
                        ? RaceSoftmaxCalibration.FitTemperaturePerRace(valPreds, valLabels, valRaceIds)
                        : 1.0);

                RaceSoftmaxCalibration.ApplyTemperaturePerRace(valPreds, valRaceIds, validationTemperature);
                RaceSoftmaxCalibration.ApplyTemperaturePerRace(trainPreds, trainRaceIds, validationTemperature);

                trainLoss = RaceSoftmaxCalibration.ComputeLogLossScore(trainPreds, trainLabels);
                trainBrier = RaceSoftmaxCalibration.ComputeBrierScore(trainPreds, trainLabels);
                valLoss = RaceSoftmaxCalibration.ComputeLogLossScore(valPreds, valLabels);
                valBrier = RaceSoftmaxCalibration.ComputeBrierScore(valPreds, valLabels);

                trainAcc = trainPreds.Length > 0 ? ComputeWinnerAccuracy(trainRaceIds, trainPreds, trainLabels) : 0;
                valAcc = valPreds.Length > 0 ? ComputeWinnerAccuracy(valRaceIds, valPreds, valLabels) : 0;
            }
            catch (Exception ex)
            {
                HyperparameterFailed(param, ex);
                throw;
            }
            var hiddenLayers = new List<LayerWeights>();
            foreach (var (wVar, bVar) in hiddenWeightVars.Zip(hiddenBiasVars, (wVar, bVar) => (wVar, bVar)))
            {
                var weightArray = ToJagged2D(sess.run(wVar));
                var biasArray = sess.run(bVar).ToArray<float>();
                hiddenLayers.Add(new LayerWeights { Weights = weightArray, Bias = biasArray });
            }

            var outputLayer = new LayerWeights
            {
                Weights = ToJagged2D(sess.run(wOut)),
                Bias = sess.run(bOut).ToArray<float>()
            };
            var featureKeys = dataset.FeatureKeys;
            var featureDims = dataset.FeatureDimensions;
            var stringMaps = dataset.StringMaps;

            var model = new TrainedModel
            {
                HiddenLayers = hiddenLayers,
                OutputLayer = outputLayer,
                Temperature = temperatureOverride ?? (float)validationTemperature,
                Objective = "Binary",
                AuxiliaryWinLossWeight = 0f,
                AuxiliaryFinishLossWeight = binaryAuxFinishWeight,
                MarketOffsetScale = 0f,
                NormalizationMode = "PerRaceNormalized",
                Seed = binarySeed,
                Metadata = new FeatureMetadata
                {
                    Keys = new List<string>(featureKeys),
                    FeatureDimensions = new Dictionary<string, int>(featureDims),
                    StringMaps = stringMaps.ToDictionary(
                        kvp => kvp.Key,
                        kvp => new Dictionary<string, int>(kvp.Value))
                },
                Normalization = new NormalizationParameters
                {
                    Mean = (float[])means.Clone(),
                    StdDev = (float[])stdDevs.Clone()
                }
            };
            model.FeatureSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(model.Metadata);
            model.TrainedUtc = DateTime.UtcNow;

            ModelArtifact? artifact = null;
            if (persistWeights)
            {
                artifact = PersistTrainedModel(model, activateModel);
            }

            HyperparameterCompleted(param, trainAcc, valAcc, trainLoss, valLoss, trainBrier, valBrier);

            try { Tensorflow.ops.reset_default_graph(); } catch { }

            return new TrainingResult
            {
                TrainAccuracy = trainAcc,
                TrainLoss = trainLoss,
                TrainBrier = trainBrier,
                ValidationAccuracy = valAcc,
                ValidationLoss = valLoss,
                ValidationBrier = valBrier,
                ValidationTemperature = validationTemperature,
                Objective = "Binary",
                AuxiliaryWinLossWeight = 0f,
                AuxiliaryFinishLossWeight = binaryAuxFinishWeight,
                BestEpoch = bestEpoch >= 0 ? bestEpoch : null,
                MarketOffsetScale = 0f,
                Seed = param.Seed ?? _seed,
                NormalizationMode = "PerRaceNormalized",
                TrainingPredictions = Array.AsReadOnly(trainPreds),
                TrainingLabels = Array.AsReadOnly(trainLabels),
                TrainingRaceIds = Array.AsReadOnly(trainRaceIds),
                ValidationPredictions = Array.AsReadOnly(valPreds),
                ValidationLabels = Array.AsReadOnly(valLabels),
                ValidationRaceIds = Array.AsReadOnly(valRaceIds),
                ValidationExamples = new ReadOnlyCollection<RunnerExample>(valExamples),
                ModelArtifactFileName = artifact?.FileName,
                ModelHash = artifact?.Sha256,
                FeatureSchemaHash = model.FeatureSchemaHash
            };
            static float[][] ToJagged2D(NDArray array)
            {
                if (array.ndim != 2)
                    throw new InvalidOperationException($"Expected 2-D tensor but received rank {array.ndim}");

                var shape = array.shape;
                int rows = (int)shape[0];
                int cols = (int)shape[1];
                var flat = array.ToArray<float>();
                var result = new float[rows][];
                for (int r = 0; r < rows; r++)
                {
                    var row = new float[cols];
                    Array.Copy(flat, r * cols, row, 0, cols);
                    result[r] = row;
                }
                return result;
            }
        }
        public TrainingDataset LoadTrainingDataset(
            ISet<int> trainingRaceIds,
            ISet<int> validationRaceIds,
            bool includeIdentifiers = false,
            bool requireMarketPrice = false,
            ISet<int>? metadataRaceIds = null,
            bool? marketBlind = null,
            CancellationToken cancellationToken = default)
        {
            if (trainingRaceIds is null)
                throw new ArgumentNullException(nameof(trainingRaceIds));
            if (validationRaceIds is null)
                throw new ArgumentNullException(nameof(validationRaceIds));

            // One chronological pass is enough: state advances over every race
            // regardless of which races are returned, so the second scan that this
            // method used to perform reproduced identical feature values.
            return LoadTrainingDatasetSinglePass(
                trainingRaceIds,
                validationRaceIds,
                includeIdentifiers,
                requireMarketPrice: requireMarketPrice,
                metadataRaceIds: metadataRaceIds,
                marketBlind: marketBlind,
                cancellationToken: cancellationToken);
        }

        /// <summary>
        /// Builds both the holdout dataset and the full-data dataset from one
        /// feature-engineering pass. Used by TrainAI so that the final retrain does
        /// not scan and engineer the whole history a second time.
        /// </summary>
        public (TrainingDataset Holdout, TrainingDataset Full) LoadTrainingDatasetsSinglePass(
            ISet<int> trainingRaceIds,
            ISet<int> validationRaceIds,
            bool includeIdentifiers = false,
            DateTime? minimumRaceDate = null,
            bool requireMarketPrice = false,
            ISet<int>? metadataRaceIds = null,
            bool? marketBlind = null,
            CancellationToken cancellationToken = default)
        {
            if (trainingRaceIds is null) throw new ArgumentNullException(nameof(trainingRaceIds));
            if (validationRaceIds is null) throw new ArgumentNullException(nameof(validationRaceIds));

            var included = new HashSet<int>(trainingRaceIds);
            included.UnionWith(validationRaceIds);

            // Both views share the same encoded RaceExample instances; only the
            // small list of references is duplicated.
            var full = LoadEncodedTrainingDataset(
                included,
                includeIdentifiers,
                minimumRaceDate,
                requireMarketPrice,
                metadataRaceIds,
                marketBlind,
                cancellationToken: cancellationToken);
            var holdout = SplitDataset(full, trainingRaceIds, validationRaceIds);
            return (holdout, full);
        }

        /// <summary>
        /// Builds a train/validation dataset with a single feature-engineering pass.
        /// Existing validation rows keep the chronological history of earlier races,
        /// including earlier validation rows, exactly like the two-pass overload.
        /// </summary>
        public TrainingDataset LoadTrainingDatasetSinglePass(
            ISet<int> trainingRaceIds,
            ISet<int> validationRaceIds,
            bool includeIdentifiers = false,
            DateTime? minimumRaceDate = null,
            bool requireMarketPrice = false,
            ISet<int>? metadataRaceIds = null,
            bool? marketBlind = null,
            CancellationToken cancellationToken = default)
        {
            if (trainingRaceIds is null) throw new ArgumentNullException(nameof(trainingRaceIds));
            if (validationRaceIds is null) throw new ArgumentNullException(nameof(validationRaceIds));

            var included = new HashSet<int>(trainingRaceIds);
            included.UnionWith(validationRaceIds);

            var full = LoadEncodedTrainingDataset(
                included,
                includeIdentifiers,
                minimumRaceDate,
                requireMarketPrice,
                metadataRaceIds,
                marketBlind,
                cancellationToken: cancellationToken);
            return SplitDataset(full, trainingRaceIds, validationRaceIds);
        }

        private static void HyperparameterStarted(MLParameter param, int trainExampleCount, int validationExampleCount, int featureCount)
        {
            Console.WriteLine(
                "[Hyperparameter] Training started | layers: {0}, units: {1}, dropout: {2}, lr: {3}, epochs: {4}, batch: {5}, train examples: {6}, val examples: {7}, features: {8}",
                param.Layers,
                param.Units,
                param.Dropout,
                param.LearningRate,
                param.Epochs,
                param.BatchSize,
                trainExampleCount,
                validationExampleCount,
                featureCount);
        }

        private static void HyperparameterCompleted(
            MLParameter param,
            double trainAccuracy,
            double validationAccuracy,
            double trainLoss,
            double validationLoss,
            double trainBrier,
            double validationBrier,
            double trainRaceLogLoss = 0,
            double validationRaceLogLoss = 0,
            double validationTop3Accuracy = 0)
        {
            Console.WriteLine(
                "[Hyperparameter] Training complete | layers: {0}, units: {1}, epochs: {2}, train acc: {3:F4}, val acc: {4:F4}, train loss: {5:F4}, val loss: {6:F4}, train brier: {7:F4}, val brier: {8:F4}, train race LL: {9:F4}, val race LL: {10:F4}, val top3: {11:F4}",
                param.Layers,
                param.Units,
                param.Epochs,
                trainAccuracy,
                validationAccuracy,
                trainLoss,
                validationLoss,
                trainBrier,
                validationBrier,
                trainRaceLogLoss,
                validationRaceLogLoss,
                validationTop3Accuracy);
        }
        public record RunnerProbability(int RaceId, int? ClothNumber, string? HorseName, string? SelectionId, double Probability);

        public TrainedModel? LoadLatestTrainedModel()
        {
            var weightPath = ModelArtifactStore.ResolveActivePath(_modelDirectory);
            if (string.IsNullOrWhiteSpace(weightPath) || !File.Exists(weightPath))
            {
                Console.Error.WriteLine($"[AI] Trained weight file not found in {_modelDirectory}.");
                return null;
            }

            try
            {
                var json = File.ReadAllText(weightPath);
                var model = JsonSerializer.Deserialize<TrainedModel>(json);
                if (model == null)
                {
                    Console.Error.WriteLine("[AI] Failed to deserialize trained weight file; model was null.");
                }
                return model;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[AI] Failed to load trained model: {ex.Message}");
                return null;
            }
        }

        public IReadOnlyList<RunnerProbability> PredictRaceProbabilities(
            TrainingDataset.PreparedDataset.PreparedRace race,
            TrainedModel model)
        {
            if (race is null)
                throw new ArgumentNullException(nameof(race));
            if (model is null)
                throw new ArgumentNullException(nameof(model));

            var runtime = TrainedModelRuntime.FromModel(model, _modelDirectory, out _);
            if (runtime is null || !runtime.IsRaceSoftmax)
            {
                return Array.Empty<RunnerProbability>();
            }

            var rows = race.Rows
                .Where(row => row is not null)
                .Select(row => (IDictionary<string, object?>)row)
                .ToList();
            if (rows.Count == 0 || !runtime.TryPredictRace(rows, out var probabilities))
            {
                return Array.Empty<RunnerProbability>();
            }

            var results = new List<RunnerProbability>(rows.Count);
            for (var i = 0; i < rows.Count && i < probabilities.Length; i++)
            {
                var row = rows[i];
                int? clothNumber = null;
                if (row.TryGetValue("SaddleclothNumber", out var clothObj) &&
                    TrainingDataset.PreparedDataset.TryConvertToInt32(clothObj, out var cloth))
                {
                    clothNumber = cloth;
                }

                string? selectionId = null;
                if (row.TryGetValue("SelectionId", out var selectionObj) && selectionObj is not null)
                {
                    selectionId = selectionObj.ToString();
                }

                string? horseName = null;
                if (row.TryGetValue("HorseName", out var horseObj) && horseObj is not null)
                {
                    horseName = horseObj.ToString();
                }

                var probability = probabilities[i];
                if (double.IsFinite(probability) && probability > 0)
                {
                    results.Add(new RunnerProbability(
                        race.RaceId,
                        clothNumber,
                        horseName,
                        selectionId,
                        probability));
                }
            }

            return results;
        }

        private static double Sigmoid(double value)
        {
            if (value >= 0)
            {
                var z = Math.Exp(-value);
                return 1d / (1d + z);
            }
            else
            {
                var z = Math.Exp(value);
                return z / (1d + z);
            }
        }
        private static void HyperparameterFailed(MLParameter param, Exception exception)
        {
            Console.Error.WriteLine(
                "[Hyperparameter] Training failed | layers: {0}, units: {1}, dropout: {2}, lr: {3}, epochs: {4}, batch: {5}. Error: {6}",
                param.Layers,
                param.Units,
                param.Dropout,
                param.LearningRate,
                param.Epochs,
                param.BatchSize,
                exception);
        }

    }
}