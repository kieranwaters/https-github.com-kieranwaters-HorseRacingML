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
    // Optional LightGBM LambdaRank comparison on the same chronological split.
    // It is a benchmark only; it does not persist or activate an artifact.
    //   --benchmark-lightgbm --minimum-race-date 2017-01-01
    internal sealed class BenchmarkLightgbmCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-lightgbm");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        var lgbmMinimumDateIndex = Array.FindIndex(
            args,
            argument => string.Equals(argument, "--minimum-race-date", StringComparison.OrdinalIgnoreCase));
        if (lgbmMinimumDateIndex >= 0 && lgbmMinimumDateIndex + 1 < args.Length)
        {
            context.Configuration["Training:MinimumRaceDate"] = args[lgbmMinimumDateIndex + 1];
        }

        var lgbmMaxRacesIndex = Array.FindIndex(
            args,
            argument => string.Equals(argument, "--max-races", StringComparison.OrdinalIgnoreCase));
        if (lgbmMaxRacesIndex >= 0 && lgbmMaxRacesIndex + 1 < args.Length)
        {
            context.Configuration["Training:BenchmarkMaxRaces"] = args[lgbmMaxRacesIndex + 1];
        }

        var lgbmRepository = new RacingRepository(context.ConnectionString);
        var lgbmReference = lgbmRepository.GetBestMLParameter()
            ?? new MLParameter
            {
                Seed = 42,
                Units = 96,
                Layers = 2,
                LearningRate = 0.0007,
                Epochs = 10,
                BatchSize = 500,
                Folds = 1
            };
        var lgbmTrainer = new HyperparameterTrainer(context.Configuration);
        var lgbmReport = LightGbmRankingBenchmark.Run(
            context.Configuration,
            lgbmRepository,
            lgbmTrainer,
            lgbmReference,
            Console.WriteLine);

        var lgbmOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var lgbmOutputPath = lgbmOutputIndex >= 0 && lgbmOutputIndex + 1 < args.Length
            ? args[lgbmOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"lightgbm-benchmark-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(lgbmOutputPath, lgbmReport);
        Console.WriteLine($"[lightgbm] report written to {lgbmOutputPath}");
        return 0;
        }
    }
}
