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
    // Targeted hyperparameter sweep around the best saved parameter. The encoded
    // dataset is built once; every candidate is selected on dev and only the
    // winner is evaluated on test.
    //   --tune-pace --disable-pace-features --max-candidates 12
    //   --tune-pace --max-candidates 18
    internal sealed class TunePaceCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--tune-pace");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        if (args.Any(arg => string.Equals(arg, "--disable-pace-features", StringComparison.OrdinalIgnoreCase)))
        {
            context.Configuration["Training:EnablePaceFeatures"] = "false";
        }

        int? maxCandidates = null;
        var maxCandidatesIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--max-candidates", StringComparison.OrdinalIgnoreCase));
        if (maxCandidatesIndex >= 0 &&
            maxCandidatesIndex + 1 < args.Length &&
            int.TryParse(args[maxCandidatesIndex + 1], out var parsedMaxCandidates))
        {
            maxCandidates = parsedMaxCandidates;
        }

        int candidateOffset = 0;
        var candidateOffsetIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--candidate-offset", StringComparison.OrdinalIgnoreCase));
        if (candidateOffsetIndex >= 0 &&
            candidateOffsetIndex + 1 < args.Length &&
            int.TryParse(args[candidateOffsetIndex + 1], out var parsedOffset))
        {
            candidateOffset = Math.Max(0, parsedOffset);
        }

        var sweepRepository = new RacingRepository(context.ConnectionString);
        var reference = sweepRepository.GetBestMLParameter()
            ?? throw new InvalidOperationException("No eligible saved ML parameter was found.");
        var sweepTrainer = new HyperparameterTrainer(context.Configuration);
        var sweepReport = PaceHyperparameterSweep.Run(
            context.Configuration,
            sweepRepository,
            sweepTrainer,
            reference,
            maxCandidates,
            candidateOffset,
            Console.WriteLine);

        var outputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var outputPath = outputIndex >= 0 && outputIndex + 1 < args.Length
            ? args[outputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"pace-sweep-{(sweepTrainer.EnablePaceFeatures ? "on" : "off")}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(outputPath, sweepReport);
        Console.WriteLine($"[sweep] report written to {outputPath}");
        return 0;
        }
    }
}
