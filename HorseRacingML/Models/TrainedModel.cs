
using System;
using System.Collections.Generic;

namespace HorseRacingML.ML
{
    public class LayerWeights
    {
        public float[][] Weights { get; set; } = Array.Empty<float[]>();
        public float[] Bias { get; set; } = Array.Empty<float>();
        /// <summary>
        /// Optional LayerNorm scale/shift for this hidden layer when the
        /// artifact was trained with <see cref="TrainedModel.LayerNormalization"/>.
        /// </summary>
        public float[]? NormGamma { get; set; }
        public float[]? NormBeta { get; set; }
    }

    public class FeatureMetadata
    {
        public List<string> Keys { get; set; } = new();
        public Dictionary<string, int> FeatureDimensions { get; set; } = new();
        public Dictionary<string, Dictionary<string, int>> StringMaps { get; set; } = new();
    }

    public class TrainedModel
    {
        public List<LayerWeights> HiddenLayers { get; set; } = new();
        public LayerWeights OutputLayer { get; set; } = new LayerWeights();
        /// <summary>
        /// Temperature used to calibrate the output sigmoid. Values below 1 make
        /// the model more confident, values above 1 make it less confident.
        /// </summary>
        public float Temperature { get; set; } = 1f;
        /// <summary>
        /// "Binary" for the legacy pointwise sigmoid objective, or
        /// "RaceSoftmax" for the conditional-logit objective.
        /// </summary>
        public string Objective { get; set; } = "Binary";
        /// <summary>
        /// Weight of the auxiliary pointwise win head used while training a
        /// RaceSoftmax model. The head is a training-only regulariser; it is not
        /// part of the persisted inference graph.
        /// </summary>
        public float AuxiliaryWinLossWeight { get; set; }
        /// <summary>
        /// Weight of the auxiliary finishing-position head. Like the win head it
        /// only shapes the shared trunk during training and is not evaluated at
        /// inference time.
        /// </summary>
        public float AuxiliaryFinishLossWeight { get; set; }
        /// <summary>
        /// Weight of the auxiliary top-3 place softmax head. Like the win and
        /// finish heads it only shapes the shared trunk during training and is
        /// not part of the persisted inference graph.
        /// </summary>
        public float AuxiliaryPlaceLossWeight { get; set; }
        /// <summary>
        /// Weight of the closing-price (industry SP) soft-target distillation
        /// loss used during RaceSoftmax training. It is a training-only target
        /// and not part of the persisted inference graph.
        /// </summary>
        public float ClosingPriceDistillWeight { get; set; }
        /// <summary>
        /// Weight of the training-only winner-versus-field pairwise ranking
        /// regulariser. It is not part of the inference graph.
        /// </summary>
        public float PairwiseLossWeight { get; set; }
        /// <summary>
        /// Additive market offset scale used by RaceSoftmax models. The offset
        /// itself is selected by <see cref="MarketOffsetMode"/>.
        /// </summary>
        public float MarketOffsetScale { get; set; }
        /// <summary>
        /// "Logit" for the legacy log-odds offset, or "LogProb" for the
        /// race-softmax market prior (centred log market probabilities).
        /// Old weight files default to "Logit".
        /// </summary>
        public string MarketOffsetMode { get; set; } = "Logit";
        /// <summary>
        /// True when the network was trained without market features.
        /// </summary>
        public bool MarketBlind { get; set; }

        /// <summary>
        /// Hidden-layer architecture flags. Defaults preserve the original
        /// ReLU MLP inference contract; the runtime reads these flags from the
        /// artifact so non-default architectures cannot be scored with the
        /// wrong forward pass.
        /// </summary>
        public bool LayerNormalization { get; set; }
        public bool ResidualConnections { get; set; }

        /// <summary>Learning-rate schedule used to train this artifact (provenance).</summary>
        public string LearningRateSchedule { get; set; } = "constant";

        /// <summary>
        /// Optional LightGBM calibration: raw ranker scores are divided by
        /// this temperature and shifted by LightGbmMarketWeight times the
        /// centred log market probability before the within-race softmax.
        /// Old artifacts default to 1 / 0 (raw softmax, unchanged).
        /// </summary>
        public float LightGbmTemperature { get; set; } = 1f;
        public float LightGbmMarketWeight { get; set; }

        /// <summary>
        /// Weight on the model log-probabilities in the final two-parameter
        /// market blend. 1 with a market weight of 0 means "no blend".
        /// </summary>
        public float BlendModelWeight { get; set; } = 1f;
        /// <summary>
        /// Weight on the market log-probabilities in the final blend.
        /// </summary>
        public float BlendMarketWeight { get; set; }
        public string NormalizationMode { get; set; } = "Raw";
        /// <summary>
        /// Training seed used to initialise this network. Older artifacts do
        /// not contain it; ensemble retraining uses it when present so the
        /// deployed members keep their original seeds.
        /// </summary>
        public int? Seed { get; set; }
        public FeatureMetadata Metadata { get; set; } = new FeatureMetadata();
        public NormalizationParameters Normalization { get; set; } = new NormalizationParameters();

        /// <summary>
        /// Timestamp written when the artifact is persisted. Older files may
        /// contain the default value and are treated as legacy artifacts.
        /// </summary>
        public DateTime TrainedUtc { get; set; }

        /// <summary>
        /// Hash of the feature keys, dimensions and category maps. It lets a
        /// training run and an evaluation run prove they use the same schema.
        /// </summary>
        public string FeatureSchemaHash { get; set; } = string.Empty;

        /// <summary>
        /// Artifact format version. Increased when the inference contract changes.
        /// </summary>
        public string ModelVersion { get; set; } = "2";

        /// <summary>
        /// Optional seed ensemble. When this list is non-empty the top-level
        /// weights are ignored for scoring and each member contributes one
        /// probability vector, averaged in log space within the race. The
        /// members share the feature schema and normalisation; they differ only
        /// in their weights, market offset scale and temperature.
        /// </summary>
        public List<TrainedModel> Members { get; set; } = new();

        public bool IsEnsemble => Members is { Count: > 0 };

        public const string ArithmeticEnsembleCombination = "Arithmetic";
        public const string GeometricEnsembleCombination = "Geometric";

        /// <summary>
        /// Combination rule for seed-ensemble members: "Arithmetic" averages
        /// probabilities within the race, "Geometric" averages log
        /// probabilities. Old artifacts without this property default to the
        /// historical geometric rule; new training writes the configured mode.
        /// </summary>
        public string EnsembleCombination { get; set; } = GeometricEnsembleCombination;

        /// <summary>
        /// Optional ML.NET LightGBM ranking model stored next to this JSON
        /// artifact. When set, the member is scored by LightGBM (scores are
        /// softmaxed within the race) instead of the TensorFlow trunk.
        /// </summary>
        public string? LightGbmModelFile { get; set; }

        /// <summary>
        /// Optional deployable field-size-bucket Platt calibration. The final
        /// per-runner probabilities are calibrated after the model/ensemble
        /// combination and renormalised within the race. Buckets are ordered by
        /// maximum field size; the last bucket should normally be int.MaxValue.
        /// </summary>
        public List<FieldCalibrationBucket> FieldCalibration { get; set; } = new();

        /// <summary>
        /// Optional deployable market-rank-bucket Platt calibration. Runners
        /// are ranked by their no-vig market probability within the race
        /// (1, 2, 3, 4-6, 7+), and each rank group uses its own Platt
        /// intercept/slope. Applied after base softening and field calibration
        /// and before market-probability-band calibration.
        /// </summary>
        public List<RankBucketCalibrationBucket> RankBucketCalibration { get; set; } = new();

        /// <summary>
        /// Optional deployable model-rank-bucket Platt calibration. Runners are
        /// ranked by the model's own probability within the race (1, 2, 3,
        /// 4-6, 7+) after base softening and field calibration. Applied before
        /// market-rank and market-probability-band calibration.
        /// </summary>
        public List<RankBucketCalibrationBucket> ModelRankBucketCalibration { get; set; } = new();

        /// <summary>
        /// Optional deployable market-probability-band Platt calibration.
        /// Favourite-longshot bias means the residual error of a model can
        /// differ between short-priced favourites and longshots even when the
        /// overall temperature is right. Buckets are selected by the no-vig
        /// market probability of the runner (ordered by
        /// <see cref="MarketProbabilityCalibrationBucket.MaxMarketProbability"/>)
        /// and applied after base softening, field calibration and rank
        /// calibration.
        /// </summary>
        public List<MarketProbabilityCalibrationBucket> MarketProbabilityCalibration { get; set; } = new();

        /// <summary>
        /// Base final-race probability softening applied once at the top
        /// level of <see cref="TrainedModelRuntime"/> before final calibration:
        /// each probability is raised to this power and the race is renormalised
        /// (p_i proportional to p_i^gamma). Values below 1 soften
        /// overconfident outputs without changing the ranking; 1 disables
        /// the transform. The default 0.94 is the dev-selected exponent for
        /// the model-92 live ensemble (blend evaluator: dev/test race log
        /// loss improved with Top1/Top3 unchanged). Ensemble members' values
        /// are ignored while they are scored as part of an ensemble; the
        /// top-level artifact's value is the one applied. Artifacts saved
        /// before this property existed deserialize with the default.
        /// </summary>
        public const float DefaultProbabilityExponent = 0.94f;

        public float ProbabilityExponent { get; set; } = DefaultProbabilityExponent;
    }

    public class FieldCalibrationBucket
    {
        public int MaxFieldSize { get; set; } = int.MaxValue;
        public double Intercept { get; set; }
        public double Slope { get; set; } = 1d;
    }

    public class RankBucketCalibrationBucket
    {
        public int MaxMarketRank { get; set; } = int.MaxValue;
        public double Intercept { get; set; }
        public double Slope { get; set; } = 1d;
    }

    public class MarketProbabilityCalibrationBucket
    {
        public double MaxMarketProbability { get; set; } = 1d;
        public double Intercept { get; set; }
        public double Slope { get; set; } = 1d;
    }
}