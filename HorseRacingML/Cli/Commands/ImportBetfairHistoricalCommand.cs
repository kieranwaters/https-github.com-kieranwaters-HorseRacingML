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
    // Import Betfair Historical Data files (BASIC/ADVANCED/PRO). BASIC is free and
    // supplies BSP plus one-minute last-traded prices; ADVANCED/PRO also supply
    // traded volume and the available-to-back/lay ladder. The command reads
    // .tar.bz2/.bz2/.tar.gz archives and extracted .json files directly:
    //   --import-betfair-historical "C:\betfair\2024-01" [--dry-run]
    internal sealed class ImportBetfairHistoricalCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--import-betfair-historical");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        var pathIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--import-betfair-historical", StringComparison.OrdinalIgnoreCase));
        if (pathIndex < 0 || pathIndex + 1 >= args.Length)
        {
            Console.Error.WriteLine("Usage: --import-betfair-historical <file-or-directory> [--dry-run]");
            Environment.ExitCode = 2;
            return 0;
        }

        var importPath = args[pathIndex + 1];
        var dryRun = args.Any(arg => string.Equals(arg, "--dry-run", StringComparison.OrdinalIgnoreCase));
        var betfairRepository = new BetfairHistoricalRepository(context.ConnectionString);
        var importer = new BetfairHistoricalDataImporter(
            betfairRepository,
            Console.WriteLine,
            context.Configuration.GetValue<int?>("Training:MarketAnchorMinutes") ?? 5);
        var importSummary = importer.ImportPath(importPath, dryRun);
        Console.WriteLine(
            $"[betfair] {(dryRun ? "dry run" : "import")}: " +
            $"{importSummary.MarketsMatched}/{importSummary.MarketsRead} markets matched, " +
            $"{importSummary.RunnersMatched} runners, {importSummary.MarketsSkipped} skipped.");
        return 0;
        }
    }
}
