using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HorseRacingML.Cli.Commands
{
    // Apply the market-probability-band Platt parameters from a calibration
    // report to an existing artifact. Writes and activates a new artifact so
    // live scoring applies the favourite/longshot calibration, then points the
    // MLParameters row at the calibrated bytes.
    internal sealed class ApplyMarketCalibrationCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--apply-market-calibration");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? ReadApplyArg(string[] arguments, string name) =>
                CliArguments.ReadOption(arguments, name);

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

            var marketParametersName = ReadApplyArg(args, "--parameters");
            if (string.IsNullOrWhiteSpace(marketParametersName))
            {
                marketParametersName = "MarketProbabilityBucketParameters";
            }

            var reportDocument = JsonDocument.Parse(File.ReadAllText(reportPath));
            if (!reportDocument.RootElement.TryGetProperty(
                    marketParametersName,
                    out var marketParameters) ||
                marketParameters.ValueKind != JsonValueKind.Array)
            {
                Console.WriteLine($"[calibration] report has no {marketParametersName}");
                Environment.ExitCode = 1;
                return 0;
            }

            var buckets = new List<MarketProbabilityCalibrationBucket>();
            foreach (var item in marketParameters.EnumerateArray())
            {
                string bucket = item.TryGetProperty("Bucket", out var bucketElement)
                    ? bucketElement.GetString() ?? string.Empty
                    : string.Empty;
                double intercept = item.TryGetProperty("Intercept", out var interceptElement)
                    ? interceptElement.GetDouble()
                    : 0d;
                double slope = item.TryGetProperty("Slope", out var slopeElement)
                    ? slopeElement.GetDouble()
                    : 1d;
                double maxMarketProbability = bucket switch
                {
                    "market-0" => 0.03,
                    "market-1" => 0.08,
                    "market-2" => 0.15,
                    "market-3" => 0.28,
                    "market-4" => 1.0,
                    _ => buckets.Count switch
                    {
                        0 => 0.03,
                        1 => 0.08,
                        2 => 0.15,
                        3 => 0.28,
                        _ => 1.0
                    }
                };
                buckets.Add(new MarketProbabilityCalibrationBucket
                {
                    MaxMarketProbability = maxMarketProbability,
                    Intercept = intercept,
                    Slope = slope
                });
            }

            if (buckets.Count == 0)
            {
                Console.WriteLine("[calibration] no market-band parameters found");
                Environment.ExitCode = 1;
                return 0;
            }

            var applyModel = JsonSerializer.Deserialize<TrainedModel>(File.ReadAllText(applyModelPath))
                ?? throw new InvalidOperationException("Could not deserialize the model artifact.");
            applyModel.MarketProbabilityCalibration = buckets
                .OrderBy(bucket => bucket.MaxMarketProbability)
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
                $"[calibration] applied {buckets.Count} market-probability buckets from {marketParametersName} to row {applyId}; " +
                $"active artifact {calibratedArtifact.FileName}");
            return 0;
        }
    }
}
