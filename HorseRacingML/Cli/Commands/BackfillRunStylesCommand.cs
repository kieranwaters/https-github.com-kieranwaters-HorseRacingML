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
    // Operational entry point: dotnet run --project HorseRacingML -- --backfill-run-styles [--max-rows N]
    // The web app and the full schema bootstrap are not needed in this mode;
    // BackfillRunStyles creates only the narrow RunnerRunStyle table it needs.
    internal sealed class BackfillRunStylesCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-run-styles");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        int? maxRows = null;
        var maxRowsIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--max-rows", StringComparison.OrdinalIgnoreCase));
        if (maxRowsIndex >= 0 &&
            maxRowsIndex + 1 < args.Length &&
            int.TryParse(args[maxRowsIndex + 1], out var parsedMaxRows))
        {
            maxRows = parsedMaxRows;
        }

        var repository = new RacingRepository(context.ConnectionString);
        var classified = repository.BackfillRunStyles(maxRows: maxRows, log: Console.WriteLine);
        Console.WriteLine($"[run-style] classified {classified} rows.");
        return 0;
        }
    }
}
