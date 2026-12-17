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
    // Fresh-seed calibration robustness check: train one new seed from a saved
    // parameter template on the template's train+dev window, then fit/confirm
    // calibration on the chronological test window. Nothing is persisted/activated.
    internal sealed class BenchmarkSeedCalibrationCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-seed-calibration");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadSeedCalibrationArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var seedCalibrationRepository = new RacingRepository(context.ConnectionString);
        int seedCalibrationId = int.TryParse(ReadSeedCalibrationArg(args, "--id"), out var parsedSeedCalibrationId)
            ? parsedSeedCalibrationId
            : seedCalibrationRepository.GetBestMLParameter()?.Id ?? 136;
        var seedCalibrationRow = seedCalibrationRepository.GetMLParameterById(seedCalibrationId)
            ?? throw new InvalidOperationException($"No MLParameters row with Id {seedCalibrationId} was found.");
        int seedCalibrationSeed = int.TryParse(ReadSeedCalibrationArg(args, "--seed"), out var parsedSeedCalibrationSeed)
            ? parsedSeedCalibrationSeed
            : 45;
        var seedCalibrationReport = CalibrationEvaluator.RunFreshSeed(
            context.Configuration,
            seedCalibrationRepository,
            seedCalibrationRow,
            seedCalibrationSeed,
            Console.WriteLine);
        var seedCalibrationOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var seedCalibrationOutputPath = seedCalibrationOutputIndex >= 0 && seedCalibrationOutputIndex + 1 < args.Length
            ? args[seedCalibrationOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"seed-calibration-{seedCalibrationId}-{seedCalibrationSeed}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(seedCalibrationOutputPath, seedCalibrationReport);
        Console.WriteLine($"[seed-cal] report written to {seedCalibrationOutputPath}");
        return 0;
        }
    }
}
