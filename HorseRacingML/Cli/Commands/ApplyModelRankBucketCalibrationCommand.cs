using System;
using System.Collections.Generic;
using System.Globalization;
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
    // Apply the model-rank-bucket Platt parameters from a calibration report
    // to an existing artifact. Runners are ranked by the model's own output
    // probability (1, 2, 3, 4-6, 7+). The model-rank buckets replace the
    // market-rank buckets by default so the two rank calibrations do not
    // compound; pass --keep-market-rank to stack them deliberately.
    internal sealed class ApplyModelRankBucketCalibrationCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--apply-model-rank-calibration");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? ReadApplyArg(string[] arguments, string name) =>
                CliArguments.ReadOption(arguments, name);

            static int MaxMarketRankForBucket(string bucket, int fallbackIndex)
            {
                int suffix = bucket.LastIndexOf('-');
                if (suffix >= 0 &&
                    suffix + 1 < bucket.Length &&
                    int.TryParse(bucket[(suffix + 1)..], out int index))
                {
                    return index switch
                    {
                        0 => 1,
                        1 => 2,
                        2 => 3,
                        3 => 6,
                        _ => int.MaxValue
                    };
                }

                return fallbackIndex switch
                {
                    0 => 1,
                    1 => 2,
                    2 => 3,
                    3 => 6,
                    _ => int.MaxValue
                };
            }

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

            var parametersName = ReadApplyArg(args, "--parameters");
            if (string.IsNullOrWhiteSpace(parametersName))
            {
                parametersName = "ModelRankBucketParameters";
            }

            double? exponentOverride = null;
            var exponentText = ReadApplyArg(args, "--exponent");
            if (!string.IsNullOrWhiteSpace(exponentText))
            {
                if (!double.TryParse(
                        exponentText,
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var parsedExponent) ||
                    parsedExponent <= 0.05d ||
                    parsedExponent >= 5d)
                {
                    Console.WriteLine($"[calibration] invalid --exponent value '{exponentText}'");
                    Environment.ExitCode = 1;
                    return 0;
                }

                exponentOverride = parsedExponent;
            }

            var reportDocument = JsonDocument.Parse(File.ReadAllText(reportPath));
            JsonElement rankParameters = default;
            string parametersDescription = parametersName;
            if (exponentOverride.HasValue)
            {
                if (!reportDocument.RootElement.TryGetProperty(
                        "ProbabilityExponents",
                        out var exponentCandidates) ||
                    exponentCandidates.ValueKind != JsonValueKind.Array)
                {
                    Console.WriteLine("[calibration] report has no ProbabilityExponents grid");
                    Environment.ExitCode = 1;
                    return 0;
                }

                JsonElement? matchedCandidate = null;
                foreach (var candidate in exponentCandidates.EnumerateArray())
                {
                    if (candidate.TryGetProperty("Exponent", out var exponentElement) &&
                        exponentElement.ValueKind == JsonValueKind.Number &&
                        Math.Abs(exponentElement.GetDouble() - exponentOverride.Value) < 1e-4d)
                    {
                        matchedCandidate = candidate;
                        break;
                    }
                }

                if (!matchedCandidate.HasValue ||
                    !matchedCandidate.Value.TryGetProperty(
                        "ModelRankBucketParameters",
                        out rankParameters) ||
                    rankParameters.ValueKind != JsonValueKind.Array)
                {
                    Console.WriteLine(
                        $"[calibration] report has no ModelRankBucketParameters for exponent {exponentOverride.Value:0.##}");
                    Environment.ExitCode = 1;
                    return 0;
                }

                parametersDescription =
                    $"ProbabilityExponents[{exponentOverride.Value.ToString("0.##", CultureInfo.InvariantCulture)}].ModelRankBucketParameters";
            }
            else if (!reportDocument.RootElement.TryGetProperty(
                         parametersName,
                         out rankParameters) ||
                     rankParameters.ValueKind != JsonValueKind.Array)
            {
                Console.WriteLine($"[calibration] report has no {parametersName}");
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
                buckets.Add(new RankBucketCalibrationBucket
                {
                    MaxMarketRank = MaxMarketRankForBucket(bucket, buckets.Count),
                    Intercept = intercept,
                    Slope = slope
                });
            }

            if (buckets.Count == 0)
            {
                Console.WriteLine("[calibration] no model-rank-bucket parameters found");
                Environment.ExitCode = 1;
                return 0;
            }

            bool keepMarketRank = CliArguments.HasFlag(args, "--keep-market-rank");
            var applyModel = JsonSerializer.Deserialize<TrainedModel>(File.ReadAllText(applyModelPath))
                ?? throw new InvalidOperationException("Could not deserialize the model artifact.");
            applyModel.ModelRankBucketCalibration = buckets
                .OrderBy(bucket => bucket.MaxMarketRank)
                .ToList();
            if (exponentOverride.HasValue)
            {
                applyModel.ProbabilityExponent = (float)exponentOverride.Value;
            }

            if (!keepMarketRank)
            {
                applyModel.RankBucketCalibration = new List<RankBucketCalibrationBucket>();
            }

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
                $"[calibration] applied {buckets.Count} model-rank buckets from {parametersDescription} to row {applyId}" +
                (exponentOverride.HasValue
                    ? $"; exponent set to {exponentOverride.Value.ToString("0.##", CultureInfo.InvariantCulture)}"
                    : string.Empty) +
                $"; market-rank buckets {(keepMarketRank ? "kept" : "cleared")}; active artifact {calibratedArtifact.FileName}");
            return 0;
        }
    }
}
