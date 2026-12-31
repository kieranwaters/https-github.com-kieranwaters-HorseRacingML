using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Data;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Cli.Commands
{
    // Dev-only regularisation/learning-rate screen. Loads the encoded dataset
    // once and trains every candidate on the same chronological train/dev
    // split. Supports multiple seeds, candidate filtering, SWA diagnostics,
    // and incremental/resumable JSON output.
    internal sealed class SweepRegularizationDevCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--sweep-regularization-dev");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? ReadRegArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            var regRepository = new RacingRepository(context.ConnectionString);
            var regTemplate = int.TryParse(ReadRegArg(args, "--id"), out var regId)
                ? regRepository.GetMLParameterById(regId)
                    ?? throw new InvalidOperationException($"No MLParameters row with Id {regId} was found.")
                : regRepository.GetBestMLParameter()
                    ?? throw new InvalidOperationException("No eligible saved ML parameter was found.");

            List<int>? seeds = null;
            var seedsValue = ReadRegArg(args, "--seeds");
            if (!string.IsNullOrWhiteSpace(seedsValue))
            {
                seeds = seedsValue
                    .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(value =>
                    {
                        if (!int.TryParse(value, out var parsed) || parsed <= 0)
                        {
                            throw new InvalidOperationException(
                                $"Invalid --seeds entry '{value}' (expected positive integers).");
                        }

                        return parsed;
                    })
                    .Distinct()
                    .ToList();
            }

            List<string>? candidateFilter = null;
            var candidatesValue = ReadRegArg(args, "--candidates");
            if (!string.IsNullOrWhiteSpace(candidatesValue))
            {
                candidateFilter = candidatesValue
                    .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .ToList();
            }

            int swaEpochs = 0;
            var swaValue = ReadRegArg(args, "--swa-epochs");
            if (!string.IsNullOrWhiteSpace(swaValue) &&
                (!int.TryParse(swaValue, out swaEpochs) || swaEpochs < 0))
            {
                throw new InvalidOperationException("--swa-epochs must be a non-negative integer.");
            }

            bool resume = args.Any(arg => string.Equals(arg, "--resume", StringComparison.OrdinalIgnoreCase));
            var regOutput = ReadRegArg(args, "--output")
                ?? Path.Combine(
                    Path.GetTempPath(),
                    $"regularization-dev-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            TrainingHyperparameterDevSweep.Report? existingReport = null;
            if (resume && File.Exists(regOutput))
            {
                existingReport = JsonSerializer.Deserialize<TrainingHyperparameterDevSweep.Report>(
                    File.ReadAllText(regOutput),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                Console.WriteLine(
                    $"[reg-sweep] resuming from {regOutput} with " +
                    $"{existingReport?.Candidates.Count ?? 0} completed candidate run(s)");
            }

            var regReport = TrainingHyperparameterDevSweep.Run(
                context.Configuration,
                regRepository,
                regTemplate,
                Console.WriteLine,
                seeds,
                candidateFilter,
                swaEpochs,
                existingReport,
                progress =>
                {
                    TrainingHyperparameterDevSweep.WriteJson(regOutput, progress);
                    Console.WriteLine($"[reg-sweep] progress written to {regOutput}");
                });
            TrainingHyperparameterDevSweep.WriteJson(regOutput, regReport);
            Console.WriteLine($"[reg-sweep] report written to {regOutput}");
            return 0;
        }
    }
}
