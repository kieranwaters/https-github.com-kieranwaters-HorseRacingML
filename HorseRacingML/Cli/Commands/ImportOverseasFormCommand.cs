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
    // Import overseas past-performance CSV rows used as historical features for
    // horses running in the UK or Ireland. These rows never become training races.
    //   --import-overseas-form <file.csv> [--source NAME] [--dry-run] [--no-create-horses]
    internal sealed class ImportOverseasFormCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--import-overseas-form");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        var importIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--import-overseas-form", StringComparison.OrdinalIgnoreCase));
        string? importPath = importIndex >= 0 &&
                              importIndex + 1 < args.Length &&
                              !args[importIndex + 1].StartsWith("--", StringComparison.Ordinal)
            ? args[importIndex + 1]
            : null;
        if (string.IsNullOrWhiteSpace(importPath))
        {
            Console.Error.WriteLine(
                "Usage: --import-overseas-form <file.csv> [--source NAME] [--dry-run] [--no-create-horses]");
            Environment.ExitCode = 1;
            return 0;
        }

        try
        {
            var importer = new OverseasFormCsvImporter(context.ConnectionString, Console.WriteLine);
            var summary = importer.ImportFile(
                importPath,
                defaultSource: CliArguments.ReadOption(args, "--source"),
                dryRun: CliArguments.HasFlag(args, "--dry-run"),
                createMissingHorses: !CliArguments.HasFlag(args, "--no-create-horses"));
            if (summary.Failed > 0)
            {
                Environment.ExitCode = 1;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[overseas-form] import failed: {ex.Message}");
            Environment.ExitCode = 1;
        }

        return 0;
        }
    }
}
