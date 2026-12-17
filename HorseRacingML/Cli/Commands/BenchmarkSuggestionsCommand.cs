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
    // Shared-dataset dev screen for ranking-loss variants (pairwise, smooth-max,
    // top-3 place auxiliary head) and candidate feature blocks.
    //   --benchmark-suggestions [--id 138] [--seed 42] [--epochs 10] [--output path]
    internal sealed class BenchmarkSuggestionsCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-suggestions");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadSuggestionArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var suggestionRepository = new RacingRepository(context.ConnectionString);
        int suggestionId = int.TryParse(ReadSuggestionArg(args, "--id"), out var parsedSuggestionId)
            ? parsedSuggestionId
            : suggestionRepository.GetBestMLParameter()?.Id ?? 138;
        var suggestionTemplate = suggestionRepository.GetMLParameterById(suggestionId)
            ?? throw new InvalidOperationException($"No MLParameters row with Id {suggestionId} was found.");
        int suggestionSeed = int.TryParse(ReadSuggestionArg(args, "--seed"), out var parsedSuggestionSeed)
            ? parsedSuggestionSeed
            : 42;
        int? suggestionEpochs = int.TryParse(ReadSuggestionArg(args, "--epochs"), out var parsedSuggestionEpochs) &&
                                parsedSuggestionEpochs > 0
            ? parsedSuggestionEpochs
            : null;
        var suggestionOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var suggestionOutputPath = suggestionOutputIndex >= 0 && suggestionOutputIndex + 1 < args.Length
            ? args[suggestionOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"suggestions-{suggestionId}-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        var suggestionCandidatesValue = ReadSuggestionArg(args, "--candidates");
        var suggestionCandidates = string.IsNullOrWhiteSpace(suggestionCandidatesValue)
            ? null
            : suggestionCandidatesValue
                .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .ToList();
        var suggestionReport = SuggestionBenchmark.Run(
            context.Configuration,
            suggestionRepository,
            suggestionTemplate,
            suggestionSeed,
            suggestionEpochs,
            Console.WriteLine,
            report => ReportWriter.WriteJson(suggestionOutputPath, report),
            suggestionCandidates);
        ReportWriter.WriteJson(suggestionOutputPath, suggestionReport);
        Console.WriteLine($"[suggestions] report written to {suggestionOutputPath}");
        return 0;
        }
    }
}
