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

namespace HorseRacingML.Cli.Commands
{
    // Apply the market-rank-bucket Platt parameters from a calibration report
    // to an existing artifact. The rank buckets match CalibrationEvaluator:
    // rank 1, rank 2, rank 3, ranks 4-6 and ranks 7+. Writes and activates a
    // new artifact so live scoring uses the calibrated probabilities, then
    // points the MLParameters row at the calibrated bytes.
    internal sealed class ApplyRankBucketCalibrationCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--apply-rank-calibration");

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

            var rankParametersName = ReadApplyArg(args, "--parameters");
            if (string.IsNullOrWhiteSpace(rankParametersName))
            {
                rankParametersName = "RankBucketParameters";
            }

            var reportDocument = JsonDocument.Parse(File.ReadAllText(reportPath));
            if (!reportDocument.RootElement.TryGetProperty(
                    rankParametersName,
                    out var rankParameters) ||
                rankParameters.ValueKind != JsonValueKind.Array)
            {
                Console.WriteLine($"[calibration] report has no {rankParametersName}");
                Environment.ExitCode = 1;
                return 0;
            }

            var buckets = new List<RankBucketCalibrationBucket>();
            foreach (var item in rankParameters.EnumerateArray())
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
                int maxMarketRank = bucket switch
                {
                    "rank-0" => 1,
                    "rank-1" => 2,
                    "rank-2" => 3,
                    "rank-3" => 6,
                    "rank-4" => int.MaxValue,
                    _ => buckets.Count switch
                    {
                        0 => 1,
                        1 => 2,
                        2 => 3,
                        3 => 6,
                        _ => int.MaxValue
                    }
                };
                buckets.Add(new RankBucketCalibrationBucket
                {
                    MaxMarketRank = maxMarketRank,
                    Intercept = intercept,
                    Slope = slope
                });
            }

            if (buckets.Count == 0)
            {
                Console.WriteLine("[calibration] no rank-bucket parameters found");
                Environment.ExitCode = 1;
                return 0;
            }

            var applyModel = JsonSerializer.Deserialize<TrainedModel>(File.ReadAllText(applyModelPath))
                ?? throw new InvalidOperationException("Could not deserialize the model artifact.");
            applyModel.RankBucketCalibration = buckets
                .OrderBy(bucket => bucket.MaxMarketRank)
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
                $"[calibration] applied {buckets.Count} rank buckets from {rankParametersName} to row {applyId}; " +
                $"active artifact {calibratedArtifact.FileName}");
            return 0;
        }
    }
}
