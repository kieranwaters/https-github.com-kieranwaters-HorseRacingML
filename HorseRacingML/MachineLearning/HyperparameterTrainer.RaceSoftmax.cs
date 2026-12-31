using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using HorseRacingML.Models;
using Tensorflow;
using Tensorflow.NumPy;
using static Tensorflow.Binding;
using TensorShape = Tensorflow.Shape;

namespace HorseRacingML.ML
{
    public partial class HyperparameterTrainer
    {
        private sealed class RaceBatchData
        {
            public float[,] Features = new float[0, 0];
            public float[] Labels = Array.Empty<float>();
            public float[] MarketOffsets = Array.Empty<float>();
            public float[] Mask = Array.Empty<float>();
            public float[] SampleWeights = Array.Empty<float>();
            public float[] FinishTargets = Array.Empty<float>();
            public float[] FinishMask = Array.Empty<float>();
            public float[] PlaceTargets = Array.Empty<float>();
            public float[] ClosingTargets = Array.Empty<float>();
            public float[] ClosingMask = Array.Empty<float>();
            public int[] FlatIndices = Array.Empty<int>();
            public int RaceCount;
            public int MaxRunners;
        }

        /// <summary>
        /// Features for one split normalised and clamped once instead of being
        /// recomputed for every epoch, batch and validation pass. Rows stay in
        /// chronological race order and each race occupies a contiguous slice.
        /// </summary>
        private sealed class NormalizedRaceSet
        {
            public int RaceCount;
            public int FeatureCount;
            public int[] RunnerCounts = Array.Empty<int>();
            public int[] RunnerStarts = Array.Empty<int>();
            public float[] Features = Array.Empty<float>();
            public float[] Labels = Array.Empty<float>();
            public float[] MarketOffsets = Array.Empty<float>();
            public float[] FinishTargets = Array.Empty<float>();
            public float[] FinishMask = Array.Empty<float>();
            public float[] PlaceTargets = Array.Empty<float>();
            public float[] ClosingTargets = Array.Empty<float>();
            public float[] ClosingMask = Array.Empty<float>();
            public float[] RaceWeights = Array.Empty<float>();
        }

        /// <summary>
        /// Conditional-logit (race softmax) trainer. Each race is one softmax
        /// group, so the model learns the probability that a runner wins against
        /// the other runners in the same race. The market log-odds are used as an
        /// additive offset, which makes the network learn the residual edge over
        /// the price instead of re-learning the price from scratch.
        /// </summary>
        private TrainingResult TrainRaceSoftmax(
            MLParameter param,
            TrainingDataset dataset,
            bool persistWeights,
            float? temperatureOverride,
            bool earlyStopOnValidation,
            double blendModelWeight,
            double blendMarketWeight,
            bool activateModel = false,
            CancellationToken cancellationToken = default,
            IReadOnlyCollection<int>? checkpointEpochs = null)
        {
            var gpus = tf.config.list_physical_devices("GPU");
            if (gpus.Length > 0)
            {
                try { tf.config.experimental.set_memory_growth(gpus[0], true); } catch { }
            }

            int seed = param.Seed ?? _seed;
            bool marketBlind = param.MarketBlind ?? _marketBlind;
            string marketOffsetMode = NormalizeOffsetMode(param.MarketOffsetMode ?? _marketOffsetMode);
            bool useMarketOffset = _useMarketOffset && !marketBlind;
            bool useLogProbOffset = string.Equals(marketOffsetMode, "LogProb", StringComparison.OrdinalIgnoreCase);

            int featureCount = dataset.FeatureCount;
            int fmDimension = _fmDimension;
            if (persistWeights && fmDimension > 0)
            {
                throw new NotSupportedException(
                    "Training:FmDimension > 0 is benchmark-only until the FM embedding " +
                    "table is persisted and scored by TrainedModelRuntime.");
            }
            int[]? featureIndices = dataset.FeatureIndices;
            bool[]? marketFeatureMask = null;
            if (marketBlind)
            {
                marketFeatureMask = new bool[featureCount];
                int maskOffset = 0;
                foreach (var key in dataset.FeatureKeys)
                {
                    int dimension = dataset.FeatureDimensions.TryGetValue(key, out var dim) ? dim : 0;
                    if (IsMarketFeatureKey(key))
                    {
                        for (int j = 0; j < dimension && maskOffset + j < featureCount; j++)
                        {
                            marketFeatureMask[maskOffset + j] = true;
                        }
                    }

                    maskOffset += dimension;
                }
            }

            var trainRaces = dataset.TrainingRaces;
            var valRaces = dataset.ValidationRaces;
            var trainExamples = trainRaces.SelectMany(r => r.Runners).ToList();
            var valExamples = valRaces.SelectMany(r => r.Runners).ToList();
            var trainLabels = trainExamples.Select(r => r.Label).ToArray();
            var valLabels = valExamples.Select(r => r.Label).ToArray();
            var trainRaceIds = trainExamples.Select(r => r.RaceId).ToArray();
            var valRaceIds = valExamples.Select(r => r.RaceId).ToArray();
            int raceBatchSize = Math.Max(1, param.RaceBatchSize ?? _raceBatchSize);
            int evalRaceBatchSize = Math.Max(64, raceBatchSize);
            DateTime recencyReferenceDate = trainRaces.Count > 0
                ? trainRaces.Max(race => race.RaceDate)
                : default;
            bool hasValidation = valRaces.Count > 0 && valLabels.Length > 0;

            ComputeNormalization(
                trainRaces,
                featureCount,
                featureIndices,
                out var means,
                out var stdDevs);

            var trainNormalized = BuildNormalizedRaceSet(
                trainRaces,
                featureCount,
                featureIndices,
                means,
                stdDevs,
                useLogProbOffset,
                recencyReferenceDate,
                _recencyHalfLifeDays,
                marketFeatureMask);
            List<RaceBatchData> valEvalBatches;
            if (hasValidation)
            {
                var valNormalized = BuildNormalizedRaceSet(
                    valRaces,
                    featureCount,
                    featureIndices,
                    means,
                    stdDevs,
                    useLogProbOffset,
                    default,
                    0d,
                    marketFeatureMask);
                valEvalBatches = BuildEvalBatches(valNormalized, evalRaceBatchSize);
            }
            else
            {
                valEvalBatches = new List<RaceBatchData>();
            }

            var graph = tf.Graph().as_default();
            // Reset scoped to this method: runs on failure paths too, which
            // previously skipped the reset and leaked graph memory. Declared
            // before the session so it is disposed after it.
            using var graphReset = new DefaultGraphReset();
            try { tf.set_random_seed(seed); }
            catch (Exception ex)
            {
                Console.Error.WriteLine(
                    $"[train] set_random_seed({seed}) failed; this run will not be reproducible: {ex.Message}");
            }
            var x = tf.placeholder(tf.float32, shape: new TensorShape(-1, featureCount), name: "x");
            var y = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "y");
            var market = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "market");
            var mask = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "mask");
            var sampleWeight = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "sampleWeight");
            var finishTarget = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "finishTarget");
            var finishMask = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "finishMask");
            var placeTarget = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "placeTarget");
            var closingTarget = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "closingTarget");
            var closingMask = tf.placeholder(tf.float32, shape: new TensorShape(-1), name: "closingMask");
            var batchShape = tf.placeholder(tf.int32, shape: new TensorShape(2), name: "batchShape");

            Tensor hidden = x;
            // The evaluation branch shares the same variables but never applies
            // dropout, so dev/test metrics and the persisted model match the
            // deterministic forward pass used by TrainedModelRuntime.
            Tensor inferenceHidden = x;
            int inputDim = featureCount;
            var hiddenWeightVars = new List<ResourceVariable>();
            var hiddenBiasVars = new List<ResourceVariable>();
            var hiddenNormGammaVars = new List<ResourceVariable>();
            var hiddenNormBetaVars = new List<ResourceVariable>();
            bool useLayerNorm = _layerNormalization;
            bool useResidual = _residualConnections;
            for (int i = 0; i < param.Layers; i++)
            {
                float stdDev = (float)Math.Sqrt(2.0 / Math.Max(1, inputDim));
                var weight = tf.Variable(tf.random.normal((inputDim, param.Units), stddev: stdDev), name: $"w{i}");
                var bias = tf.Variable(tf.zeros(param.Units), name: $"b{i}");
                hiddenWeightVars.Add(weight);
                hiddenBiasVars.Add(bias);
                ResourceVariable? gamma = null;
                ResourceVariable? beta = null;
                if (useLayerNorm)
                {
                    gamma = tf.Variable(
                        tf.ones(new TensorShape(param.Units), dtype: tf.float32),
                        name: $"ng{i}");
                    beta = tf.Variable(tf.zeros(param.Units), name: $"nb{i}");
                    hiddenNormGammaVars.Add(gamma);
                    hiddenNormBetaVars.Add(beta);
                }

                int previousDim = inputDim;
                Tensor ApplyHiddenBlock(Tensor input)
                {
                    var z = tf.matmul(input, weight) + bias;
                    if (useLayerNorm && gamma is not null && beta is not null)
                    {
                        var mean = tf.expand_dims(
                            tf.reduce_mean(z, axis: new[] { 1 }),
                            1);
                        var centred = z - mean;
                        var variance = tf.expand_dims(
                            tf.reduce_mean(tf.square(centred), axis: new[] { 1 }),
                            1);
                        z = gamma * (centred / tf.sqrt(variance + tf.constant(1e-5f))) + beta;
                    }
                    if (useResidual && i > 0 && previousDim == param.Units)
                    {
                        z = z + input;
                    }
                    return tf.nn.relu(z);
                }

                hidden = ApplyHiddenBlock(hidden);
                inferenceHidden = ApplyHiddenBlock(inferenceHidden);
                if (param.Dropout > 0)
                {
                    hidden = tf.nn.dropout(hidden, rate: (float)param.Dropout);
                }
                inputDim = param.Units;
            }

            var wOut = tf.Variable(
                tf.random.normal((inputDim, 1), stddev: (float)Math.Sqrt(1.0 / Math.Max(1, inputDim))),
                name: "wOut");
            var bOut = tf.Variable(tf.zeros(1), name: "bOut");
            var marketOffsetScale = tf.Variable(tf.constant(1f), name: "marketOffsetScale");

            // Factorization-machine second-order interaction term (DeepFM-style
            // cross component). Each encoded feature dimension gets a k-wide
            // latent vector V; the pairwise interaction sum is computed in O(n*k)
            // as 0.5 * sum_k [(xV)^2 - (x^2)(V^2)]. Anti-overfitting controls:
            //  - optional categorical/one-hot-only input mask (dense standardised
            //    fields otherwise create ~900x900 noise products per row);
            //  - zero-initialised learnable gate so epoch 0 equals the baseline
            //    and the FM term only grows if it reduces the loss;
            //  - feature dropout on the training branch only;
            //  - dedicated L2 penalty on the embedding table and a reduced
            //    gradient scale for the embedding update.
            ResourceVariable? fmEmbedding = null;
            Tensor? fmTrainInteraction = null;
            Tensor? fmInferenceInteraction = null;
            if (fmDimension > 0)
            {
                var embeddingVar = tf.Variable(
                    tf.random.normal((featureCount, fmDimension), stddev: 0.01f),
                    name: "fmEmbedding");
                var gateVar = tf.Variable(tf.zeros(1), name: "fmGate");
                fmEmbedding = embeddingVar;
                Tensor fmInput = x;
                int fmActiveDims = featureCount;
                if (_fmCategoricalOnly)
                {
                    var categoricalMask = BuildFmCategoricalMask(dataset);
                    fmActiveDims = categoricalMask.Count(value => value > 0f);
                    fmInput = x * tf.constant(categoricalMask, dtype: tf.float32);
                }
                Tensor fmTrainInput = fmInput;
                if (_fmDropout > 0f)
                {
                    fmTrainInput = tf.nn.dropout(fmInput, rate: _fmDropout);
                }
                Tensor FmInteraction(Tensor input)
                {
                    var fmSum = tf.matmul(input, embeddingVar);
                    var fmSumSq = tf.matmul(tf.square(input), tf.square(embeddingVar));
                    return gateVar * (tf.constant(0.5f) *
                        tf.reduce_sum(tf.square(fmSum) - fmSumSq, axis: new[] { 1 }));
                }
                fmTrainInteraction = FmInteraction(fmTrainInput);
                fmInferenceInteraction = FmInteraction(fmInput);
                Console.WriteLine(
                    $"[fm] factorization-machine interaction layer enabled: dimension {fmDimension}, " +
                    $"categorical-only {_fmCategoricalOnly} ({fmActiveDims}/{featureCount} active dims), " +
                    $"gate init 0, L2 {_fmL2WeightDecay}, dropout {_fmDropout}, lr scale {_fmLearningRateScale}");
            }

            // Auxiliary multi-task heads. They share the trunk but have their
            // own scalar output weights, so the main softmax head keeps its
            // inference contract (one logit per runner). Both heads are
            // training-only regularisers: the persisted artifact contains just
            // the trunk and the race-softmax output layer.
            float auxWinWeight = _auxiliaryWinLossWeight;
            float auxFinishWeight = _auxiliaryFinishLossWeight;
            float auxPlaceWeight = _auxiliaryPlaceLossWeight;
            ResourceVariable? wAuxWin = null;
            ResourceVariable? bAuxWin = null;
            ResourceVariable? wAuxFinish = null;
            ResourceVariable? bAuxFinish = null;
            ResourceVariable? wAuxPlace = null;
            ResourceVariable? bAuxPlace = null;
            Tensor auxWinLoss = tf.constant(0f);
            Tensor auxFinishLoss = tf.constant(0f);
            Tensor auxPlaceLoss = tf.constant(0f);

            if (auxWinWeight > 0f)
            {
                float auxStdDev = (float)Math.Sqrt(1.0 / Math.Max(1, inputDim));
                wAuxWin = tf.Variable(
                    tf.random.normal((inputDim, 1), stddev: auxStdDev),
                    name: "wAuxWin");
                bAuxWin = tf.Variable(tf.zeros(1), name: "bAuxWin");
                var auxWinLogits = tf.reshape(
                    tf.matmul(hidden, wAuxWin) + bAuxWin,
                    new object[] { -1 });
                var perRunnerWinLoss = tf.nn.sigmoid_cross_entropy_with_logits(
                    labels: y,
                    logits: auxWinLogits);
                var winWeights = sampleWeight * mask;
                auxWinLoss = tf.reduce_sum(perRunnerWinLoss * winWeights) /
                             tf.maximum(tf.reduce_sum(winWeights), tf.constant(1f));
            }

            if (auxFinishWeight > 0f)
            {
                float auxStdDev = (float)Math.Sqrt(1.0 / Math.Max(1, inputDim));
                wAuxFinish = tf.Variable(
                    tf.random.normal((inputDim, 1), stddev: auxStdDev),
                    name: "wAuxFinish");
                bAuxFinish = tf.Variable(tf.zeros(1), name: "bAuxFinish");
                var auxFinishLogits = tf.reshape(
                    tf.matmul(hidden, wAuxFinish) + bAuxFinish,
                    new object[] { -1 });
                // Soft-label cross-entropy against the normalised finishing
                // position. It is numerically stable for 0/1 targets and keeps
                // the finish loss on a similar scale to the win loss.
                var perRunnerFinishLoss = tf.nn.sigmoid_cross_entropy_with_logits(
                    labels: finishTarget,
                    logits: auxFinishLogits);
                var finishWeights = sampleWeight * finishMask;
                auxFinishLoss = tf.reduce_sum(perRunnerFinishLoss * finishWeights) /
                                tf.maximum(tf.reduce_sum(finishWeights), tf.constant(1f));
            }

            var flatLogits = tf.reshape(tf.matmul(hidden, wOut) + bOut, new object[] { -1 });
            var inferenceFlatLogits = tf.reshape(tf.matmul(inferenceHidden, wOut) + bOut, new object[] { -1 });
            if (fmTrainInteraction is not null)
            {
                flatLogits = flatLogits + fmTrainInteraction;
                inferenceFlatLogits = inferenceFlatLogits + fmInferenceInteraction!;
            }
            if (useMarketOffset)
            {
                flatLogits = flatLogits + marketOffsetScale * market;
                inferenceFlatLogits = inferenceFlatLogits + marketOffsetScale * market;
            }

            // Reshape the flat batch into [races, maxRunners]. Padded slots are
            // masked out of the softmax. Using a dense softmax keeps the loss
            // differentiable with TensorFlow.NET's registered gradients, whereas
            // the segment ops do not have gradients in this binding.
            var logits = tf.reshape(flatLogits, batchShape);
            var labels = tf.reshape(y, batchShape);
            var sampleWeight2D = tf.reshape(sampleWeight, batchShape);
            var mask2D = tf.reshape(mask, batchShape);

            // Auxiliary top-3 place head: a separate scalar logit per runner,
            // normalised with a per-race softmax and trained against the
            // multi-hot placed target (finishing position 1..3). It acts only
            // as a trunk regulariser and is not persisted for inference.
            if (auxPlaceWeight > 0f)
            {
                float auxStdDev = (float)Math.Sqrt(1.0 / Math.Max(1, inputDim));
                wAuxPlace = tf.Variable(
                    tf.random.normal((inputDim, 1), stddev: auxStdDev),
                    name: "wAuxPlace");
                bAuxPlace = tf.Variable(tf.zeros(1), name: "bAuxPlace");
                var auxPlaceLogits = tf.reshape(
                    tf.matmul(hidden, wAuxPlace) + bAuxPlace,
                    new object[] { -1 });
                var auxPlaceLogits2D = tf.reshape(auxPlaceLogits, batchShape);
                var placeMaskedLogits = auxPlaceLogits2D + (1f - mask2D) * (-1e9f);
                var placeMaxLogits = tf.reduce_max(placeMaskedLogits, axis: new[] { 1 });
                var placeShiftedLogits = placeMaskedLogits - tf.expand_dims(placeMaxLogits, 1);
                var placeLogSumExp = tf.log(tf.reduce_sum(tf.exp(placeShiftedLogits), axis: new[] { 1 }));
                var placeLogProbabilities =
                    placeShiftedLogits - tf.expand_dims(placeLogSumExp, 1);
                var placeLogProbFlat = tf.reshape(placeLogProbabilities, new object[] { -1 });
                var weightedPlaceTargets = placeTarget * sampleWeight * mask;
                auxPlaceLoss = -tf.reduce_sum(weightedPlaceTargets * placeLogProbFlat) /
                               tf.maximum(tf.reduce_sum(weightedPlaceTargets), tf.constant(1f));
            }

            var maskedLogits = logits + (1f - mask2D) * (-1e9f);
            // Stable log-softmax (this TensorFlow.NET binding has no
            // nn.log_softmax op): subtract the per-race max, then the
            // log-sum-exp. Keeps the winner gradient informative for
            // extreme longshots whose probabilities would underflow in a
            // plain softmax + epsilon formulation.
            var maxLogits = tf.reduce_max(maskedLogits, axis: new[] { 1 });
            var shiftedLogits = maskedLogits - tf.expand_dims(maxLogits, 1);
            var logSumExp = tf.log(tf.reduce_sum(tf.exp(shiftedLogits), axis: new[] { 1 }));
            var logProbabilities = shiftedLogits - tf.expand_dims(logSumExp, 1);
            var softmax = tf.exp(logProbabilities);

            // Closing-price (industry SP) distillation: when a race has a
            // complete starting-price book, train the main race-softmax
            // logits to match its soft probability distribution as well as the
            // winner label. SP is a sharper probability estimate than the
            // decision-time anchor/opening price, so this teaches the model
            // expected closing-price moves from pre-off features only.
            Tensor closingPriceLoss = tf.constant(0f);
            if (_closingPriceDistillWeight > 0f)
            {
                var closingTargets2D = tf.reshape(closingTarget, batchShape);
                var closingMask2D = tf.reshape(closingMask, batchShape);
                var weightedClosing = closingTargets2D * closingMask2D * sampleWeight2D;
                closingPriceLoss = -tf.reduce_sum(weightedClosing * logProbabilities) /
                                   tf.maximum(tf.reduce_sum(weightedClosing), tf.constant(1f));
            }

            var inferenceLogits = tf.reshape(inferenceFlatLogits, batchShape);
            var inferenceMaskedLogits = inferenceLogits + (1f - mask2D) * (-1e9f);
            var inferenceSoftmax = tf.nn.softmax(inferenceMaskedLogits);

            var weightedLabels = labels * sampleWeight2D;
            var dataLoss = -tf.reduce_sum(weightedLabels * logProbabilities) /
                           tf.maximum(tf.reduce_sum(weightedLabels), tf.constant(1f));

            // Runner-level BCE on the deployed softmax probabilities (the
            // same vector that inference serves), averaged within each race
            // first so large fields do not dominate the auxiliary gradient.
            // This is separate from the independent sigmoid aux head above:
            // that head can improve its own loss while leaving the deployed
            // distribution unchanged.
            var deployedRunnerLoss2D = -(labels * logProbabilities +
                                         (1f - labels) *
                                         tf.log(tf.maximum(1f - softmax, tf.constant(1e-7f))));
            var runnerCountByRace = tf.reduce_sum(mask2D, axis: new[] { 1 });
            var safeRunnerCount = tf.maximum(runnerCountByRace, tf.constant(1f));
            var raceRunnerLoss = tf.reduce_sum(deployedRunnerLoss2D * mask2D, axis: new[] { 1 }) /
                                 safeRunnerCount;
            var raceWeightsForRunnerLoss =
                tf.reduce_sum(sampleWeight2D * mask2D, axis: new[] { 1 }) / safeRunnerCount;
            var deployedRunnerLoss = tf.reduce_sum(raceRunnerLoss * raceWeightsForRunnerLoss) /
                                     tf.maximum(tf.reduce_sum(raceWeightsForRunnerLoss), tf.constant(1f));
            var probabilities = tf.reshape(softmax, new object[] { -1 });
            var inferenceProbabilities = tf.reshape(inferenceSoftmax, new object[] { -1 });

            // Top-of-the-field ranking regulariser. The softmax loss is a
            // proper conditional likelihood, but a field of longshots can
            // still dominate the gradient. This extra term asks the winner's
            // logit to exceed the mean loser logit, which is closer to the
            // top-1 accuracy objective used to choose a live bet.
            Tensor pairwiseLoss = tf.constant(0f);
            if (_pairwiseLossWeight > 0f)
            {
                var winnerMask2D = labels;
                var loserMask2D = mask2D * (1f - labels);
                var winnerCount = tf.reduce_sum(winnerMask2D, axis: new[] { 1 });
                var loserCount = tf.reduce_sum(loserMask2D, axis: new[] { 1 });
                var winnerLogitSum = tf.reduce_sum(logits * winnerMask2D, axis: new[] { 1 });
                var loserLogitSum = tf.reduce_sum(logits * loserMask2D, axis: new[] { 1 });
                var winnerMeanLogit = winnerLogitSum / tf.maximum(winnerCount, tf.constant(1f));
                var loserMeanLogit = loserLogitSum / tf.maximum(loserCount, tf.constant(1f));
                var margin = winnerMeanLogit - loserMeanLogit;
                var softplus = tf.maximum(-margin, tf.constant(0f)) +
                               tf.log(1f + tf.exp(-tf.abs(-margin)));
                var validRaces = tf.cast(
                    tf.logical_and(winnerCount > 0f, loserCount > 0f),
                    tf.float32);
                // Apply the same per-race recency weight as the main loss
                // (sampleWeight is constant within a race) so the pairwise
                // term does not silently undo the recency weighting.
                var pairwiseRaceWeights = validRaces * raceWeightsForRunnerLoss;
                pairwiseLoss = tf.reduce_sum(softplus * pairwiseRaceWeights) /
                               tf.maximum(tf.reduce_sum(pairwiseRaceWeights), tf.constant(1f));
            }

            // Smooth-max winner-versus-strongest-opponent ranking regulariser.
            // Unlike the mean-loser pairwise term, the log-sum-exp over losers
            // concentrates on the runner most likely to displace the winner.
            Tensor smoothMaxLoss = tf.constant(0f);
            if (_smoothMaxLossWeight > 0f)
            {
                var winnerMask2D = labels;
                var loserMask2D = mask2D * (1f - labels);
                var winnerCount = tf.reduce_sum(winnerMask2D, axis: new[] { 1 });
                var loserCount = tf.reduce_sum(loserMask2D, axis: new[] { 1 });
                var winnerLogitSum = tf.reduce_sum(logits * winnerMask2D, axis: new[] { 1 });
                var winnerLogit = winnerLogitSum / tf.maximum(winnerCount, tf.constant(1f));
                var loserMaskedLogits = logits + (1f - loserMask2D) * (-1e9f);
                var loserSoftmax = tf.nn.softmax(loserMaskedLogits * tf.constant(_smoothMaxScale));
                var smoothMaxLogit = tf.reduce_sum(loserSoftmax * logits, axis: new[] { 1 });
                var margin = winnerLogit - smoothMaxLogit;
                var softplus = tf.maximum(-margin, tf.constant(0f)) +
                               tf.log(1f + tf.exp(-tf.abs(margin)));
                var validRaces = tf.cast(
                    tf.logical_and(winnerCount > 0f, loserCount > 0f),
                    tf.float32);
                var smoothMaxRaceWeights = validRaces * raceWeightsForRunnerLoss;
                smoothMaxLoss = tf.reduce_sum(softplus * smoothMaxRaceWeights) /
                                tf.maximum(tf.reduce_sum(smoothMaxRaceWeights), tf.constant(1f));
            }

            Tensor l2Penalty = tf.constant(0f);
            foreach (var weight in hiddenWeightVars)
            {
                l2Penalty += tf.reduce_sum(tf.square(weight));
            }
            l2Penalty += tf.reduce_sum(tf.square(wOut));
            // The neutral value for the market prior is 1 (use the market
            // unchanged), not 0 (discard it), so decay toward 1.
            l2Penalty += tf.square(marketOffsetScale - tf.constant(1f));
            if (wAuxWin is not null)
            {
                l2Penalty += tf.reduce_sum(tf.square(wAuxWin));
            }
            if (wAuxFinish is not null)
            {
                l2Penalty += tf.reduce_sum(tf.square(wAuxFinish));
            }
            if (wAuxPlace is not null)
            {
                l2Penalty += tf.reduce_sum(tf.square(wAuxPlace));
            }
            var totalLoss = dataLoss + (l2Penalty * _l2WeightDecay);
            if (auxWinWeight > 0f)
            {
                totalLoss = totalLoss + (auxWinWeight * auxWinLoss) +
                            (auxWinWeight * deployedRunnerLoss);
            }
            if (auxFinishWeight > 0f)
            {
                totalLoss = totalLoss + (auxFinishWeight * auxFinishLoss);
            }
            if (auxPlaceWeight > 0f)
            {
                totalLoss = totalLoss + (auxPlaceWeight * auxPlaceLoss);
            }
            if (_pairwiseLossWeight > 0f)
            {
                totalLoss = totalLoss + (_pairwiseLossWeight * pairwiseLoss);
            }
            if (_smoothMaxLossWeight > 0f)
            {
                totalLoss = totalLoss + (_smoothMaxLossWeight * smoothMaxLoss);
            }
            if (_closingPriceDistillWeight > 0f)
            {
                totalLoss = totalLoss + (_closingPriceDistillWeight * closingPriceLoss);
            }
            if (fmEmbedding is not null && _fmL2WeightDecay > 0f)
            {
                totalLoss = totalLoss +
                    (tf.reduce_sum(tf.square(fmEmbedding)) * tf.constant(_fmL2WeightDecay));
            }

            var learningRateParameter = tf.Variable(
                tf.constant((float)param.LearningRate, dtype: tf.float32),
                trainable: false,
                name: "learningRate");
            var optimizer = tf.train.AdamOptimizer((Tensor)learningRateParameter);
            Operation trainOperation;
            if (fmEmbedding is not null && Math.Abs(_fmLearningRateScale - 1f) > 1e-6f)
            {
                var gradsAndVars = optimizer.compute_gradients(totalLoss).ToList();
                var scaledGrads = new List<Tuple<Tensor, Tensorflow.IVariableV1>>(gradsAndVars.Count);
                foreach (var pair in gradsAndVars)
                {
                    Tensor gradient = pair.Item1;
                    var variable = pair.Item2;
                    if (variable is ResourceVariable resource &&
                        ReferenceEquals(resource, fmEmbedding))
                    {
                        gradient = gradient * tf.constant(_fmLearningRateScale);
                    }
                    scaledGrads.Add(Tuple.Create(gradient, variable));
                }
                trainOperation = optimizer.apply_gradients(scaledGrads.ToArray());
            }
            else
            {
                trainOperation = optimizer.minimize(totalLoss);
            }

            var trainableVariables = tf.trainable_variables();
            using var sess = tf.Session(graph);
            sess.run(tf.global_variables_initializer());

            var rnd = new Random(seed);
            int epochCount = Math.Max(1, param.Epochs);

            var trainPreds = new float[trainLabels.Length];
            var valPreds = new float[valLabels.Length];
            double bestValidationLoss = double.MaxValue;
            int bestEpoch = -1;
            NDArray[]? bestVariableValues = null;
            double validationTemperature = 1.0;
            long batchTicks = 0;
            long runTicks = 0;
            float currentLearningRate = (float)param.LearningRate;
            bool useLearningRateSchedule = string.Equals(
                _learningRateSchedule,
                "cosine",
                StringComparison.OrdinalIgnoreCase);
            var checkpoints = new List<EpochCheckpoint>();
            var checkpointTargets = checkpointEpochs is null
                ? null
                : new HashSet<int>(checkpointEpochs);
            Queue<NDArray[]>? swaSnapshots = _swaEpochs > 0
                ? new Queue<NDArray[]>()
                : null;
            double? swaValidationRaceLogLoss = null;
            double? swaValidationTop1Accuracy = null;
            double? swaValidationTop3Accuracy = null;
            double? swaValidationRunnerLogLoss = null;
            double? swaValidationBrier = null;
            double? swaValidationTemperature = null;
            int? swaEpochsAveraged = null;

            TrainedModel CaptureSnapshotModel(float temperature)
            {
                var snapshotHiddenLayers = new List<LayerWeights>();
                for (int layerIndex = 0; layerIndex < hiddenWeightVars.Count; layerIndex++)
                {
                    var weightVar = hiddenWeightVars[layerIndex];
                    var biasVar = hiddenBiasVars[layerIndex];
                    var layer = new LayerWeights
                    {
                        Weights = ToJagged2DArray(sess.run(weightVar)),
                        Bias = sess.run(biasVar).ToArray<float>()
                    };
                    if (layerIndex < hiddenNormGammaVars.Count)
                    {
                        layer.NormGamma = sess.run(hiddenNormGammaVars[layerIndex]).ToArray<float>();
                        layer.NormBeta = sess.run(hiddenNormBetaVars[layerIndex]).ToArray<float>();
                    }
                    snapshotHiddenLayers.Add(layer);
                }

                var snapshotOutputLayer = new LayerWeights
                {
                    Weights = ToJagged2DArray(sess.run(wOut)),
                    Bias = sess.run(bOut).ToArray<float>()
                };

                float snapshotOffsetScale = 1f;
                try
                {
                    var scaleArray = sess.run(marketOffsetScale).ToArray<float>();
                    if (scaleArray.Length > 0 && float.IsFinite(scaleArray[0]))
                    {
                        snapshotOffsetScale = scaleArray[0];
                    }
                }
                catch
                {
                    snapshotOffsetScale = 1f;
                }

                var snapshotModel = new TrainedModel
                {
                    HiddenLayers = snapshotHiddenLayers,
                    OutputLayer = snapshotOutputLayer,
                    Temperature = temperature,
                    Objective = "RaceSoftmax",
                    AuxiliaryWinLossWeight = auxWinWeight,
                    AuxiliaryFinishLossWeight = auxFinishWeight,
                    AuxiliaryPlaceLossWeight = auxPlaceWeight,
                    PairwiseLossWeight = _pairwiseLossWeight,
                    ClosingPriceDistillWeight = _closingPriceDistillWeight,
                    MarketOffsetScale = useMarketOffset ? snapshotOffsetScale : 0f,
                    MarketOffsetMode = marketOffsetMode,
                    MarketBlind = marketBlind,
                    BlendModelWeight = (float)blendModelWeight,
                    BlendMarketWeight = (float)blendMarketWeight,
                    NormalizationMode = "PerRaceSoftmax",
                    Seed = seed,
                    LayerNormalization = useLayerNorm,
                    ResidualConnections = useResidual,
                    LearningRateSchedule = _learningRateSchedule,
                    Metadata = new FeatureMetadata
                    {
                        Keys = new List<string>(dataset.FeatureKeys),
                        FeatureDimensions = new Dictionary<string, int>(dataset.FeatureDimensions),
                        StringMaps = dataset.StringMaps.ToDictionary(
                            kvp => kvp.Key,
                            kvp => new Dictionary<string, int>(kvp.Value))
                    },
                    Normalization = new NormalizationParameters
                    {
                        Mean = (float[])means.Clone(),
                        StdDev = (float[])stdDevs.Clone()
                    }
                };
                snapshotModel.FeatureSchemaHash =
                    ModelArtifactStore.ComputeFeatureSchemaHash(snapshotModel.Metadata);
                snapshotModel.TrainedUtc = DateTime.UtcNow;
                return snapshotModel;
            }

            try
            {
                if (param.BatchSize <= 0 && param.RaceBatchSize is null)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(param.BatchSize),
                        param.BatchSize,
                        "Batch size must be greater than zero.");
                }

                for (int epoch = 0; epoch < epochCount; epoch++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    float epochLearningRate = (float)param.LearningRate;
                    if (useLearningRateSchedule && epochCount > 1)
                    {
                        double progress = epoch / (double)(epochCount - 1);
                        double factor = _minimumLearningRateFactor +
                                        (1d - _minimumLearningRateFactor) *
                                        0.5d * (1d + Math.Cos(Math.PI * progress));
                        epochLearningRate = (float)((double)param.LearningRate * factor);
                    }
                    if (Math.Abs(epochLearningRate - currentLearningRate) > 1e-9f)
                    {
                        sess.run(tf.assign(learningRateParameter, epochLearningRate));
                        currentLearningRate = epochLearningRate;
                    }

                    var order = Enumerable.Range(0, trainRaces.Count).ToArray();
                    RaceSoftmaxCalibration.ShuffleIndices(order, rnd);
                    int batchCount = (order.Length + raceBatchSize - 1) / raceBatchSize;
                    if (batchCount == 0)
                    {
                        continue;
                    }

                    RaceBatchData BuildBatch(int batchIndex)
                    {
                        int start = batchIndex * raceBatchSize;
                        int raceCount = Math.Min(raceBatchSize, order.Length - start);
                        var buildStarted = Stopwatch.StartNew();
                        try
                        {
                            return BuildRaceBatchFromNormalized(
                                trainNormalized,
                                order,
                                start,
                                raceCount,
                                includeFlatIndices: false);
                        }
                        finally
                        {
                            buildStarted.Stop();
                            Interlocked.Add(ref batchTicks, buildStarted.ElapsedTicks);
                        }
                    }

                    var batch = _batchPrefetch ? BuildBatch(0) : null!;
                    Task<RaceBatchData>? nextBatch = null;
                    for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!_batchPrefetch)
                        {
                            batch = BuildBatch(batchIndex);
                        }
                        else if (batchIndex + 1 < batchCount)
                        {
                            int nextBatchIndex = batchIndex + 1;
                            nextBatch = Task.Run(
                                () => BuildBatch(nextBatchIndex),
                                cancellationToken);
                        }

                        var runStarted = Stopwatch.StartNew();
                        sess.run(
                            trainOperation,
                            new FeedItem(x, np.array(batch.Features, dtype: tf.float32)),
                            new FeedItem(y, np.array(batch.Labels, dtype: tf.float32)),
                            new FeedItem(market, np.array(batch.MarketOffsets, dtype: tf.float32)),
                            new FeedItem(mask, np.array(batch.Mask, dtype: tf.float32)),
                            new FeedItem(sampleWeight, np.array(batch.SampleWeights, dtype: tf.float32)),
                            new FeedItem(finishTarget, np.array(batch.FinishTargets, dtype: tf.float32)),
                            new FeedItem(finishMask, np.array(batch.FinishMask, dtype: tf.float32)),
                            new FeedItem(placeTarget, np.array(batch.PlaceTargets, dtype: tf.float32)),
                            new FeedItem(closingTarget, np.array(batch.ClosingTargets, dtype: tf.float32)),
                            new FeedItem(closingMask, np.array(batch.ClosingMask, dtype: tf.float32)),
                            new FeedItem(batchShape, np.array(new[] { batch.RaceCount, batch.MaxRunners }, dtype: tf.int32)));
                        runStarted.Stop();
                        Interlocked.Add(ref runTicks, runStarted.ElapsedTicks);

                        if (nextBatch is not null)
                        {
                            batch = nextBatch.GetAwaiter().GetResult();
                            nextBatch = null;
                        }
                    }

                    if (swaSnapshots is not null)
                    {
                        // Diagnostic only: remember the last N epoch weight
                        // snapshots so the trailing average can be scored on
                        // dev after the normal best-epoch selection finishes.
                        swaSnapshots.Enqueue(sess.run(trainableVariables));
                        while (swaSnapshots.Count > _swaEpochs)
                        {
                            swaSnapshots.Dequeue();
                        }
                    }

                    bool shouldLog = ((epoch + 1) % _evaluationFrequency == 0) || epoch == epochCount - 1;
                    bool isCheckpointEpoch = checkpointTargets is not null &&
                                             checkpointTargets.Contains(epoch + 1);
                    bool shouldEvaluate = shouldLog || isCheckpointEpoch;
                    if (hasValidation)
                    {
                        // A frozen-epoch fit (early stopping disabled) still
                        // produces a final validation report after training,
                        // but does not need an intermediate forward pass over
                        // the held-out split every epoch. Only evaluate inside
                        // the loop when early stopping or a checkpoint needs it.
                        bool shouldEvaluateEpoch = shouldEvaluate &&
                                                   (earlyStopOnValidation || isCheckpointEpoch);
                        if (shouldEvaluateEpoch)
                        {
                            EvaluateRacePredictions(
                                sess,
                                inferenceProbabilities,
                                x,
                                market,
                                mask,
                                batchShape,
                                valEvalBatches,
                                valPreds);

                            NormalizePerRace(valPreds, valRaceIds);
                            var epochMetrics = RaceMetrics.Compute(valRaceIds, valPreds, valLabels);
                            double epochValidationLoss = epochMetrics.RaceLogLoss;
                            double epochAccuracy = epochMetrics.Top1Accuracy;

                            if (shouldLog)
                            {
                                Console.WriteLine(
                                    $"Epoch {epoch + 1}/{epochCount} [race-softmax] - val race LL: {epochValidationLoss:F4} - runner LL: {epochMetrics.RunnerLogLoss:F4} - top1: {epochAccuracy:F4} - top3: {epochMetrics.Top3Accuracy:F4}");
                            }

                            if (isCheckpointEpoch)
                            {
                                var snapshot = CaptureSnapshotModel(temperatureOverride ?? 1f);
                                checkpoints.Add(new EpochCheckpoint
                                {
                                    Epoch = epoch + 1,
                                    Model = snapshot,
                                    MarketOffsetScale = snapshot.MarketOffsetScale
                                });
                                Console.WriteLine($"[checkpoint] captured epoch {epoch + 1}");
                            }

                            if (earlyStopOnValidation &&
                                double.IsFinite(epochValidationLoss) &&
                                (bestVariableValues is null || epochValidationLoss < bestValidationLoss - 1e-6))
                            {
                                bestValidationLoss = epochValidationLoss;
                                bestEpoch = epoch;
                                bestVariableValues = sess.run(trainableVariables);
                            }
                            else if (earlyStopOnValidation &&
                                     _earlyStoppingPatience > 0 &&
                                     bestEpoch >= 0 &&
                                     epoch - bestEpoch >= _earlyStoppingPatience)
                            {
                                Console.WriteLine(
                                    $"Early stopping at epoch {epoch + 1}/{epochCount}; best validation loss {bestValidationLoss:F4} at epoch {bestEpoch + 1}.");
                                break;
                            }
                        }
                        else if (shouldLog)
                        {
                            Console.WriteLine($"Epoch {epoch + 1}/{epochCount} [race-softmax] - training completed.");
                        }
                    }
                    else if (shouldLog)
                    {
                        Console.WriteLine($"Epoch {epoch + 1}/{epochCount} [race-softmax] - training completed.");
                    }
                }

                if (!earlyStopOnValidation)
                {
                    bestEpoch = epochCount - 1;
                }

                if (bestVariableValues is not null && trainableVariables.Length > 0)
                {
                    var restoreOps = trainableVariables
                        .Select((variable, index) => tf.assign(variable, bestVariableValues[index]))
                        .ToArray();
                    sess.run(restoreOps);
                }

                var trainEvalBatches = BuildEvalBatches(trainNormalized, evalRaceBatchSize);
                EvaluateRacePredictions(
                    sess,
                    inferenceProbabilities,
                    x,
                    market,
                    mask,
                    batchShape,
                    trainEvalBatches,
                    trainPreds);

                NormalizePerRace(trainPreds, trainRaceIds);

                if (hasValidation)
                {
                    EvaluateRacePredictions(
                        sess,
                        inferenceProbabilities,
                        x,
                        market,
                        mask,
                        batchShape,
                        valEvalBatches,
                        valPreds);

                    NormalizePerRace(valPreds, valRaceIds);
                    validationTemperature = temperatureOverride.HasValue
                        ? temperatureOverride.Value
                        : RaceSoftmaxCalibration.FitTemperaturePerRaceCategorical(valPreds, valLabels, valRaceIds);
                }
                else if (temperatureOverride.HasValue)
                {
                    validationTemperature = temperatureOverride.Value;
                }

                if (Math.Abs(validationTemperature - 1.0) > 1e-9)
                {
                    RaceSoftmaxCalibration.ApplyTemperaturePerRace(valPreds, valRaceIds, validationTemperature);
                    RaceSoftmaxCalibration.ApplyTemperaturePerRace(trainPreds, trainRaceIds, validationTemperature);
                }

                if (hasValidation &&
                    swaSnapshots is { Count: > 0 } &&
                    trainableVariables.Length > 0)
                {
                    // Score the equal-weight average of the trailing epoch
                    // snapshots on dev, then restore the normal best-epoch
                    // weights so primary metrics, artifact persistence and
                    // downstream code are unchanged.
                    var averagedValues = AverageVariableSnapshots(swaSnapshots);
                    var currentValues = sess.run(trainableVariables);
                    try
                    {
                        var assignAveraged = trainableVariables
                            .Select((variable, index) => tf.assign(variable, averagedValues[index]))
                            .ToArray();
                        sess.run(assignAveraged);

                        var swaValPreds = new float[valLabels.Length];
                        EvaluateRacePredictions(
                            sess,
                            inferenceProbabilities,
                            x,
                            market,
                            mask,
                            batchShape,
                            valEvalBatches,
                            swaValPreds);
                        NormalizePerRace(swaValPreds, valRaceIds);
                        double swaTemperature = temperatureOverride.HasValue
                            ? temperatureOverride.Value
                            : RaceSoftmaxCalibration.FitTemperaturePerRaceCategorical(
                                swaValPreds,
                                valLabels,
                                valRaceIds);
                        if (Math.Abs(swaTemperature - 1.0) > 1e-9)
                        {
                            RaceSoftmaxCalibration.ApplyTemperaturePerRace(
                                swaValPreds,
                                valRaceIds,
                                swaTemperature);
                        }

                        var swaMetrics = RaceMetrics.Compute(valRaceIds, swaValPreds, valLabels);
                        swaValidationRaceLogLoss = swaMetrics.RaceLogLoss;
                        swaValidationTop1Accuracy = swaMetrics.Top1Accuracy;
                        swaValidationTop3Accuracy = swaMetrics.Top3Accuracy;
                        swaValidationRunnerLogLoss = swaMetrics.RunnerLogLoss;
                        swaValidationBrier = swaMetrics.Brier;
                        swaValidationTemperature = swaTemperature;
                        swaEpochsAveraged = swaSnapshots.Count;
                        Console.WriteLine(
                            $"[swa] trailing-{swaSnapshots.Count} epoch weight average - " +
                            $"val race LL: {swaMetrics.RaceLogLoss:F4} - runner LL: {swaMetrics.RunnerLogLoss:F4} - " +
                            $"top1: {swaMetrics.Top1Accuracy:F4} - top3: {swaMetrics.Top3Accuracy:F4} - T: {swaTemperature:F3}");
                    }
                    finally
                    {
                        var restoreLive = trainableVariables
                            .Select((variable, index) => tf.assign(variable, currentValues[index]))
                            .ToArray();
                        sess.run(restoreLive);
                    }
                }
            }
            catch (Exception ex)
            {
                HyperparameterFailed(param, ex);
                throw;
            }

            if (_profileTraining)
            {
                Console.WriteLine(
                    $"[profile] batch build {batchTicks / (double)Stopwatch.Frequency:F1}s, " +
                    $"train run {runTicks / (double)Stopwatch.Frequency:F1}s, " +
                    $"prefetch {(_batchPrefetch ? "on" : "off")}");
            }

            var trainMetrics = RaceMetrics.Compute(trainRaceIds, trainPreds, trainLabels);
            var valMetrics = RaceMetrics.Compute(valRaceIds, valPreds, valLabels);
            double trainLoss = trainMetrics.RunnerLogLoss;
            double trainBrier = trainMetrics.Brier;
            double valLoss = valMetrics.RunnerLogLoss;
            double valBrier = valMetrics.Brier;
            double trainAccuracy = trainMetrics.Top1Accuracy;
            double valAccuracy = valMetrics.Top1Accuracy;

            float offsetScaleValue = 1f;
            try
            {
                var scaleArray = sess.run(marketOffsetScale).ToArray<float>();
                if (scaleArray.Length > 0 && float.IsFinite(scaleArray[0]))
                {
                    offsetScaleValue = scaleArray[0];
                }
            }
            catch
            {
                offsetScaleValue = 1f;
            }

            var hiddenLayers = new List<LayerWeights>();
            for (int layerIndex = 0; layerIndex < hiddenWeightVars.Count; layerIndex++)
            {
                var weightVar = hiddenWeightVars[layerIndex];
                var biasVar = hiddenBiasVars[layerIndex];
                var layer = new LayerWeights
                {
                    Weights = ToJagged2DArray(sess.run(weightVar)),
                    Bias = sess.run(biasVar).ToArray<float>()
                };
                if (layerIndex < hiddenNormGammaVars.Count)
                {
                    layer.NormGamma = sess.run(hiddenNormGammaVars[layerIndex]).ToArray<float>();
                    layer.NormBeta = sess.run(hiddenNormBetaVars[layerIndex]).ToArray<float>();
                }
                hiddenLayers.Add(layer);
            }

            var outputLayer = new LayerWeights
            {
                Weights = ToJagged2DArray(sess.run(wOut)),
                Bias = sess.run(bOut).ToArray<float>()
            };

            var model = new TrainedModel
            {
                HiddenLayers = hiddenLayers,
                OutputLayer = outputLayer,
                Temperature = temperatureOverride ?? (float)validationTemperature,
                Objective = "RaceSoftmax",
                AuxiliaryWinLossWeight = auxWinWeight,
                AuxiliaryFinishLossWeight = auxFinishWeight,
                AuxiliaryPlaceLossWeight = auxPlaceWeight,
                PairwiseLossWeight = _pairwiseLossWeight,
                ClosingPriceDistillWeight = _closingPriceDistillWeight,
                MarketOffsetScale = useMarketOffset ? offsetScaleValue : 0f,
                MarketOffsetMode = marketOffsetMode,
                MarketBlind = marketBlind,
                BlendModelWeight = (float)blendModelWeight,
                BlendMarketWeight = (float)blendMarketWeight,
                NormalizationMode = "PerRaceSoftmax",
                Seed = seed,
                LayerNormalization = useLayerNorm,
                ResidualConnections = useResidual,
                LearningRateSchedule = _learningRateSchedule,
                Metadata = new FeatureMetadata
                {
                    Keys = new List<string>(dataset.FeatureKeys),
                    FeatureDimensions = new Dictionary<string, int>(dataset.FeatureDimensions),
                    StringMaps = dataset.StringMaps.ToDictionary(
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

            HyperparameterCompleted(
                param,
                trainAccuracy,
                valAccuracy,
                trainLoss,
                valLoss,
                trainBrier,
                valBrier,
                trainMetrics.RaceLogLoss,
                valMetrics.RaceLogLoss,
                valMetrics.Top3Accuracy);

            // A hyperparameter sweep trains many graphs in one process. Reset
            // the default graph so the next candidate starts clean. The
            // session is disposed by its `using` declaration and the graph
            // reset also runs via DefaultGraphReset when this method returns,
            // including on failure paths that never reach here.
            try { Tensorflow.ops.reset_default_graph(); } catch { }

            return new TrainingResult
            {
                TrainAccuracy = trainAccuracy,
                TrainLoss = trainLoss,
                TrainBrier = trainBrier,
                TrainRaceLogLoss = trainMetrics.RaceLogLoss,
                TrainTop3Accuracy = trainMetrics.Top3Accuracy,
                ValidationAccuracy = valAccuracy,
                ValidationLoss = valLoss,
                ValidationBrier = valBrier,
                ValidationRaceLogLoss = valMetrics.RaceLogLoss,
                ValidationTop3Accuracy = valMetrics.Top3Accuracy,
                ValidationTemperature = validationTemperature,
                Objective = "RaceSoftmax",
                AuxiliaryWinLossWeight = auxWinWeight,
                AuxiliaryFinishLossWeight = auxFinishWeight,
                AuxiliaryPlaceLossWeight = auxPlaceWeight,
                BestEpoch = hasValidation ? bestEpoch : null,
                SwaValidationRaceLogLoss = swaValidationRaceLogLoss,
                SwaValidationTop1Accuracy = swaValidationTop1Accuracy,
                SwaValidationTop3Accuracy = swaValidationTop3Accuracy,
                SwaValidationRunnerLogLoss = swaValidationRunnerLogLoss,
                SwaValidationBrier = swaValidationBrier,
                SwaValidationTemperature = swaValidationTemperature,
                SwaEpochsAveraged = swaEpochsAveraged,
                MarketOffsetScale = useMarketOffset ? offsetScaleValue : 0f,
                MarketOffsetMode = marketOffsetMode,
                MarketBlind = marketBlind,
                Seed = seed,
                NormalizationMode = "PerRaceSoftmax",
                TrainingPredictions = Array.AsReadOnly(trainPreds),
                TrainingLabels = Array.AsReadOnly(trainLabels),
                TrainingRaceIds = Array.AsReadOnly(trainRaceIds),
                ValidationPredictions = Array.AsReadOnly(valPreds),
                ValidationLabels = Array.AsReadOnly(valLabels),
                ValidationRaceIds = Array.AsReadOnly(valRaceIds),
                ValidationExamples = new System.Collections.ObjectModel.ReadOnlyCollection<RunnerExample>(valExamples),
                ModelArtifactFileName = artifact?.FileName,
                ModelHash = artifact?.Sha256,
                FeatureSchemaHash = model.FeatureSchemaHash,
                EpochCheckpoints = checkpoints.AsReadOnly(),
                Model = model
            };
        }

        /// <summary>
        /// Float mask selecting the categorical/one-hot dimensions of the
        /// encoded schema (feature keys that have a StringMaps entry), so the
        /// FM layer only forms interactions among sparse categorical fields.
        /// </summary>
        private static float[] BuildFmCategoricalMask(TrainingDataset dataset)
        {
            var mask = new float[dataset.FeatureCount];
            int offset = 0;
            foreach (var key in dataset.FeatureKeys)
            {
                int dimension = dataset.FeatureDimensions.TryGetValue(key, out var dim) ? dim : 0;
                if (dataset.StringMaps.ContainsKey(key))
                {
                    for (int j = 0; j < dimension && offset + j < mask.Length; j++)
                    {
                        mask[offset + j] = 1f;
                    }
                }
                offset += dimension;
            }
            return mask;
        }

        private static void ComputeNormalization(
            IReadOnlyList<RaceExample> races,
            int featureCount,
            int[]? featureIndices,
            out float[] means,
            out float[] stdDevs)
        {
            means = new float[featureCount];
            stdDevs = new float[featureCount];

            // Race-weighted normalization: every race contributes total
            // weight one (1/fieldSize per runner), matching the race-level
            // objective instead of letting large fields dominate the stats.
            // Walk the races directly instead of materialising a tuple per
            // runner, which was another full-dataset allocation per model.
            bool hasExamples = false;
            double totalWeight = 0d;
            foreach (var race in races)
            {
                if (race.Runners.Count == 0)
                {
                    continue;
                }

                hasExamples = true;
                double weight = 1.0 / race.Runners.Count;
                for (int k = 0; k < race.Runners.Count; k++)
                {
                    totalWeight += weight;
                }
            }

            if (!hasExamples)
            {
                for (int j = 0; j < featureCount; j++)
                {
                    stdDevs[j] = 1f;
                }
                return;
            }

            for (int j = 0; j < featureCount; j++)
            {
                int sourceIndex = featureIndices is null ? j : featureIndices[j];
                double sum = 0;
                foreach (var race in races)
                {
                    if (race.Runners.Count == 0)
                    {
                        continue;
                    }

                    double weight = 1.0 / race.Runners.Count;
                    for (int k = 0; k < race.Runners.Count; k++)
                    {
                        sum += weight * race.Runners[k].Features[sourceIndex];
                    }
                }
                means[j] = (float)(sum / totalWeight);
            }

            for (int j = 0; j < featureCount; j++)
            {
                int sourceIndex = featureIndices is null ? j : featureIndices[j];
                double variance = 0;
                foreach (var race in races)
                {
                    if (race.Runners.Count == 0)
                    {
                        continue;
                    }

                    double weight = 1.0 / race.Runners.Count;
                    for (int k = 0; k < race.Runners.Count; k++)
                    {
                        double diff = race.Runners[k].Features[sourceIndex] - means[j];
                        variance += weight * diff * diff;
                    }
                }
                stdDevs[j] = (float)Math.Sqrt(variance / totalWeight);
                if (stdDevs[j] == 0f || !float.IsFinite(stdDevs[j]))
                {
                    stdDevs[j] = 1f;
                }
            }
        }

        private static NormalizedRaceSet BuildNormalizedRaceSet(
            IReadOnlyList<RaceExample> races,
            int featureCount,
            int[]? featureIndices,
            float[] means,
            float[] stdDevs,
            bool useLogProbOffset,
            DateTime referenceDate = default,
            double recencyHalfLifeDays = 0d,
            bool[]? marketFeatureMask = null)
        {
            int raceCount = races.Count;
            var data = new NormalizedRaceSet
            {
                RaceCount = raceCount,
                FeatureCount = featureCount,
                RunnerCounts = new int[raceCount],
                RunnerStarts = new int[raceCount],
                RaceWeights = new float[raceCount]
            };

            int totalRunners = 0;
            for (int i = 0; i < raceCount; i++)
            {
                data.RunnerStarts[i] = totalRunners;
                int count = races[i].Runners.Count;
                data.RunnerCounts[i] = count;
                totalRunners += count;
            }

            long totalValues = (long)totalRunners * featureCount;
            if (totalValues > int.MaxValue)
            {
                throw new InvalidOperationException(
                    $"Encoded split is too large to cache in one normalised matrix ({totalRunners} runners x {featureCount} features).");
            }

            data.Features = new float[(int)totalValues];
            data.Labels = new float[totalRunners];
            data.MarketOffsets = new float[totalRunners];
            data.FinishTargets = new float[totalRunners];
            data.FinishMask = new float[totalRunners];
            data.PlaceTargets = new float[totalRunners];
            data.ClosingTargets = new float[totalRunners];
            data.ClosingMask = new float[totalRunners];

            for (int i = 0; i < raceCount; i++)
            {
                var race = races[i];
                TryBuildClosingPriceTargets(race.Runners, out var closingTargetsForRace);
                float raceWeight = 1f;
                if (recencyHalfLifeDays > 0d &&
                    referenceDate != default &&
                    race.RaceDate != default)
                {
                    double ageDays = Math.Max(0d, (referenceDate - race.RaceDate).TotalDays);
                    raceWeight = (float)Math.Pow(0.5d, ageDays / recencyHalfLifeDays);
                }
                data.RaceWeights[i] = raceWeight;

                int flatStart = data.RunnerStarts[i];
                for (int k = 0; k < race.Runners.Count; k++)
                {
                    int runnerIndex = flatStart + k;
                    var runner = race.Runners[k];
                    int featureOffset = runnerIndex * featureCount;
                    for (int j = 0; j < featureCount; j++)
                    {
                        int sourceIndex = featureIndices is null ? j : featureIndices[j];
                        float normalized = (runner.Features[sourceIndex] - means[j]) / stdDevs[j];
                        if (marketFeatureMask is not null && marketFeatureMask[j])
                        {
                            // A market-blind ensemble member must not see the
                            // price, even though the shared schema contains the
                            // market columns.
                            normalized = 0f;
                        }

                        data.Features[featureOffset + j] = Math.Clamp(normalized, -5f, 5f);
                    }

                    data.Labels[runnerIndex] = runner.Label;
                    data.MarketOffsets[runnerIndex] = useLogProbOffset
                        ? runner.MarketLogProbability
                        : runner.MarketLogit;
                    if (runner.HasFinishTarget)
                    {
                        data.FinishTargets[runnerIndex] = runner.FinishTarget;
                        data.FinishMask[runnerIndex] = 1f;
                    }
                    if (runner.HasFinishTarget &&
                        runner.FinishPosition is >= 1 and <= 3)
                    {
                        data.PlaceTargets[runnerIndex] = 1f;
                    }
                    if (closingTargetsForRace.Length == race.Runners.Count)
                    {
                        data.ClosingTargets[runnerIndex] = closingTargetsForRace[k];
                        data.ClosingMask[runnerIndex] = 1f;
                    }
                }
            }

            return data;
        }

        private static RaceBatchData BuildRaceBatchFromNormalized(
            NormalizedRaceSet data,
            int[] raceOrder,
            int orderStart,
            int raceCount,
            bool includeFlatIndices)
        {
            int maxRunners = 1;
            for (int r = 0; r < raceCount; r++)
            {
                maxRunners = Math.Max(maxRunners, data.RunnerCounts[raceOrder[orderStart + r]]);
            }

            int slots = raceCount * maxRunners;
            int featureCount = data.FeatureCount;
            var batch = new RaceBatchData
            {
                Features = new float[slots, featureCount],
                Labels = new float[slots],
                MarketOffsets = new float[slots],
                Mask = new float[slots],
                SampleWeights = new float[slots],
                FinishTargets = new float[slots],
                FinishMask = new float[slots],
                PlaceTargets = new float[slots],
                ClosingTargets = new float[slots],
                ClosingMask = new float[slots],
                FlatIndices = includeFlatIndices
                    ? Enumerable.Repeat(-1, slots).ToArray()
                    : Array.Empty<int>(),
                RaceCount = raceCount,
                MaxRunners = maxRunners
            };

            for (int r = 0; r < raceCount; r++)
            {
                int raceIndex = raceOrder[orderStart + r];
                int runnerCount = data.RunnerCounts[raceIndex];
                int flatStart = data.RunnerStarts[raceIndex];
                float raceWeight = data.RaceWeights[raceIndex];
                for (int k = 0; k < runnerCount; k++)
                {
                    int slot = r * maxRunners + k;
                    int sourceRow = flatStart + k;
                    int sourceOffset = sourceRow * featureCount;
                    for (int j = 0; j < featureCount; j++)
                    {
                        batch.Features[slot, j] = data.Features[sourceOffset + j];
                    }

                    batch.Labels[slot] = data.Labels[sourceRow];
                    batch.MarketOffsets[slot] = data.MarketOffsets[sourceRow];
                    batch.Mask[slot] = 1f;
                    batch.SampleWeights[slot] = raceWeight;
                    if (data.FinishMask[sourceRow] != 0f)
                    {
                        batch.FinishTargets[slot] = data.FinishTargets[sourceRow];
                        batch.FinishMask[slot] = 1f;
                    }
                    batch.PlaceTargets[slot] = data.PlaceTargets[sourceRow];
                    if (data.ClosingMask[sourceRow] != 0f)
                    {
                        batch.ClosingTargets[slot] = data.ClosingTargets[sourceRow];
                        batch.ClosingMask[slot] = 1f;
                    }
                    if (includeFlatIndices)
                    {
                        batch.FlatIndices[slot] = flatStart + k;
                    }
                }
            }

            return batch;
        }

        private static List<RaceBatchData> BuildEvalBatches(NormalizedRaceSet data, int raceBatchSize)
        {
            var batches = new List<RaceBatchData>();
            if (data.RaceCount == 0)
            {
                return batches;
            }

            var order = Enumerable.Range(0, data.RaceCount).ToArray();
            for (int start = 0; start < order.Length; start += raceBatchSize)
            {
                int raceCount = Math.Min(raceBatchSize, order.Length - start);
                batches.Add(BuildRaceBatchFromNormalized(
                    data,
                    order,
                    start,
                    raceCount,
                    includeFlatIndices: true));
            }

            return batches;
        }

        private static void EvaluateRacePredictions(
            Session session,
            Tensor probabilities,
            Tensor x,
            Tensor market,
            Tensor mask,
            Tensor batchShape,
            IReadOnlyList<RaceBatchData> batches,
            float[] destination)
        {
            if (batches.Count == 0)
            {
                return;
            }

            foreach (var batch in batches)
            {
                var results = session.run(
                    new[] { probabilities },
                    new FeedItem(x, np.array(batch.Features, dtype: tf.float32)),
                    new FeedItem(market, np.array(batch.MarketOffsets, dtype: tf.float32)),
                    new FeedItem(mask, np.array(batch.Mask, dtype: tf.float32)),
                    new FeedItem(batchShape, np.array(new[] { batch.RaceCount, batch.MaxRunners }, dtype: tf.int32)));

                var chunk = results[0].ToArray<float>();
                var indices = batch.FlatIndices;
                for (int i = 0; i < chunk.Length && i < indices.Length; i++)
                {
                    if (indices[i] >= 0)
                    {
                        destination[indices[i]] = chunk[i];
                    }
                }
            }
        }

        internal static void NormalizePerRace(float[] predictions, IReadOnlyList<int> raceIds)
            => RaceSoftmaxCalibration.NormalizePerRace(predictions, raceIds);

        /// <summary>
        /// Equal-weight element-wise average of per-epoch variable snapshots.
        /// Scalars are passed through unchanged (their gradient effect is
        /// negligible and their NDArray rank-0 shape is easiest to preserve).
        /// </summary>
        private static NDArray[] AverageVariableSnapshots(IReadOnlyCollection<NDArray[]> snapshots)
        {
            if (snapshots is null || snapshots.Count == 0)
            {
                throw new ArgumentException("At least one variable snapshot is required.", nameof(snapshots));
            }

            var snapshotList = snapshots.ToList();
            int snapshotCount = snapshotList.Count;
            int variableCount = snapshotList[0].Length;
            var averaged = new NDArray[variableCount];
            for (int variableIndex = 0; variableIndex < variableCount; variableIndex++)
            {
                var template = snapshotList[snapshotCount - 1][variableIndex];
                if (template.ndim == 0)
                {
                    averaged[variableIndex] = template;
                    continue;
                }

                if (template.ndim > 2)
                {
                    throw new NotSupportedException(
                        $"Cannot average a {template.ndim}-D variable snapshot.");
                }

                var first = snapshotList[0][variableIndex].ToArray<float>();
                var mean = new float[first.Length];
                for (int snapshotIndex = 0; snapshotIndex < snapshotCount; snapshotIndex++)
                {
                    var values = snapshotList[snapshotIndex][variableIndex].ToArray<float>();
                    if (values.Length != mean.Length)
                    {
                        throw new InvalidOperationException(
                            "Variable snapshot shapes do not match across epochs.");
                    }

                    for (int i = 0; i < mean.Length; i++)
                    {
                        mean[i] += values[i];
                    }
                }

                for (int i = 0; i < mean.Length; i++)
                {
                    mean[i] /= snapshotCount;
                }

                if (template.ndim == 1)
                {
                    averaged[variableIndex] = np.array(mean, dtype: tf.float32);
                }
                else
                {
                    int rows = (int)template.shape[0];
                    int cols = (int)template.shape[1];
                    var matrix = new float[rows, cols];
                    for (int r = 0; r < rows; r++)
                    {
                        for (int c = 0; c < cols; c++)
                        {
                            matrix[r, c] = mean[r * cols + c];
                        }
                    }

                    averaged[variableIndex] = np.array(matrix, dtype: tf.float32);
                }
            }

            return averaged;
        }

        private static float[][] ToJagged2DArray(NDArray array)
        {
            if (array.ndim != 2)
            {
                throw new InvalidOperationException($"Expected 2-D tensor but received rank {array.ndim}");
            }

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

        private ModelArtifact? PersistTrainedModel(TrainedModel model, bool activate)
        {
            try
            {
                var artifact = ModelArtifactStore.Save(model, _modelDirectory, activate);
                Console.WriteLine(
                    $"[AI] Persisted model artifact {artifact.FileName} " +
                    $"(sha256 {artifact.Sha256[..Math.Min(12, artifact.Sha256.Length)]}, active={activate}).");
                return artifact;
            }
            catch (Exception ex)
            {
                // Activating a model is part of the training contract: if the
                // artifact cannot be written, the run must fail rather than
                // leave MLParameters pointing at a missing file.
                if (activate)
                {
                    throw new InvalidOperationException(
                        $"The trained model could not be persisted to '{_modelDirectory}'.", ex);
                }

                Console.Error.WriteLine($"[AI] Could not persist model artifact: {ex.Message}");
                return null;
            }
        }
    }
}
