using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.Jobs;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Cli.Commands
{
    // Trains the best model-only hyperparameter combination with the configured
    // feature blocks, persists the artifact, and records a candidate MLParameters
    // row. Activation is opt-in so ROI/CLV can be checked first:
    //   --train-best [--feature-blocks Pace,MarketMovement,PriceData] [--activate]
    // Add --train-full to keep the dev/test report but retrain the persisted
    // artifact on every eligible race (including the newest data).
    internal sealed class TrainBestCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--train-best")
            || CliArguments.HasFlag(args, "--train-full");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
    var trainBestRequested = args.Any(arg => string.Equals(arg, "--train-best", StringComparison.OrdinalIgnoreCase));
    var trainFullRequested = args.Any(arg => string.Equals(arg, "--train-full", StringComparison.OrdinalIgnoreCase));
        bool trainOnAllData = trainFullRequested;
        static string? ReadTrainOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var trainFeatureBlocks = ReadTrainOption(args, "--feature-blocks");
        if (!string.IsNullOrWhiteSpace(trainFeatureBlocks))
        {
            context.Configuration["Training:FeatureBlocks"] = trainFeatureBlocks;
        }

        var trainMinimumRaceDate = ReadTrainOption(args, "--minimum-race-date");
        if (!string.IsNullOrWhiteSpace(trainMinimumRaceDate))
        {
            context.Configuration["Training:MinimumRaceDate"] = trainMinimumRaceDate;
        }

        var trainRequirePrice = ReadTrainOption(args, "--require-pre-off-price");
        if (!string.IsNullOrWhiteSpace(trainRequirePrice))
        {
            context.Configuration["Training:RequirePreOffPrice"] = trainRequirePrice;
        }

        var trainKeepUnpriced = ReadTrainOption(args, "--keep-unpriced-runners");
        if (!string.IsNullOrWhiteSpace(trainKeepUnpriced))
        {
            context.Configuration["Training:KeepUnpricedRunners"] = trainKeepUnpriced;
        }

        bool activateCandidate = args.Any(
            arg => string.Equals(arg, "--activate", StringComparison.OrdinalIgnoreCase));

        var candidateRepository = new RacingRepository(context.ConnectionString);
        var candidateReference = (trainOnAllData ? candidateRepository.GetActiveMLParameter() : null)
            ?? candidateRepository.GetBestMLParameter()
            ?? throw new InvalidOperationException("No eligible saved ML parameter was found.");
        var candidateTrainer = new HyperparameterTrainer(context.Configuration);
        var candidateReport = PaceFeatureBenchmark.Run(
            context.Configuration,
            candidateRepository,
            candidateTrainer,
            candidateReference,
            Console.WriteLine,
            persistWeights: true,
            activateModel: activateCandidate,
            trainOnAllData: trainOnAllData);

        var candidate = PaceFeatureBenchmark.Clone(
            candidateReference,
            candidateReference.Seed ?? 42);
        candidate.RunDate = DateTime.UtcNow;
        candidate.EarliestTrainingDate = candidateReport.TrainStartDate
            ?? context.Configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
            ?? new DateTime(2017, 1, 1);
        candidate.TrainingStartDate = candidateReport.TrainStartDate ?? candidate.EarliestTrainingDate;
        // The persisted weights are retrained on train+dev, so the end of the dev
        // window is the cutoff after which saved-model inference is safe.
        candidate.TrainingEndDate = candidateReport.TrainedOnAllData
            ? candidateReport.FullDataEndDate ?? candidateReport.TestEndDate
            : candidateReport.DevEndDate ?? candidateReport.TrainEndDate;
        candidate.DevStartDate = candidateReport.DevStartDate;
        candidate.DevEndDate = candidateReport.DevEndDate;
        candidate.TestStartDate = candidateReport.TestStartDate;
        candidate.TestEndDate = candidateReport.TestEndDate;
        candidate.Folds = 1;
        candidate.Fold = null;
        candidate.Objective = candidateReference.Objective ?? "RaceSoftmax";
        candidate.MarketOffsetMode = candidateReference.MarketOffsetMode
            ?? HyperparameterTrainer.NormalizeOffsetMode(
                context.Configuration.GetValue<string>("Training:MarketOffsetMode") ?? "LogProb");
        candidate.MarketBlind = candidateReference.MarketBlind
            ?? context.Configuration.GetValue<bool?>("Training:MarketBlind")
            ?? false;
        candidate.RaceBatchSize = candidateReference.RaceBatchSize
            ?? Math.Max(1, context.Configuration.GetValue<int?>("Training:RaceBatchSize") ?? 64);
        candidate.WinRateAlpha = candidateReference.WinRateAlpha
            ?? context.Configuration.GetValue<double?>("WinRateAlpha")
            ?? 1d;
        candidate.WinRateBeta = candidateReference.WinRateBeta
            ?? context.Configuration.GetValue<double?>("WinRateBeta")
            ?? 9d;
        candidate.NormalizationMode = "PerRaceSoftmax";
        candidate.FeatureBlocks = FeatureBlockNames.Format(candidateTrainer.EnabledFeatureBlocks);
        candidate.Epochs = candidateReport.BestEpoch.HasValue
            ? Math.Max(1, candidateReport.BestEpoch.Value + 1)
            : candidateReference.Epochs;
        candidate.BestEpoch = candidateReport.BestEpoch;
        candidate.BlendModelWeight = 1d;
        candidate.BlendMarketWeight = 0d;
        candidate.DevBrier = candidateReport.DevModelBrier;
        candidate.ValidationBrier = candidateReport.DevModelBrier;
        candidate.DevLoss = candidateReport.DevModelLogLoss;
        candidate.ValidationLoss = candidateReport.DevModelLogLoss;
        candidate.DevRaceLogLoss = candidateReport.DevRaceLogLoss;
        candidate.DevTop3Accuracy = candidateReport.DevTop3Accuracy;
        candidate.DevTemperature = candidateReport.Temperature;
        candidate.DevMarketBrier = candidateReport.DevMarketBrier;
        candidate.DevMarketLogLoss = candidateReport.DevMarketLogLoss;
        candidate.DevBlendBrier = candidateReport.DevBlendBrier;
        candidate.DevBlendLogLoss = candidateReport.DevBlendLogLoss;
        candidate.TestBrier = candidateReport.TestModelBrier;
        candidate.TestLoss = candidateReport.TestModelLogLoss;
        candidate.TestRaceLogLoss = candidateReport.TestRaceLogLoss;
        candidate.TestTop3Accuracy = candidateReport.TestTop3Accuracy;
        candidate.TestTemperature = candidateReport.Temperature;
        candidate.TestMarketBrier = candidateReport.TestMarketBrier;
        candidate.TestMarketLogLoss = candidateReport.TestMarketLogLoss;
        candidate.TestBlendBrier = candidateReport.TestBlendBrier;
        candidate.TestBlendLogLoss = candidateReport.TestBlendLogLoss;
        candidate.TrainingRaceCount = candidateReport.TrainedOnAllData
            ? candidateReport.FullDataRaceCount ?? (candidateReport.TrainRaces + candidateReport.DevRaces + candidateReport.TestRaces)
            : candidateReport.TrainRaces + candidateReport.DevRaces;
        candidate.DevRaceCount = candidateReport.DevRaces;
        candidate.TestRaceCount = candidateReport.TestRaces;
        candidate.TrainingRowCount = candidateReport.TrainedOnAllData
            ? candidateReport.FullDataRowCount ?? (candidateReport.TrainRows + candidateReport.DevRows + candidateReport.TestRows)
            : candidateReport.TrainRows + candidateReport.DevRows;
        candidate.DevRowCount = candidateReport.DevRows;
        candidate.TestRowCount = candidateReport.TestRows;
        candidate.SelectedOn = candidateReport.TrainedOnAllData ? "FullData" : "Test";
        if (candidateReport.FullDataMarketOffsetScale.HasValue)
        {
            candidate.MarketOffsetScale = candidateReport.FullDataMarketOffsetScale;
        }
        candidate.ModelArtifact = candidateReport.ModelArtifactFileName;
        candidate.ModelHash = candidateReport.ModelHash;
        candidate.FeatureSchemaHash = candidateReport.FeatureSchemaHash;
        candidate.IsActive = activateCandidate;

        var candidateId = candidateRepository.InsertMLParameter(candidate);
        if (activateCandidate)
        {
            candidateRepository.ActivateMLParameter(
                candidateId,
                candidate.ModelArtifact,
                candidate.ModelHash,
                candidate.FeatureSchemaHash);
        }

        Console.WriteLine(
            $"[train-best] candidate Id {candidateId} {(activateCandidate ? "activated" : "saved but not activated")}" +
            $"{(candidateReport.TrainedOnAllData ? $" (full-data retrain on {candidateReport.FullDataRaceCount} races)" : string.Empty)}: " +
            $"dev Brier {candidateReport.DevModelBrier:F6}, test Brier {candidateReport.TestModelBrier:F6}, " +
            $"artifact {candidateReport.ModelArtifactFileName ?? "n/a"}");
        return 0;
        }
    }
}
