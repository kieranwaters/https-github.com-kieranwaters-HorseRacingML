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
    // Dev-only A/B screen for MLP architecture/training changes. Use
    // --confirm <candidate> to train one selected candidate and touch test
    // once. Nothing is persisted or activated.
    internal sealed class BenchmarkModelArchitectureCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-model-architecture");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? Read(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            var repository = new RacingRepository(context.ConnectionString);
            var active = repository.GetActiveMLParameter();
            int templateId = int.TryParse(Read(args, "--id"), out var parsedId)
                ? parsedId
                : active?.Id ?? repository.GetBestMLParameter()?.Id ?? 0;
            var template = repository.GetMLParameterById(templateId)
                ?? throw new InvalidOperationException($"No MLParameters row with Id {templateId} was found.");
            int seed = int.TryParse(Read(args, "--seed"), out var parsedSeed) ? parsedSeed : 42;
            int? epochs = int.TryParse(Read(args, "--epochs"), out var parsedEpochs) && parsedEpochs > 0
                ? parsedEpochs
                : null;
            string? confirm = Read(args, "--confirm");
            List<string>? candidates = null;
            var candidateValue = Read(args, "--candidates");
            if (!string.IsNullOrWhiteSpace(candidateValue))
            {
                candidates = candidateValue
                    .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .ToList();
            }

            string output = Read(args, "--output")
                ?? Path.Combine(
                    Path.GetTempPath(),
                    $"model-architecture-{(string.IsNullOrWhiteSpace(confirm) ? "screen" : confirm)}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            var configuration = new ConfigurationBuilder()
                .AddConfiguration(context.Configuration)
                .Build();
            var report = ModelArchitectureBenchmark.Run(
                configuration,
                repository,
                template,
                epochs,
                confirm,
                candidates,
                seed,
                Console.WriteLine);
            ReportWriter.WriteJson(output, report);
            Console.WriteLine($"[arch] report written to {output}");
            return 0;
        }
    }
}
