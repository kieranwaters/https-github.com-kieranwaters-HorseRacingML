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
    // Dev-only feature-block ablation against the active schema. The dataset is
    // encoded once with all blocks; no test retraining and no artifact changes.
    // Dev-only regularisation/learning-rate screen. Loads the encoded dataset
    // once and trains every candidate on the same chronological train/dev split.
    internal sealed class SweepRegularizationDevCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--sweep-regularization-dev");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadRegArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var regRepository = new RacingRepository(context.ConnectionString);
        var regTemplate = int.TryParse(ReadRegArg(args, "--id"), out var regId)
            ? regRepository.GetMLParameterById(regId)
                ?? throw new InvalidOperationException($"No MLParameters row with Id {regId} was found.")
            : regRepository.GetBestMLParameter()
                ?? throw new InvalidOperationException("No eligible saved ML parameter was found.");
        var regReport = TrainingHyperparameterDevSweep.Run(
            context.Configuration,
            regRepository,
            regTemplate,
            Console.WriteLine);
        var regOutput = ReadRegArg(args, "--output")
            ?? Path.Combine(
                Path.GetTempPath(),
                $"regularization-dev-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        TrainingHyperparameterDevSweep.WriteJson(regOutput, regReport);
        Console.WriteLine($"[reg-sweep] report written to {regOutput}");
        return 0;
        }
    }
}
