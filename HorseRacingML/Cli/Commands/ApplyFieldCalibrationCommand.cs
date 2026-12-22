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
    // Apply the field-bucket Platt parameters from a calibration report to an
    // existing artifact. Writes a new artifact, activates it and updates the
    // MLParameters row to point at the calibrated bytes.
    internal sealed class ApplyFieldCalibrationCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--apply-field-calibration");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadApplyArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var applyRepository = new RacingRepository(context.ConnectionString);
        int applyId = int.TryParse(ReadApplyArg(args, "--id"), out var parsedApplyId)
            ? parsedApplyId
            : applyRepository.GetBestMLParameter()?.Id ?? 85;
        var applyRow = applyRepository.GetMLParameterById(applyId);
        if (applyRow is null)
        {
            Console.WriteLine($"[calibration] could not find MLParameters row {applyId}");
            Environment.ExitCode = 1;
            return 0;
        }

        var applyModelDirectory = context.Configuration.GetValue<string>("Training:ModelDirectory");
        var applyModelPath = ModelArtifactStore.ResolveArtifactPath(
            applyModelDirectory,
            applyRow.ModelArtifact);
        var reportPath = ReadApplyArg(args, "--report")
            ?? Path.Combine(Path.GetTempPath(), $"calibration-{applyId}.json");
        if (!File.Exists(reportPath))
        {
            Console.WriteLine($"[calibration] report not found: {reportPath}");
            Environment.ExitCode = 1;
            return 0;
        }

        var fieldParametersName = ReadApplyArg(args, "--parameters");
        if (string.IsNullOrWhiteSpace(fieldParametersName))
        {
            fieldParametersName = "FieldBucketParameters";
        }

        var reportDocument = JsonDocument.Parse(File.ReadAllText(reportPath));
        if (!reportDocument.RootElement.TryGetProperty(fieldParametersName, out var fieldParameters) ||
            fieldParameters.ValueKind != JsonValueKind.Array)
        {
            Console.WriteLine($"[calibration] report has no {fieldParametersName}");
            Environment.ExitCode = 1;
            return 0;
        }

        var buckets = new List<FieldCalibrationBucket>();
        foreach (var item in fieldParameters.EnumerateArray())
        {
            string bucket = item.TryGetProperty("Bucket", out var bucketElement)
                ? bucketElement.GetString() ?? string.Empty
                : string.Empty;
            double intercept = item.TryGetProperty("Intercept", out var interceptElement)
                ? interceptElement.GetDouble()
                : 0;
            double slope = item.TryGetProperty("Slope", out var slopeElement)
                ? slopeElement.GetDouble()
                : 1;
            int maxFieldSize = bucket switch
            {
                "field-0" => 8,
                "field-1" => 12,
                "field-2" => int.MaxValue,
                _ => buckets.Count == 0 ? 8 : buckets.Count == 1 ? 12 : int.MaxValue
            };
            buckets.Add(new FieldCalibrationBucket
            {
                MaxFieldSize = maxFieldSize,
                Intercept = intercept,
                Slope = slope
            });
        }

        if (buckets.Count == 0)
        {
            Console.WriteLine("[calibration] no field-bucket parameters found");
            Environment.ExitCode = 1;
            return 0;
        }

        var applyModel = JsonSerializer.Deserialize<TrainedModel>(File.ReadAllText(applyModelPath))
            ?? throw new InvalidOperationException("Could not deserialize the model artifact.");
        applyModel.FieldCalibration = buckets
            .OrderBy(bucket => bucket.MaxFieldSize)
            .ToList();
        applyModel.TrainedUtc = DateTime.UtcNow;
        var calibratedArtifact = ModelArtifactStore.Save(
            applyModel,
            applyModelDirectory,
            activate: true);
        applyRepository.ActivateMLParameter(
            applyId,
            calibratedArtifact.FileName,
            calibratedArtifact.Sha256,
            calibratedArtifact.FeatureSchemaHash);
        Console.WriteLine(
            $"[calibration] applied {buckets.Count} field buckets from {fieldParametersName} to row {applyId}; " +
            $"active artifact {calibratedArtifact.FileName}");
        return 0;
        }
    }
}
