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
    // Fast, resumable results backfill using the JSON result pages. This is the
    // same importer the price-data pass uses, but it also inserts missing races and
    // runners, so it is the right command for filling recent days or a hole in the
    // history:
    //   --backfill-results --from 2026-11-19 --to 2026-11-25 --parallelism 8
    // Add --force to revisit dates that already look complete.
    internal sealed class BackfillResultsCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-results");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadResultsOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var fromValue = ReadResultsOption(args, "--from");
        var toValue = ReadResultsOption(args, "--to");
        var parallelismValue = ReadResultsOption(args, "--parallelism");
        var fromDate = DateTime.TryParse(fromValue, out var parsedFrom)
            ? parsedFrom.Date
            : DateTime.Today.AddDays(-30);
        var toDate = DateTime.TryParse(toValue, out var parsedTo)
            ? parsedTo.Date
            : DateTime.Today;
        int parallelism = int.TryParse(parallelismValue, out var parsedParallelism)
            ? Math.Clamp(parsedParallelism, 1, 32)
            : 8;
        bool force = args.Any(arg => string.Equals(arg, "--force", StringComparison.OrdinalIgnoreCase));

        var resultsRepository = new RacingRepository(context.ConnectionString);
        var resultsStatus = new ScrapingStatusService();
        var resultsScraper = new RaceResultsJsonScraper(resultsRepository, resultsStatus);
        resultsScraper.BackfillRange(fromDate, toDate, parallelism, force: force);
        return 0;
        }
    }
}
