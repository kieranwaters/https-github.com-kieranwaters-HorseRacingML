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
    // Two-stage multi-seed ensemble benchmark: dev Pareto gate, then frozen
    // ensemble evaluation on test. Uses the template artifact for its seed when
    // the schema matches; nothing is persisted or activated.
    internal sealed class BenchmarkMultiseedEnsembleCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-multiseed-ensemble");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadMultiSeedArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var multiSeedRepository = new RacingRepository(context.ConnectionString);
        int multiSeedId = int.TryParse(ReadMultiSeedArg(args, "--id"), out var parsedMultiSeedId)
            ? parsedMultiSeedId
            : multiSeedRepository.GetBestMLParameter()?.Id ?? 136;
        var multiSeedRow = multiSeedRepository.GetMLParameterById(multiSeedId)
            ?? throw new InvalidOperationException($"No MLParameters row with Id {multiSeedId} was found.");

        var multiSeedConfigsText = ReadMultiSeedArg(args, "--seed-configs")
            ?? $"{multiSeedRow.Seed ?? 42}:{Math.Max(1, multiSeedRow.Epochs)}:{multiSeedRow.DevTemperature ?? multiSeedRow.TestTemperature ?? 1.0}";
        var multiSeedConfigs = new List<MultiSeedEnsembleBenchmark.SeedConfig>();
        foreach (var entry in multiSeedConfigsText.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = entry.Split(':');
            if (parts.Length < 2 ||
                !int.TryParse(parts[0], out var seedValue) ||
                !int.TryParse(parts[1], out var epochsValue))
            {
                throw new InvalidOperationException($"Invalid --seed-configs entry '{entry}' (expected seed:epochs[:temperature]).");
            }

            double temperatureValue = 1.0;
            if (parts.Length >= 3)
            {
                temperatureValue = double.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
            }

            multiSeedConfigs.Add(new MultiSeedEnsembleBenchmark.SeedConfig
            {
                Seed = seedValue,
                Epochs = Math.Max(1, epochsValue),
                Temperature = temperatureValue
            });
        }

        var multiSeedReport = MultiSeedEnsembleBenchmark.Run(
            context.Configuration,
            multiSeedRepository,
            multiSeedRow,
            multiSeedConfigs,
            Console.WriteLine);
        var multiSeedOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var multiSeedOutputPath = multiSeedOutputIndex >= 0 && multiSeedOutputIndex + 1 < args.Length
            ? args[multiSeedOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"multiseed-ensemble-{multiSeedId}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(multiSeedOutputPath, multiSeedReport);
        Console.WriteLine($"[multi] report written to {multiSeedOutputPath}");
        return 0;
        }
    }
}
