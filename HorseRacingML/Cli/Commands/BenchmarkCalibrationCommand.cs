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
    // Deployable calibration comparison on one persisted ensemble: global Platt,
    // market-rank-bucket Platt and field-size-bucket Platt, all fitted on dev and
    // frozen for test.
    internal sealed class BenchmarkCalibrationCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-calibration");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadCalibrationArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var calibrationRepository = new RacingRepository(context.ConnectionString);
        int calibrationId = int.TryParse(ReadCalibrationArg(args, "--id"), out var parsedCalibrationId)
            ? parsedCalibrationId
            : calibrationRepository.GetBestMLParameter()?.Id ?? 85;
        var calibrationRow = calibrationRepository.GetMLParameterById(calibrationId);
        if (calibrationRow is null)
        {
            Console.WriteLine($"[calibration] could not find MLParameters row {calibrationId}");
            Environment.ExitCode = 1;
            return 0;
        }

        var calibrationModelDirectory = context.Configuration.GetValue<string>("Training:ModelDirectory");
        var calibrationModelPath = ModelArtifactStore.ResolveArtifactPath(
            calibrationModelDirectory,
            calibrationRow.ModelArtifact);
        var calibrationReport = CalibrationEvaluator.Run(
            context.Configuration,
            calibrationRepository,
            new HyperparameterTrainer(context.Configuration),
            calibrationModelPath,
            calibrationRow.DevStartDate ?? new DateTime(2024, 12, 13),
            calibrationRow.DevEndDate ?? new DateTime(2025, 11, 29),
            calibrationRow.TestStartDate ?? new DateTime(2025, 11, 30),
            calibrationRow.TestEndDate ?? new DateTime(2026, 11, 21),
            Console.WriteLine,
            trainedThrough: calibrationRow.TrainingEndDate);
        var calibrationOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var calibrationOutputPath = calibrationOutputIndex >= 0 && calibrationOutputIndex + 1 < args.Length
            ? args[calibrationOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"calibration-{calibrationId}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        ReportWriter.WriteJson(calibrationOutputPath, calibrationReport);
        Console.WriteLine($"[calibration] report written to {calibrationOutputPath}");
        return 0;
        }
    }
}
