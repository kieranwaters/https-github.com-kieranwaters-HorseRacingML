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
    // Run the same chronological train/dev/test ensemble path as the TrainAI page,
    // but from a console command so a full training run can persist its rows and
    // active artifact without keeping a browser request open.
    internal sealed class TrainEnsembleCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--train-ensemble");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadTrainArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var overrides = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var trainMinimumDate = ReadTrainArg(args, "--minimum-race-date");
        if (!string.IsNullOrWhiteSpace(trainMinimumDate))
        {
            overrides["Training:MinimumRaceDate"] = trainMinimumDate;
            overrides["Training:MinimumMarketRaceDate"] = trainMinimumDate;
        }

        var trainFeatureBlocks = ReadTrainArg(args, "--feature-blocks");
        if (!string.IsNullOrWhiteSpace(trainFeatureBlocks))
        {
            overrides["Training:FeatureBlocks"] = trainFeatureBlocks;
        }

        var ensembleSizeValue = ReadTrainArg(args, "--ensemble-size");
        if (!string.IsNullOrWhiteSpace(ensembleSizeValue))
        {
            overrides["Training:EnsembleSize"] = ensembleSizeValue;
        }

        var seedCountValue = ReadTrainArg(args, "--seed-count");
        if (!string.IsNullOrWhiteSpace(seedCountValue))
        {
            overrides["Training:SeedCount"] = seedCountValue;
        }

        if (args.Any(arg => string.Equals(arg, "--no-blind", StringComparison.OrdinalIgnoreCase)))
        {
            overrides["Training:MarketBlindEnsembleMembers"] = "0";
        }

        if (args.Any(arg => string.Equals(arg, "--no-lightgbm", StringComparison.OrdinalIgnoreCase)))
        {
            overrides["Training:LightGbmEnsembleMember"] = "false";
        }

        if (args.Any(arg => string.Equals(arg, "--force", StringComparison.OrdinalIgnoreCase)))
        {
            overrides["Training:RequireMarketEdge"] = "false";
        }

        var recencyValue = ReadTrainArg(args, "--recency-half-life-days");
        if (!string.IsNullOrWhiteSpace(recencyValue))
        {
            overrides["Training:RecencyHalfLifeDays"] = recencyValue;
        }

        var closingDistillValue = ReadTrainArg(args, "--closing-price-distill-weight");
        if (!string.IsNullOrWhiteSpace(closingDistillValue))
        {
            overrides["Training:ClosingPriceDistillWeight"] = closingDistillValue;
        }

        if (args.Any(arg => string.Equals(arg, "--no-partial-anchor-completion", StringComparison.OrdinalIgnoreCase)))
        {
            overrides["Training:CompletePartialAnchorBook"] = "false";
        }

        var trainConfiguration = new ConfigurationBuilder()
            .AddConfiguration(context.Configuration)
            .AddInMemoryCollection(overrides)
            .Build();
        var trainRepository = new RacingRepository(context.ConnectionString);
        var template = trainRepository.GetBestMLParameter();
        var trainParameter = new MLParameter
        {
            RunDate = DateTime.UtcNow,
            Units = int.TryParse(ReadTrainArg(args, "--units"), out var units) ? units : template?.Units ?? 128,
            Layers = int.TryParse(ReadTrainArg(args, "--layers"), out var layers) ? layers : template?.Layers ?? 2,
            Dropout = double.TryParse(ReadTrainArg(args, "--dropout"), out var dropout) ? dropout : template?.Dropout ?? 0.15,
            LearningRate = double.TryParse(ReadTrainArg(args, "--learning-rate"), out var learningRate) ? learningRate : template?.LearningRate ?? 0.0007,
            Epochs = int.TryParse(ReadTrainArg(args, "--epochs"), out var epochs)
                ? epochs
                : Math.Max(10, template?.Epochs ?? 12),
            BatchSize = int.TryParse(ReadTrainArg(args, "--batch-size"), out var batchSize) ? batchSize : template?.BatchSize ?? 500,
            Folds = 1
            // Leave Objective, FeatureBlocks, Seed, RaceBatchSize and MarketBlind
            // null so the controller fills them from the current configuration.
        };

        var trainBatch = new MLParameterBatch
        {
            Parameters = new List<MLParameter> { trainParameter }
        };
        var trainService = new TrainingOrchestrationService(
            trainRepository,
            new HyperparameterTrainer(trainConfiguration),
            trainConfiguration,
            context.Services.GetRequiredService<ILogger<TrainingOrchestrationService>>(),
            context.Services.GetRequiredService<BettingSimulatorStore>());
        Console.WriteLine(
            $"[train-ensemble] start | minimum date {trainMinimumDate ?? "(config)"} | ensemble {trainConfigValue(trainConfiguration, "Training:EnsembleSize")} | seeds {trainConfigValue(trainConfiguration, "Training:SeedCount")} | blind {trainConfigValue(trainConfiguration, "Training:MarketBlindEnsembleMembers")}");
        await trainService.RunTrainAIAsync(trainBatch);
        Console.WriteLine("[train-ensemble] finished.");
        return 0;

        static string trainConfigValue(IConfiguration configuration, string key) =>
            configuration.GetValue<string>(key) ?? "(default)";
        }
    }
}
