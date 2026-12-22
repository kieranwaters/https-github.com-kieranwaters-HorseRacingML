using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    public sealed class FullHistoryEnsembleRetrainOptions
    {
        /// <summary>Source MLParameters row. Defaults to the active row.</summary>
        public int? SourceParameterId { get; set; }
        public DateTime? MinimumRaceDate { get; set; }
        public DateTime? MaximumRaceDate { get; set; }
        public int? Epochs { get; set; }
        public IReadOnlyList<int>? Seeds { get; set; }
        public IReadOnlyList<float>? Temperatures { get; set; }
        public bool Activate { get; set; } = true;
    }

    public sealed class FullHistoryMemberPlan
    {
        public FullHistoryMemberPlan(int seed, float temperature, int epochs)
        {
            Seed = seed;
            Temperature = temperature;
            Epochs = epochs;
        }

        public int Seed { get; }
        public float Temperature { get; }
        public int Epochs { get; }
    }

    public sealed class FullHistoryEnsembleRetrainResult
    {
        public int ParameterId { get; init; }
        public int SourceParameterId { get; init; }
        public int MemberCount { get; init; }
        public int TrainingRaceCount { get; init; }
        public int TrainingRowCount { get; init; }
        public DateTime TrainingStartDate { get; init; }
        public DateTime TrainingEndDate { get; init; }
        public int Epochs { get; init; }
        public string ArtifactFileName { get; init; } = string.Empty;
        public string ModelHash { get; init; } = string.Empty;
        public string FeatureSchemaHash { get; init; } = string.Empty;
        public string EnsembleCombination { get; init; } = string.Empty;
        public IReadOnlyList<int> MemberSeeds { get; init; } = Array.Empty<int>();
        public IReadOnlyList<float> MemberTemperatures { get; init; } = Array.Empty<float>();
        public bool Activated { get; init; }
    }

    /// <summary>
    /// Refits an existing RaceSoftmax model (or multi-seed ensemble) on the
    /// complete eligible history through the latest race, reusing the source
    /// artifact's feature schema and per-member seeds/temperatures. This is the
    /// deployment retrain used after holdout validation: it writes a new
    /// artifact and an MLParameters row with SelectedOn="FullData" while
    /// copying the source row's holdout metrics for provenance.
    /// </summary>
    public static class FullHistoryEnsembleRetrainer
    {
        public static FullHistoryEnsembleRetrainResult Run(
            RacingRepository repository,
            HyperparameterTrainer trainer,
            IConfiguration configuration,
            FullHistoryEnsembleRetrainOptions? options = null,
            Action<string>? log = null,
            CancellationToken cancellationToken = default)
        {
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));

            options ??= new FullHistoryEnsembleRetrainOptions();
            log ??= _ => { };
            var training = TrainingOptions.Bind(configuration);

            int sourceId = options.SourceParameterId
                ?? repository.GetActiveMLParameter()?.Id
                ?? throw new InvalidOperationException("No active MLParameters row was found.");
            var source = repository.GetMLParameterById(sourceId)
                ?? throw new InvalidOperationException($"No MLParameters row with Id {sourceId} was found.");
            if (!string.Equals(source.Objective, "RaceSoftmax", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Source row {source.Id} is not a RaceSoftmax model; full-history ensemble retraining only supports RaceSoftmax.");
            }

            string sourcePath = ModelArtifactStore.ResolveArtifactPath(trainer.ModelDirectory, source.ModelArtifact);
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                throw new InvalidOperationException(
                    $"Source artifact '{source.ModelArtifact ?? "(active)"}' was not found in {trainer.ModelDirectory}.");
            }

            var sourceRuntime = TrainedModelRuntime.TryLoad(sourcePath, out var sourceLoadStatus)
                ?? throw new InvalidOperationException(
                    $"Could not load source artifact {Path.GetFileName(sourcePath)}: {sourceLoadStatus}");
            var sourceModel = sourceRuntime.Model;
            if (!sourceRuntime.IsRaceSoftmax)
            {
                throw new InvalidOperationException(
                    $"Source artifact {Path.GetFileName(sourcePath)} is not a RaceSoftmax runtime.");
            }

            var plan = BuildMemberPlan(
                sourceModel,
                source,
                training,
                options.Epochs,
                options.Seeds,
                options.Temperatures);
            if (plan.Count == 0)
            {
                throw new InvalidOperationException("The source model has no trainable members.");
            }

            DateTime startDate = options.MinimumRaceDate?.Date
                ?? source.EarliestTrainingDate?.Date
                ?? source.TrainingStartDate?.Date
                ?? (training.MinimumMarketRaceDate ?? training.MinimumRaceDate);
            DateTime endDate = options.MaximumRaceDate?.Date ?? DateTime.Today;
            if (endDate < startDate)
            {
                throw new InvalidOperationException(
                    $"The retrain end date {endDate:yyyy-MM-dd} is before the start date {startDate:yyyy-MM-dd}.");
            }

            log(
                $"[full-retrain] source row {source.Id} ({Path.GetFileName(sourcePath)}): " +
                $"members={plan.Count}, seeds={string.Join(",", plan.Select(member => member.Seed))}, " +
                $"temperatures={string.Join(",", plan.Select(member => member.Temperature.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))}, " +
                $"epochs={plan[0].Epochs}, combination={FormatCombination(sourceModel)}, " +
                $"placeWeight={trainer.AuxiliaryPlaceLossWeight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}");
            log($"[full-retrain] eligible race window {startDate:yyyy-MM-dd} -> {endDate:yyyy-MM-dd}");

            var allRaceIds = training.RequirePreOffPrice
                ? repository.GetRaceIdsWithOpeningPrice(startDate, endDate)
                : repository.GetRaceIdsBetweenDates(startDate, endDate);
            if (allRaceIds.Count == 0)
            {
                throw new InvalidOperationException(
                    $"No eligible races were found between {startDate:yyyy-MM-dd} and {endDate:yyyy-MM-dd}.");
            }

            log($"[full-retrain] Encoding {allRaceIds.Count:N0} races with the source feature schema...");
            var raceSet = new HashSet<int>(allRaceIds);
            var dataset = trainer.LoadEncodedTrainingDataset(
                includeRaceIds: raceSet,
                includeIdentifiers: true,
                minimumRaceDate: null,
                requireMarketPrice: !training.KeepUnpricedRunners,
                metadataRaceIds: null,
                marketBlind: source.MarketBlind ?? training.MarketBlind,
                metadataOverride: sourceModel.Metadata,
                cancellationToken: cancellationToken);
            if (dataset.TrainingRaces.Count == 0)
            {
                throw new InvalidOperationException(
                    "The full-history training dataset was empty after feature encoding.");
            }

            int trainingRaceCount = dataset.TrainingRaces.Count;
            int trainingRowCount = dataset.TrainingRaces.Sum(race => race.Runners.Count);
            log(
                $"[full-retrain] Encoded {trainingRaceCount:N0} races, {trainingRowCount:N0} runners, " +
                $"{dataset.FeatureCount} features.");

            var memberModels = new List<TrainedModel>(plan.Count);
            for (int i = 0; i < plan.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var memberPlan = plan[i];
                var memberParameter = BuildMemberParameter(
                    source,
                    training,
                    memberPlan.Seed,
                    memberPlan.Epochs,
                    startDate);
                log(
                    $"[full-retrain] Training member {i + 1}/{plan.Count} " +
                    $"(seed {memberPlan.Seed}, temperature {memberPlan.Temperature.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}, " +
                    $"epochs {memberPlan.Epochs})...");
                var memberResult = trainer.Train(
                    memberParameter,
                    0,
                    1,
                    dataset,
                    persistWeights: false,
                    temperatureOverride: memberPlan.Temperature,
                    earlyStopOnValidation: false,
                    blendModelWeight: source.BlendModelWeight ?? 1d,
                    blendMarketWeight: source.BlendMarketWeight ?? 0d,
                    activateModel: false,
                    cancellationToken: cancellationToken);
                if (memberResult.Model is null)
                {
                    throw new InvalidOperationException(
                        $"Member {i + 1} (seed {memberPlan.Seed}) produced no model.");
                }

                memberResult.Model.Seed = memberPlan.Seed;
                memberModels.Add(memberResult.Model);
                log(
                    $"[full-retrain] Member {i + 1} complete: " +
                    $"train race LL {memberResult.TrainRaceLogLoss:F4}, top1 {memberResult.TrainAccuracy:P2}, " +
                    $"offset scale {memberResult.MarketOffsetScale:F4}.");
            }

            var artifactModel = BuildArtifactModel(sourceModel, memberModels);
            var artifact = ModelArtifactStore.Save(artifactModel, trainer.ModelDirectory, activate: false);
            log($"[full-retrain] Saved artifact {artifact.FileName} ({artifact.Sha256[..12]}).");

            var newRuntime = TrainedModelRuntime.TryLoad(artifact.FullPath, out var verifyStatus)
                ?? throw new InvalidOperationException(
                    $"Saved artifact {artifact.FileName} failed runtime verification: {verifyStatus}");
            if (newRuntime.MemberCount != plan.Count)
            {
                throw new InvalidOperationException(
                    $"Saved artifact {artifact.FileName} has {newRuntime.MemberCount} member(s), expected {plan.Count}.");
            }

            DateTime firstRaceDate = repository.GetRaceDate(allRaceIds[0])?.Date ?? startDate;
            DateTime lastRaceDate = repository.GetRaceDate(allRaceIds[^1])?.Date ?? endDate;
            var finalRow = CloneRow(source);
            finalRow.Id = 0;
            finalRow.RunDate = DateTime.UtcNow;
            finalRow.EarliestTrainingDate = startDate;
            finalRow.TrainingStartDate = firstRaceDate;
            finalRow.TrainingEndDate = lastRaceDate;
            finalRow.TrainingRaceCount = trainingRaceCount;
            finalRow.TrainingRowCount = trainingRowCount;
            finalRow.SelectedOn = "FullData";
            finalRow.Epochs = plan[0].Epochs;
            finalRow.BestEpoch = plan[0].Epochs - 1;
            finalRow.Seed = plan[0].Seed;
            finalRow.MarketOffsetScale = artifactModel.MarketOffsetScale;
            finalRow.ModelArtifact = artifact.FileName;
            finalRow.ModelHash = artifact.Sha256;
            finalRow.FeatureSchemaHash = artifact.FeatureSchemaHash;
            finalRow.EnsembleSize = plan.Count;
            finalRow.FeatureKeyCount = dataset.FeatureKeys.Count;
            finalRow.FeatureCount = dataset.FeatureCount;
            finalRow.IsActive = false;

            int parameterId = repository.InsertMLParameter(finalRow);
            if (options.Activate)
            {
                repository.ActivateMLParameter(
                    parameterId,
                    artifact.FileName,
                    artifact.Sha256,
                    artifact.FeatureSchemaHash);
                ModelArtifactStore.Activate(
                    trainer.ModelDirectory,
                    artifact.FileName,
                    artifact.Sha256,
                    artifact.FeatureSchemaHash);
            }

            log(
                $"[full-retrain] Saved MLParameters row {parameterId} " +
                $"({(options.Activate ? "active" : "inactive")}, {plan.Count} member(s), " +
                $"trained on {trainingRaceCount:N0} races / {trainingRowCount:N0} runners through {lastRaceDate:yyyy-MM-dd}).");

            return new FullHistoryEnsembleRetrainResult
            {
                ParameterId = parameterId,
                SourceParameterId = source.Id,
                MemberCount = plan.Count,
                TrainingRaceCount = trainingRaceCount,
                TrainingRowCount = trainingRowCount,
                TrainingStartDate = firstRaceDate,
                TrainingEndDate = lastRaceDate,
                Epochs = plan[0].Epochs,
                ArtifactFileName = artifact.FileName,
                ModelHash = artifact.Sha256,
                FeatureSchemaHash = artifact.FeatureSchemaHash,
                EnsembleCombination = artifactModel.IsEnsemble
                    ? NormalizeCombination(artifactModel.EnsembleCombination, training.EnsembleCombination)
                    : string.Empty,
                MemberSeeds = plan.Select(member => member.Seed).ToList(),
                MemberTemperatures = plan.Select(member => member.Temperature).ToList(),
                Activated = options.Activate
            };
        }

        internal static IReadOnlyList<FullHistoryMemberPlan> BuildMemberPlan(
            TrainedModel sourceModel,
            MLParameter sourceRow,
            TrainingOptions training,
            int? epochsOverride,
            IReadOnlyList<int>? seedsOverride,
            IReadOnlyList<float>? temperaturesOverride)
        {
            var members = sourceModel.Members is { Count: > 0 }
                ? sourceModel.Members
                : new List<TrainedModel> { sourceModel };
            int epochs = epochsOverride
                ?? (sourceRow.BestEpoch.HasValue
                    ? Math.Max(1, sourceRow.BestEpoch.Value + 1)
                    : Math.Max(1, sourceRow.Epochs));
            int fallbackSeed = sourceRow.Seed ?? training.Seed;
            float fallbackTemperature = sourceRow.DevTemperature.HasValue
                ? (float)sourceRow.DevTemperature.Value
                : 1f;

            if (seedsOverride is not null && seedsOverride.Count != members.Count)
            {
                throw new InvalidOperationException(
                    $"Expected {members.Count} seed(s) for the source model, got {seedsOverride.Count}.");
            }
            if (temperaturesOverride is not null && temperaturesOverride.Count != members.Count)
            {
                throw new InvalidOperationException(
                    $"Expected {members.Count} temperature(s) for the source model, got {temperaturesOverride.Count}.");
            }

            var plan = new List<FullHistoryMemberPlan>(members.Count);
            var usedSeeds = new HashSet<int>();
            for (int i = 0; i < members.Count; i++)
            {
                var member = members[i];
                int seed = seedsOverride is not null
                    ? seedsOverride[i]
                    : member.Seed ?? fallbackSeed - i;
                if (!usedSeeds.Add(seed))
                {
                    throw new InvalidOperationException(
                        $"Duplicate member seed {seed} in full-history retrain plan.");
                }

                float temperature = temperaturesOverride is not null
                    ? temperaturesOverride[i]
                    : member.Temperature > 0f && float.IsFinite(member.Temperature)
                        ? member.Temperature
                        : members.Count == 1 && fallbackTemperature > 0f && float.IsFinite(fallbackTemperature)
                            ? fallbackTemperature
                            : 1f;
                if (temperature <= 0f || !float.IsFinite(temperature))
                {
                    temperature = 1f;
                }

                plan.Add(new FullHistoryMemberPlan(seed, temperature, epochs));
            }

            return plan;
        }

        private static MLParameter BuildMemberParameter(
            MLParameter source,
            TrainingOptions training,
            int seed,
            int epochs,
            DateTime startDate)
        {
            return new MLParameter
            {
                RunDate = DateTime.UtcNow,
                EarliestTrainingDate = startDate,
                Units = MLParameterValidator.EnsureUnits(source.Units, 128),
                Dropout = MLParameterValidator.EnsureDropout(source.Dropout, 0.15),
                Layers = MLParameterValidator.EnsureLayers(source.Layers, 2),
                LearningRate = MLParameterValidator.EnsureLearningRate(source.LearningRate, 0.0007),
                Epochs = epochs,
                BatchSize = MLParameterValidator.EnsurePositive(source.BatchSize, 500),
                Folds = 1,
                Fold = null,
                Objective = "RaceSoftmax",
                Seed = seed,
                BestEpoch = epochs - 1,
                MarketOffsetMode = source.MarketOffsetMode ?? training.MarketOffsetMode,
                MarketBlind = source.MarketBlind ?? training.MarketBlind,
                BlendModelWeight = source.BlendModelWeight ?? 1d,
                BlendMarketWeight = source.BlendMarketWeight ?? 0d,
                NormalizationMode = "PerRaceSoftmax",
                FeatureBlocks = source.FeatureBlocks,
                RaceBatchSize = source.RaceBatchSize ?? Math.Max(1, training.RaceBatchSize),
                WinRateAlpha = source.WinRateAlpha ?? training.WinRateAlpha,
                WinRateBeta = source.WinRateBeta ?? training.WinRateBeta
            };
        }

        private static TrainedModel BuildArtifactModel(
            TrainedModel sourceModel,
            IReadOnlyList<TrainedModel> members)
        {
            var first = members[0];
            if (members.Count == 1)
            {
                var single = members[0];
                single.ProbabilityExponent = sourceModel.ProbabilityExponent;
                single.FieldCalibration = CloneFieldCalibration(sourceModel.FieldCalibration);
                single.MarketProbabilityCalibration =
                    CloneMarketProbabilityCalibration(sourceModel.MarketProbabilityCalibration);
                single.Seed = first.Seed;
                single.FeatureSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(single.Metadata);
                return single;
            }

            var sourceCombination = string.Equals(
                sourceModel.EnsembleCombination,
                TrainedModel.GeometricEnsembleCombination,
                StringComparison.OrdinalIgnoreCase)
                ? TrainedModel.GeometricEnsembleCombination
                : TrainedModel.ArithmeticEnsembleCombination;
            var ensemble = new TrainedModel
            {
                HiddenLayers = new List<LayerWeights>(),
                OutputLayer = new LayerWeights(),
                Temperature = 1f,
                Objective = "RaceSoftmax",
                AuxiliaryWinLossWeight = first.AuxiliaryWinLossWeight,
                AuxiliaryFinishLossWeight = first.AuxiliaryFinishLossWeight,
                AuxiliaryPlaceLossWeight = first.AuxiliaryPlaceLossWeight,
                PairwiseLossWeight = first.PairwiseLossWeight,
                MarketOffsetScale = first.MarketOffsetScale,
                MarketOffsetMode = first.MarketOffsetMode,
                MarketBlind = false,
                BlendModelWeight = 1f,
                BlendMarketWeight = 0f,
                NormalizationMode = first.NormalizationMode,
                ProbabilityExponent = sourceModel.ProbabilityExponent,
                FieldCalibration = CloneFieldCalibration(sourceModel.FieldCalibration),
                MarketProbabilityCalibration =
                    CloneMarketProbabilityCalibration(sourceModel.MarketProbabilityCalibration),
                Metadata = first.Metadata,
                Normalization = first.Normalization,
                Members = members.ToList(),
                EnsembleCombination = sourceCombination,
                TrainedUtc = DateTime.UtcNow
            };
            ensemble.FeatureSchemaHash = ModelArtifactStore.ComputeFeatureSchemaHash(ensemble.Metadata);
            return ensemble;
        }

        private static List<FieldCalibrationBucket> CloneFieldCalibration(
            IReadOnlyList<FieldCalibrationBucket>? buckets)
        {
            if (buckets is null || buckets.Count == 0)
            {
                return new List<FieldCalibrationBucket>();
            }

            return buckets
                .Select(bucket => new FieldCalibrationBucket
                {
                    MaxFieldSize = bucket.MaxFieldSize,
                    Intercept = bucket.Intercept,
                    Slope = bucket.Slope
                })
                .ToList();
        }

        private static List<MarketProbabilityCalibrationBucket> CloneMarketProbabilityCalibration(
            IReadOnlyList<MarketProbabilityCalibrationBucket>? buckets)
        {
            if (buckets is null || buckets.Count == 0)
            {
                return new List<MarketProbabilityCalibrationBucket>();
            }

            return buckets
                .Select(bucket => new MarketProbabilityCalibrationBucket
                {
                    MaxMarketProbability = bucket.MaxMarketProbability,
                    Intercept = bucket.Intercept,
                    Slope = bucket.Slope
                })
                .ToList();
        }

        private static MLParameter CloneRow(MLParameter source)
        {
            var clone = new MLParameter();
            foreach (var property in typeof(MLParameter).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!property.CanWrite)
                {
                    continue;
                }

                property.SetValue(clone, property.GetValue(source));
            }

            return clone;
        }

        private static string FormatCombination(TrainedModel sourceModel)
        {
            if (!sourceModel.IsEnsemble)
            {
                return "single";
            }

            return string.Equals(
                sourceModel.EnsembleCombination,
                TrainedModel.GeometricEnsembleCombination,
                StringComparison.OrdinalIgnoreCase)
                ? TrainedModel.GeometricEnsembleCombination
                : TrainedModel.ArithmeticEnsembleCombination;
        }

        private static string NormalizeCombination(string? source, string? configured)
        {
            if (string.Equals(source, TrainedModel.GeometricEnsembleCombination, StringComparison.OrdinalIgnoreCase))
            {
                return TrainedModel.GeometricEnsembleCombination;
            }
            if (string.Equals(source, TrainedModel.ArithmeticEnsembleCombination, StringComparison.OrdinalIgnoreCase))
            {
                return TrainedModel.ArithmeticEnsembleCombination;
            }
            return string.Equals(configured, TrainedModel.GeometricEnsembleCombination, StringComparison.OrdinalIgnoreCase)
                ? TrainedModel.GeometricEnsembleCombination
                : TrainedModel.ArithmeticEnsembleCombination;
        }
    }
}
