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
    // Dev-only sweep of Training:PairwiseLossWeight. The dataset is encoded once;
    // every weight/seed candidate shares the same train/dev split. No final/test
    // retraining and no artifact persistence.
    internal sealed class BenchmarkPairwiseCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-pairwise");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadSweepArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var pairwiseRepository = new RacingRepository(context.ConnectionString);
        int? pairwiseId = int.TryParse(ReadSweepArg(args, "--id"), out var parsedPairwiseId)
            ? parsedPairwiseId
            : null;
        var pairwiseTemplate = pairwiseId.HasValue
            ? pairwiseRepository.GetMLParameterById(pairwiseId.Value)
                ?? throw new InvalidOperationException(
                    $"No MLParameters row with Id {pairwiseId.Value} was found.")
            : pairwiseRepository.GetMLParameterById(85)
                ?? pairwiseRepository.GetBestMLParameter()
                ?? new MLParameter
                {
                    Units = 128,
                    Layers = 2,
                    Dropout = 0.15,
                    LearningRate = 0.0007,
                    Epochs = 10,
                    BatchSize = 500,
                    Folds = 1,
                    RaceBatchSize = 64,
                    Seed = 42
                };
        Console.WriteLine($"[pairwise] template MLParameters row {pairwiseTemplate.Id}");
        var pairwiseDevStart = pairwiseTemplate.DevStartDate ?? new DateTime(2024, 12, 13);
        var pairwiseDevEnd = pairwiseTemplate.DevEndDate ?? new DateTime(2025, 11, 29);
        bool smoothMaxSweep = args.Any(arg => string.Equals(arg, "--smooth-max", StringComparison.OrdinalIgnoreCase));
        double? smoothMaxScale = double.TryParse(
            ReadSweepArg(args, "--smooth-max-scale"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsedSmoothMaxScale)
                ? parsedSmoothMaxScale
                : null;
        var weightsText = ReadSweepArg(args, "--weights") ?? (smoothMaxSweep ? "0,0.005,0.01,0.02" : "0,0.02,0.05,0.1");
        var pairwiseWeights = weightsText
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => double.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        var seedsText = ReadSweepArg(args, "--seeds") ?? "42,43";
        var pairwiseSeeds = seedsText
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(int.Parse)
            .ToList();

        var pairwiseReport = PairwiseLossSweep.Run(
            context.Configuration,
            pairwiseRepository,
            pairwiseTemplate,
            pairwiseDevStart,
            pairwiseDevEnd,
            pairwiseWeights,
            pairwiseSeeds,
            Console.WriteLine,
            smoothMaxSweep,
            smoothMaxScale);
        var pairwiseOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var pairwiseOutputPath = pairwiseOutputIndex >= 0 && pairwiseOutputIndex + 1 < args.Length
            ? args[pairwiseOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"pairwise-sweep-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(pairwiseOutputPath, pairwiseReport);
        Console.WriteLine(
            $"[pairwise] best Brier weight {pairwiseReport.BestBrierWeight:0.00}, best log-loss weight {pairwiseReport.BestLogLossWeight:0.00}");
        Console.WriteLine($"[pairwise] report written to {pairwiseOutputPath}");
        return 0;
        }
    }
}
