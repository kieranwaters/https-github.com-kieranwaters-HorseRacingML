using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Data;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Cli.Commands
{
    // Paired dev-only screen for a DeepFM-style factorization-machine cross
    // layer on the current RaceSoftmax MLP. Benchmark only: nothing is
    // persisted or activated.
    //   --benchmark-deepfm [--id 162] [--seed 42] [--epochs 10]
    //                      [--fm-dims 4,8] [--output path]
    internal sealed class BenchmarkDeepFmCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-deepfm");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            var repository = new RacingRepository(context.ConnectionString);
            int templateId = int.TryParse(CliArguments.ReadOption(args, "--id"), out var parsedId)
                ? parsedId
                : repository.GetBestMLParameter()?.Id ?? 162;
            var template = repository.GetMLParameterById(templateId)
                ?? throw new InvalidOperationException($"No MLParameters row with Id {templateId} was found.");
            int seed = int.TryParse(CliArguments.ReadOption(args, "--seed"), out var parsedSeed)
                ? parsedSeed
                : template.Seed ?? 42;
            int? epochs = int.TryParse(CliArguments.ReadOption(args, "--epochs"), out var parsedEpochs) &&
                          parsedEpochs > 0
                ? parsedEpochs
                : null;
            var dimsValue = CliArguments.ReadOption(args, "--fm-dims");
            List<DeepFmBenchmark.CandidateSpec>? candidates = null;
            if (!string.IsNullOrWhiteSpace(dimsValue))
            {
                candidates = dimsValue
                    .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(part => int.TryParse(part, out var dim) ? dim : 0)
                    .Where(dim => dim > 0)
                    .Select(dim => new DeepFmBenchmark.CandidateSpec
                    {
                        Name = $"CatFm{dim}",
                        FmDimension = dim,
                        FmCategoricalOnly = true,
                        FmL2WeightDecay = 0.05,
                        FmDropout = 0.2,
                        FmLearningRateScale = 0.1
                    })
                    .ToList();
            }
            var outputPath = CliArguments.ReadOption(args, "--output")
                ?? Path.Combine(
                    Path.GetTempPath(),
                    $"deepfm-{templateId}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            var report = DeepFmBenchmark.Run(
                context.Configuration,
                repository,
                template,
                seed,
                epochs,
                candidates,
                Console.WriteLine,
                current => ReportWriter.WriteJson(outputPath, current));
            ReportWriter.WriteJson(outputPath, report);
            Console.WriteLine($"[deepfm] report written to {outputPath}");
            return 0;
        }
    }
}
