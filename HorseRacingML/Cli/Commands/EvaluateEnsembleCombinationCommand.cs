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
    // Compare how the members of a persisted ensemble are combined: equal
    // geometric, equal arithmetic, dev-fitted weighted combinations, and each
    // member alone. No retraining and no artifact changes.
    internal sealed class EvaluateEnsembleCombinationCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--evaluate-ensemble-combination");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadCombinationArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var combinationRepository = new RacingRepository(context.ConnectionString);
        int combinationId = int.TryParse(ReadCombinationArg(args, "--id"), out var parsedCombinationId)
            ? parsedCombinationId
            : combinationRepository.GetBestMLParameter()?.Id ?? 85;
        var combinationRow = combinationRepository.GetMLParameterById(combinationId);
        if (combinationRow is null)
        {
            Console.WriteLine($"[combine] could not find MLParameters row {combinationId}");
            Environment.ExitCode = 1;
            return 0;
        }

        var combinationModelDirectory = context.Configuration.GetValue<string>("Training:ModelDirectory");
        var combinationModelPath = ModelArtifactStore.ResolveArtifactPath(
            combinationModelDirectory,
            combinationRow.ModelArtifact);
        var combinationReport = EnsembleCombinationEvaluator.Run(
            context.Configuration,
            combinationRepository,
            new HyperparameterTrainer(context.Configuration),
            combinationModelPath,
            combinationRow.DevStartDate ?? new DateTime(2024, 12, 13),
            combinationRow.DevEndDate ?? new DateTime(2025, 11, 29),
            combinationRow.TestStartDate ?? new DateTime(2025, 11, 30),
            combinationRow.TestEndDate ?? new DateTime(2026, 11, 21),
            Console.WriteLine);
        var combinationOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var combinationOutputPath = combinationOutputIndex >= 0 && combinationOutputIndex + 1 < args.Length
            ? args[combinationOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"ensemble-combination-{combinationId}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(combinationOutputPath, combinationReport);
        Console.WriteLine($"[combine] report written to {combinationOutputPath}");
        return 0;
        }
    }
}
