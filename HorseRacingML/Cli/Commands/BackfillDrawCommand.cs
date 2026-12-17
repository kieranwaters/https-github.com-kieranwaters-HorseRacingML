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
    // Resumable price-data backfill: official rating, draw, headgear, medication
    // and the opening/touched price range from the Sporting Life result JSON.
    // Existing result rows are updated in place; results and rolling state are
    // not duplicated. Draw is included, so this also repairs the empty 2017+
    // draw column. Use --backfill-draw as a 2017-onward alias.
    //   --backfill-price-data --from 2024-01-01 --to 2026-11-18 --parallelism 8
    //   --backfill-draw --from 2017-01-01 --to 2026-11-25 --parallelism 8
    internal sealed class BackfillDrawCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-draw")
            || CliArguments.HasFlag(args, "--backfill-price-data");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
    var drawBackfillRequested = args.Any(arg => string.Equals(arg, "--backfill-draw", StringComparison.OrdinalIgnoreCase));
        static string? ReadPriceOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var fromValue = ReadPriceOption(args, "--from");
        var toValue = ReadPriceOption(args, "--to");
        var parallelismValue = ReadPriceOption(args, "--parallelism");
        var fromDate = DateTime.TryParse(fromValue, out var parsedFrom)
            ? parsedFrom.Date
            : drawBackfillRequested ? new DateTime(2017, 1, 1) : new DateTime(2024, 1, 1);
        var toDate = DateTime.TryParse(toValue, out var parsedTo)
            ? parsedTo.Date
            : DateTime.Today;
        int parallelism = int.TryParse(parallelismValue, out var parsedParallelism)
            ? Math.Clamp(parsedParallelism, 1, 32)
            : 8;

        var priceRepository = new RacingRepository(context.ConnectionString);
        var priceStatus = new ScrapingStatusService();
        var priceScraper = new RaceResultsJsonScraper(priceRepository, priceStatus);
        priceScraper.BackfillRange(
            fromDate,
            toDate,
            parallelism,
            force: true,
            priceDataOnly: true);
        return 0;
        }
    }
}
