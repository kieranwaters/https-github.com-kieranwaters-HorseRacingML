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
    // Model + pre-off market constrained blend and test error analysis.
    internal sealed class BenchmarkMarketBlendCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-market-blend");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadMarketBlendArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var marketBlendRepository = new RacingRepository(context.ConnectionString);
        int marketBlendId = int.TryParse(ReadMarketBlendArg(args, "--id"), out var parsedMarketBlendId)
            ? parsedMarketBlendId
            : marketBlendRepository.GetBestMLParameter()?.Id ?? 137;
        var marketBlendRow = marketBlendRepository.GetMLParameterById(marketBlendId)
            ?? throw new InvalidOperationException($"No MLParameters row with Id {marketBlendId} was found.");
        var marketBlendDirectory = context.Configuration.GetValue<string>("Training:ModelDirectory");
        var marketBlendPath = ModelArtifactStore.ResolveArtifactPath(marketBlendDirectory, marketBlendRow.ModelArtifact);
        var marketBlendStart = marketBlendRow.TestStartDate ?? new DateTime(2025, 12, 3);
        var marketBlendEnd = marketBlendRow.TestEndDate ?? DateTime.Today;
        var marketBlendReport = CalibrationEvaluator.RunMarketBlendAndErrorAnalysis(
            context.Configuration,
            marketBlendRepository,
            new HyperparameterTrainer(context.Configuration),
            marketBlendRow,
            marketBlendPath,
            marketBlendStart,
            marketBlendEnd,
            Console.WriteLine);
        var marketBlendOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var marketBlendOutputPath = marketBlendOutputIndex >= 0 && marketBlendOutputIndex + 1 < args.Length
            ? args[marketBlendOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"market-blend-{marketBlendId}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(marketBlendOutputPath, marketBlendReport);
        Console.WriteLine($"[market-test] report written to {marketBlendOutputPath}");
        return 0;
        }
    }
}
