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
    // One-off comparison of two saved models on the same chronological windows.
    // It fits blend weights on dev and reports the frozen blend on test; it does
    // not activate or modify an artifact.
    internal sealed class BlendEvaluateCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--blend-evaluate");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadBlendArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var blendRepository = new RacingRepository(context.ConnectionString);
        int newId = int.TryParse(ReadBlendArg(args, "--new-id"), out var parsedNewId)
            ? parsedNewId
            : blendRepository.GetBestMLParameter()?.Id ?? 0;
        int oldId = int.TryParse(ReadBlendArg(args, "--old-id"), out var parsedOldId)
            ? parsedOldId
            : 81;
        var newRow = newId > 0 ? blendRepository.GetMLParameterById(newId) : null;
        var oldRow = blendRepository.GetMLParameterById(oldId);
        if (newRow is null || oldRow is null)
        {
            Console.WriteLine($"[blend] could not find MLParameters rows new={newId}, old={oldId}");
            Environment.ExitCode = 1;
            return 0;
        }

        var modelDirectory = context.Configuration.GetValue<string>("Training:ModelDirectory");
        var newModelPath = ModelArtifactStore.ResolveArtifactPath(
            modelDirectory,
            newRow.ModelArtifact);
        var oldModelPath = ModelArtifactStore.ResolveArtifactPath(
            modelDirectory,
            oldRow.ModelArtifact);
        var blendDevStart = newRow.DevStartDate ?? new DateTime(2024, 12, 13);
        var blendDevEnd = newRow.DevEndDate ?? new DateTime(2025, 11, 29);
        var blendTestStart = newRow.TestStartDate ?? new DateTime(2025, 11, 30);
        var blendTestEnd = newRow.TestEndDate ?? new DateTime(2026, 11, 21);

        var blendReport = ModelBlendEvaluator.Run(
            context.Configuration,
            blendRepository,
            new HyperparameterTrainer(context.Configuration),
            newModelPath,
            oldModelPath,
            blendDevStart,
            blendDevEnd,
            blendTestStart,
            blendTestEnd,
            Console.WriteLine);

        var blendOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var blendOutputPath = blendOutputIndex >= 0 && blendOutputIndex + 1 < args.Length
            ? args[blendOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"blend-evaluation-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(blendOutputPath, blendReport);
        Console.WriteLine($"[blend] report written to {blendOutputPath}");
        return 0;
        }
    }
}
