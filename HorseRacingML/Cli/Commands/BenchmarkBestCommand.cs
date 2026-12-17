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
    // Controlled benchmark of the best saved hyperparameter combination. Run it
    // twice to isolate the new features:
    //   --benchmark-best --disable-pace-features
    //   --benchmark-best
    internal sealed class BenchmarkBestCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-best");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        if (args.Any(arg => string.Equals(arg, "--disable-pace-features", StringComparison.OrdinalIgnoreCase)))
        {
            context.Configuration["Training:EnablePaceFeatures"] = "false";
        }

        static string? ReadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var featureBlocksValue = ReadOption(args, "--feature-blocks");
        if (!string.IsNullOrWhiteSpace(featureBlocksValue))
        {
            context.Configuration["Training:FeatureBlocks"] = featureBlocksValue;
        }

        var minimumRaceDateValue = ReadOption(args, "--minimum-race-date");
        if (!string.IsNullOrWhiteSpace(minimumRaceDateValue))
        {
            context.Configuration["Training:MinimumRaceDate"] = minimumRaceDateValue;
        }

        var requirePreOffPriceValue = ReadOption(args, "--require-pre-off-price");
        if (!string.IsNullOrWhiteSpace(requirePreOffPriceValue))
        {
            context.Configuration["Training:RequirePreOffPrice"] = requirePreOffPriceValue;
        }

        var keepUnpricedRunnersValue = ReadOption(args, "--keep-unpriced-runners");
        if (!string.IsNullOrWhiteSpace(keepUnpricedRunnersValue))
        {
            context.Configuration["Training:KeepUnpricedRunners"] = keepUnpricedRunnersValue;
        }

        var benchmarkRepository = new RacingRepository(context.ConnectionString);
        var reference = benchmarkRepository.GetBestMLParameter()
            ?? throw new InvalidOperationException("No eligible saved ML parameter was found.");
        var benchmarkTrainer = new HyperparameterTrainer(context.Configuration);
        var report = PaceFeatureBenchmark.Run(
            context.Configuration,
            benchmarkRepository,
            benchmarkTrainer,
            reference,
            Console.WriteLine);

        var outputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var outputPath = outputIndex >= 0 && outputIndex + 1 < args.Length
            ? args[outputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"feature-benchmark-{FeatureBlockNames.Format(benchmarkTrainer.EnabledFeatureBlocks).Replace(',', '-')}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(outputPath, report);
        Console.WriteLine($"[benchmark] report written to {outputPath}");
        return 0;
        }
    }
}
