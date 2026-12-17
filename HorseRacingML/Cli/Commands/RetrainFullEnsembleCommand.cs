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
    // Refit an existing RaceSoftmax ensemble on the complete eligible history
    // through the latest race, reusing the source artifact's feature schema and
    // per-member seeds/temperatures. This is the deployment retrain for the live
    // Day Report after the source row's holdout evaluation is complete:
    //   --retrain-full-ensemble [--source-id 146] [--epochs 2]
    //       [--seeds 44,43,42] [--temperatures 1.02,1.00,0.97] [--no-activate]
    internal sealed class RetrainFullEnsembleCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--retrain-full-ensemble");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadRetrainArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var retrainOptions = new FullHistoryEnsembleRetrainOptions
        {
            Activate = !args.Any(arg => string.Equals(arg, "--no-activate", StringComparison.OrdinalIgnoreCase))
        };
        if (int.TryParse(ReadRetrainArg(args, "--source-id"), out var parsedSourceId))
        {
            retrainOptions.SourceParameterId = parsedSourceId;
        }
        if (DateTime.TryParse(ReadRetrainArg(args, "--minimum-race-date"), out var parsedRetrainFrom))
        {
            retrainOptions.MinimumRaceDate = parsedRetrainFrom.Date;
        }
        if (DateTime.TryParse(ReadRetrainArg(args, "--to"), out var parsedRetrainTo))
        {
            retrainOptions.MaximumRaceDate = parsedRetrainTo.Date;
        }
        if (int.TryParse(ReadRetrainArg(args, "--epochs"), out var parsedRetrainEpochs) &&
            parsedRetrainEpochs > 0)
        {
            retrainOptions.Epochs = parsedRetrainEpochs;
        }
        var retrainSeedsValue = ReadRetrainArg(args, "--seeds");
        if (!string.IsNullOrWhiteSpace(retrainSeedsValue))
        {
            retrainOptions.Seeds = retrainSeedsValue
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(int.Parse)
                .ToList();
        }
        var retrainTemperaturesValue = ReadRetrainArg(args, "--temperatures");
        if (!string.IsNullOrWhiteSpace(retrainTemperaturesValue))
        {
            retrainOptions.Temperatures = retrainTemperaturesValue
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(value => float.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
                .ToList();
        }

        var retrainRepository = new RacingRepository(context.ConnectionString);
        var retrainTrainer = new HyperparameterTrainer(context.Configuration);
        var retrainResult = FullHistoryEnsembleRetrainer.Run(
            retrainRepository,
            retrainTrainer,
            context.Configuration,
            retrainOptions,
            message => Console.WriteLine(message));
        Console.WriteLine(
            $"[full-retrain] finished: row {retrainResult.ParameterId}, artifact {retrainResult.ArtifactFileName}, " +
            $"members {retrainResult.MemberCount}, races {retrainResult.TrainingRaceCount}, " +
            $"through {retrainResult.TrainingEndDate:yyyy-MM-dd}, activated={retrainResult.Activated}");
        return 0;
        }
    }
}
