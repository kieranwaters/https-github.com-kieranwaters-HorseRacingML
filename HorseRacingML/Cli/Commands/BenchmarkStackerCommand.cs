using System;
using System.IO;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.ML;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Cli.Commands
{
    // Chronological out-of-fold stacker benchmark combining MLP, LightGBM,
    // no-vig market probability and pre-race context features.
    //   --benchmark-stacker [--id 173] [--folds 4] [--epochs 6] [--seed 42] [--output path]
    internal sealed class BenchmarkStackerCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-stacker");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? ReadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            var repository = new RacingRepository(context.ConnectionString);
            int templateId = int.TryParse(ReadOption(args, "--id"), out var parsedId)
                ? parsedId
                : repository.GetBestMLParameter()?.Id ?? 173;
            var template = repository.GetMLParameterById(templateId)
                ?? throw new InvalidOperationException($"No MLParameters row with Id {templateId} was found.");
            int folds = int.TryParse(ReadOption(args, "--folds"), out var parsedFolds)
                ? parsedFolds
                : 4;
            int? epochs = int.TryParse(ReadOption(args, "--epochs"), out var parsedEpochs) && parsedEpochs > 0
                ? parsedEpochs
                : (int?)null;
            int seed = int.TryParse(ReadOption(args, "--seed"), out var parsedSeed)
                ? parsedSeed
                : 42;
            var lgbIterationsText = ReadOption(args, "--iterations");
            if (int.TryParse(lgbIterationsText, out var lgbIterations) && lgbIterations > 0)
            {
                context.Configuration["Training:LightGbmIterations"] = lgbIterations.ToString();
            }
            var maxTrainRacesText = ReadOption(args, "--max-train-races");
            if (int.TryParse(maxTrainRacesText, out var maxTrainRaces) && maxTrainRaces > 0)
            {
                context.Configuration["Training:StackerMaxTrainRaces"] = maxTrainRaces.ToString();
            }
            var minDateText = ReadOption(args, "--min-date");
            if (DateTime.TryParse(minDateText, out var minDate))
            {
                context.Configuration["Training:StackerMinimumRaceDate"] = minDate.ToString("yyyy-MM-dd");
            }
            string outputPath = ReadOption(args, "--output") ?? Path.Combine(
                Path.GetTempPath(),
                $"stacker-{templateId}-{DateTime.Now:yyyyMMdd-HHmmss}.json");

            var trainer = new HyperparameterTrainer(context.Configuration);
            var report = OofStackerBenchmark.Run(
                context.Configuration,
                repository,
                trainer,
                template,
                folds,
                epochs,
                seed,
                Console.WriteLine);
            ReportWriter.WriteJson(outputPath, report);
            Console.WriteLine($"[stacker] report written to {outputPath}");
            return 0;
        }
    }
}
