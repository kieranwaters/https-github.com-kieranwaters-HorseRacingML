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
    // Persist a completed FeatureBlockDevSweep report into MLParameters. Each
    // candidate/seed becomes one row, grouped by ExperimentKey, so the three seeds
    // of a baseline or ablation can be queried together.
    internal sealed class StoreFeatureBlockReportCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--store-feature-block-report");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadStoreArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var storeReportPath = ReadStoreArg(args, "--report");
        if (string.IsNullOrWhiteSpace(storeReportPath) || !File.Exists(storeReportPath))
        {
            Console.WriteLine($"[store] report not found: {storeReportPath}");
            Environment.ExitCode = 1;
            return 0;
        }

        var storeRepository = new RacingRepository(context.ConnectionString);
        var storeTemplateId = int.TryParse(ReadStoreArg(args, "--id"), out var parsedStoreId)
            ? parsedStoreId
            : 97;
        var storeTemplate = storeRepository.GetMLParameterById(storeTemplateId)
            ?? throw new InvalidOperationException(
                $"No MLParameters row with Id {storeTemplateId} was found.");

        var storeExperiment = Guid.TryParse(ReadStoreArg(args, "--experiment"), out var parsedExperiment)
            ? parsedExperiment
            : Guid.NewGuid();

        var storeReport = JsonSerializer.Deserialize<FeatureBlockDevSweep.Report>(
            File.ReadAllText(storeReportPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (storeReport is null || storeReport.Candidates.Count == 0)
        {
            Console.WriteLine($"[store] report has no candidates: {storeReportPath}");
            Environment.ExitCode = 1;
            return 0;
        }

        Console.WriteLine(
            $"[store] report {storeReportPath}: {storeReport.Candidates.Count} candidate(s), " +
            $"seeds [{string.Join(",", storeReport.Seeds)}], experiment {storeExperiment}");
        FeatureBlockReportStore.Store(
            storeRepository,
            storeTemplate,
            storeReport,
            storeExperiment,
            Console.WriteLine);
        Console.WriteLine($"[store] experiment key: {storeExperiment}");
        return 0;
        }
    }
}
