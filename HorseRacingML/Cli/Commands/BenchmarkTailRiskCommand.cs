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
    // Dev-fitted tail-risk treatments for a saved artifact: market-relative
    // residual caps and low-information shrinkage. No artifact is modified.
    //   --benchmark-tail-risk [--id 92] [--output <path>]
    internal sealed class BenchmarkTailRiskCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-tail-risk");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadTailArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var tailRepository = new RacingRepository(context.ConnectionString);
        int tailId = int.TryParse(ReadTailArg(args, "--id"), out var parsedTailId)
            ? parsedTailId
            : tailRepository.GetBestMLParameter()?.Id ?? 0;
        var tailRow = tailId > 0 ? tailRepository.GetMLParameterById(tailId) : null;
        if (tailRow is null || string.IsNullOrWhiteSpace(tailRow.ModelArtifact))
        {
            Console.WriteLine($"[tail] no artifact found for MLParameters row {tailId}");
            Environment.ExitCode = 1;
            return 0;
        }

        var tailModelDirectory = context.Configuration.GetValue<string>("Training:ModelDirectory");
        var tailModelPath = ModelArtifactStore.ResolveArtifactPath(
            tailModelDirectory,
            tailRow.ModelArtifact);
        if (!File.Exists(tailModelPath))
        {
            Console.WriteLine($"[tail] artifact file not found: {tailModelPath}");
            Environment.ExitCode = 1;
            return 0;
        }

        var tailReport = TailRiskEvaluator.Run(
            context.Configuration,
            tailRepository,
            new HyperparameterTrainer(context.Configuration),
            tailRow,
            tailModelPath,
            Console.WriteLine);
        var tailOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var tailOutputPath = tailOutputIndex >= 0 && tailOutputIndex + 1 < args.Length
            ? args[tailOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"tail-risk-{tailId}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJsonReport(tailOutputPath, tailReport);
        Console.WriteLine($"[tail] report written to {tailOutputPath}");
        return 0;
        }
    }
}
