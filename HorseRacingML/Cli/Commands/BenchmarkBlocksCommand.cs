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
    // One controlled ablation run per feature block. The history is loaded
    // once with every block enabled; each row trains on the same split with only
    // that block's columns added to the baseline feature set.
    //   --benchmark-blocks --minimum-race-date 2017-01-01 --require-pre-off-price true --keep-unpriced-runners false
    internal sealed class BenchmarkBlocksCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-blocks");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadBlockOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        context.Configuration["Training:FeatureBlocks"] = "all";

        var minimumRaceDateValue = ReadBlockOption(args, "--minimum-race-date");
        if (!string.IsNullOrWhiteSpace(minimumRaceDateValue))
        {
            context.Configuration["Training:MinimumRaceDate"] = minimumRaceDateValue;
        }

        var requirePreOffPriceValue = ReadBlockOption(args, "--require-pre-off-price");
        if (!string.IsNullOrWhiteSpace(requirePreOffPriceValue))
        {
            context.Configuration["Training:RequirePreOffPrice"] = requirePreOffPriceValue;
        }

        var keepUnpricedRunnersValue = ReadBlockOption(args, "--keep-unpriced-runners");
        if (!string.IsNullOrWhiteSpace(keepUnpricedRunnersValue))
        {
            context.Configuration["Training:KeepUnpricedRunners"] = keepUnpricedRunnersValue;
        }

        var blocksValue = ReadBlockOption(args, "--blocks");
        var onlyBlocks = string.IsNullOrWhiteSpace(blocksValue)
            ? null
            : blocksValue
                .Split(new[] { ',', ';', '|', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .ToList();

        var blockRepository = new RacingRepository(context.ConnectionString);
        var blockReference = blockRepository.GetBestMLParameter()
            ?? throw new InvalidOperationException("No eligible saved ML parameter was found.");
        var blockTrainer = new HyperparameterTrainer(context.Configuration);
        var blockReport = FeatureBlockBenchmark.Run(
            context.Configuration,
            blockRepository,
            blockTrainer,
            blockReference,
            Console.WriteLine,
            onlyBlocks);

        var blockOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var blockOutputPath = blockOutputIndex >= 0 && blockOutputIndex + 1 < args.Length
            ? args[blockOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"feature-block-benchmark-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(blockOutputPath, blockReport);
        Console.WriteLine($"[blocks] report written to {blockOutputPath}");
        return 0;
        }
    }
}
