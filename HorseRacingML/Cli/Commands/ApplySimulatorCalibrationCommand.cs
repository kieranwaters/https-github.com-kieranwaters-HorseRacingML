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
    // Re-price the cached simulator snapshot with the active model's field
    // calibration. This avoids reloading history or retraining a replica when the
    // only change is the post-combination calibration.
    internal sealed class ApplySimulatorCalibrationCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--apply-simulator-calibration");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadSimulatorCalibrationArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var simulatorCalibrationRepository = new RacingRepository(context.ConnectionString);
        int simulatorCalibrationId = int.TryParse(
            ReadSimulatorCalibrationArg(args, "--id"),
            out var parsedSimulatorCalibrationId)
            ? parsedSimulatorCalibrationId
            : simulatorCalibrationRepository.GetActiveMLParameter()?.Id ?? 92;
        var simulatorCalibrationRow = simulatorCalibrationRepository.GetMLParameterById(simulatorCalibrationId)
            ?? throw new InvalidOperationException($"MLParameters row {simulatorCalibrationId} was not found.");
        var simulatorCalibrationModelDirectory =
            context.Configuration.GetValue<string>("Training:ModelDirectory");
        var simulatorCalibrationModelPath = ModelArtifactStore.ResolveArtifactPath(
            simulatorCalibrationModelDirectory,
            simulatorCalibrationRow.ModelArtifact);
        if (!File.Exists(simulatorCalibrationModelPath))
        {
            throw new FileNotFoundException(
                "The active model artifact was not found.",
                simulatorCalibrationModelPath);
        }

        var simulatorCalibrationModel = JsonSerializer.Deserialize<TrainedModel>(
            File.ReadAllText(simulatorCalibrationModelPath))
            ?? throw new InvalidOperationException("Could not deserialize the active model artifact.");
        var simulatorCalibrationStore = new BettingSimulatorStore(context.Configuration);
        SimulatorCalibrationPatcher.Apply(
            simulatorCalibrationStore,
            simulatorCalibrationRow,
            simulatorCalibrationModel,
            Console.WriteLine);
        return 0;
        }
    }
}
