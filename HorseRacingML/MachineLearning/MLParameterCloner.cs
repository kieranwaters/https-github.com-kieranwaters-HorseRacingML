using System;
using System.Collections.Generic;
using System.Reflection;
using HorseRacingML.Models;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Single implementation of MLParameter template cloning shared by the
    /// controller and the training orchestration service. Result-only fields are
    /// excluded; every other property is copied from the source row.
    /// </summary>
    internal static class MLParameterCloner
    {
    private static readonly HashSet<string> CloneExcludedFields = new(StringComparer.Ordinal)
    {
        nameof(MLParameter.Id),
        nameof(MLParameter.TrainAccuracy),
        nameof(MLParameter.ValidationAccuracy),
        nameof(MLParameter.ValidationLoss),
        nameof(MLParameter.TrainLoss),
        nameof(MLParameter.TrainBrier),
        nameof(MLParameter.ValidationBrier),
        nameof(MLParameter.BestEpoch),
        nameof(MLParameter.MarketOffsetScale),
        nameof(MLParameter.TrainingStartDate),
        nameof(MLParameter.TrainingEndDate),
        nameof(MLParameter.DevStartDate),
        nameof(MLParameter.DevEndDate),
        nameof(MLParameter.TestStartDate),
        nameof(MLParameter.TestEndDate),
        nameof(MLParameter.TrainingRaceCount),
        nameof(MLParameter.DevRaceCount),
        nameof(MLParameter.TestRaceCount),
        nameof(MLParameter.TrainingRowCount),
        nameof(MLParameter.DevRowCount),
        nameof(MLParameter.TestRowCount),
        nameof(MLParameter.DevAccuracy),
        nameof(MLParameter.DevLoss),
        nameof(MLParameter.DevBrier),
        nameof(MLParameter.DevRaceLogLoss),
        nameof(MLParameter.DevTop3Accuracy),
        nameof(MLParameter.DevMarketRaceLogLoss),
        nameof(MLParameter.DevMarketTop1Accuracy),
        nameof(MLParameter.DevMarketTop3Accuracy),
        nameof(MLParameter.DevTemperature),
        nameof(MLParameter.DevMarketLogLoss),
        nameof(MLParameter.DevMarketBrier),
        nameof(MLParameter.DevFairMarketLogLoss),
        nameof(MLParameter.DevFairMarketBrier),
        nameof(MLParameter.DevBlendLogLoss),
        nameof(MLParameter.DevBlendBrier),
        nameof(MLParameter.DevBlendRaceLogLoss),
        nameof(MLParameter.TestAccuracy),
        nameof(MLParameter.TestLoss),
        nameof(MLParameter.TestBrier),
        nameof(MLParameter.TestRaceLogLoss),
        nameof(MLParameter.TestTop3Accuracy),
        nameof(MLParameter.TestMarketRaceLogLoss),
        nameof(MLParameter.TestMarketTop1Accuracy),
        nameof(MLParameter.TestMarketTop3Accuracy),
        nameof(MLParameter.TestTemperature),
        nameof(MLParameter.TestMarketLogLoss),
        nameof(MLParameter.TestMarketBrier),
        nameof(MLParameter.TestFairMarketLogLoss),
        nameof(MLParameter.TestFairMarketBrier),
        nameof(MLParameter.TestBlendLogLoss),
        nameof(MLParameter.TestBlendBrier),
        nameof(MLParameter.TestBlendRaceLogLoss),
        nameof(MLParameter.SelectedOn),
        nameof(MLParameter.ModelArtifact),
        nameof(MLParameter.ModelHash),
        nameof(MLParameter.FeatureSchemaHash),
        nameof(MLParameter.EnsembleSize),
        nameof(MLParameter.IsActive),
        nameof(MLParameter.ExperimentKey),
        nameof(MLParameter.DroppedFeatures),
        nameof(MLParameter.FeatureKeyCount),
        nameof(MLParameter.FeatureCount),
    };

    internal static MLParameter CloneParameter(MLParameter source, int seed)
    {
        var clone = new MLParameter();
        foreach (var property in typeof(MLParameter).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanWrite || CloneExcludedFields.Contains(property.Name))
            {
                continue;
            }

            property.SetValue(clone, property.GetValue(source));
        }

        clone.Seed = seed;
        return clone;
    }

        internal static IReadOnlySet<string> CloneExcludedFieldNames => CloneExcludedFields;
    }
}
