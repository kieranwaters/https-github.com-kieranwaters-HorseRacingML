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
    // Controlled dev-only epoch sweep: one training run, checkpoints at the
    // requested epochs, evaluated on the chronological dev split only.
    internal sealed class BenchmarkEpochSweepCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-epoch-sweep");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadEpochSweepArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var epochSweepRepository = new RacingRepository(context.ConnectionString);
        int epochSweepId = int.TryParse(ReadEpochSweepArg(args, "--id"), out var parsedEpochSweepId)
            ? parsedEpochSweepId
            : epochSweepRepository.GetBestMLParameter()?.Id ?? 136;
        var epochSweepRow = epochSweepRepository.GetMLParameterById(epochSweepId)
            ?? throw new InvalidOperationException($"No MLParameters row with Id {epochSweepId} was found.");
        int epochSweepSeed = int.TryParse(ReadEpochSweepArg(args, "--seed"), out var parsedEpochSweepSeed)
            ? parsedEpochSweepSeed
            : epochSweepRow.Seed ?? 44;
        var epochSweepEpochsText = ReadEpochSweepArg(args, "--epochs") ?? "3,5,8,10,15";
        var epochSweepEpochs = epochSweepEpochsText
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(value => int.Parse(value, System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        int? epochSweepUnits = int.TryParse(ReadEpochSweepArg(args, "--units"), out var parsedEpochSweepUnits)
            ? parsedEpochSweepUnits
            : null;
        int? epochSweepLayers = int.TryParse(ReadEpochSweepArg(args, "--layers"), out var parsedEpochSweepLayers)
            ? parsedEpochSweepLayers
            : null;
        double? epochSweepDropout = double.TryParse(
            ReadEpochSweepArg(args, "--dropout"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsedEpochSweepDropout)
                ? parsedEpochSweepDropout
                : null;
        double? epochSweepLearningRate = double.TryParse(
            ReadEpochSweepArg(args, "--learning-rate"),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsedEpochSweepLearningRate)
                ? parsedEpochSweepLearningRate
                : null;
        var epochSweepReport = EpochSweepBenchmark.Run(
            context.Configuration,
            epochSweepRepository,
            epochSweepRow,
            epochSweepSeed,
            epochSweepEpochs,
            Console.WriteLine,
            epochSweepUnits,
            epochSweepLayers,
            epochSweepDropout,
            epochSweepLearningRate);
        var epochSweepOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var epochSweepOutputPath = epochSweepOutputIndex >= 0 && epochSweepOutputIndex + 1 < args.Length
            ? args[epochSweepOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"epoch-sweep-{epochSweepId}-{epochSweepSeed}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(epochSweepOutputPath, epochSweepReport);
        Console.WriteLine($"[epoch-sweep] report written to {epochSweepOutputPath}");
        return 0;
        }
    }
}
