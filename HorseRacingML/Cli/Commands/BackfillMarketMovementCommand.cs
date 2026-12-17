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
    // Market-movement-only backfill: re-read the historical odds series from the
    // Sporting Life result JSON and fill OpeningFraction/TouchedHighFraction/
    // TouchedLowFraction without touching the result or price-data columns.
    //   --backfill-market-movement --from 2017-01-01 --to 2026-11-18 --parallelism 8
    internal sealed class BackfillMarketMovementCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-market-movement");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadMovementOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var fromValue = ReadMovementOption(args, "--from");
        var toValue = ReadMovementOption(args, "--to");
        var parallelismValue = ReadMovementOption(args, "--parallelism");
        var fromDate = DateTime.TryParse(fromValue, out var parsedFrom)
            ? parsedFrom.Date
            : new DateTime(2017, 1, 1);
        var toDate = DateTime.TryParse(toValue, out var parsedTo)
            ? parsedTo.Date
            : DateTime.Today;
        int parallelism = int.TryParse(parallelismValue, out var parsedParallelism)
            ? Math.Clamp(parsedParallelism, 1, 32)
            : 8;

        var movementRepository = new RacingRepository(context.ConnectionString);
        var movementStatus = new ScrapingStatusService();
        var movementScraper = new RaceResultsJsonScraper(movementRepository, movementStatus);
        movementScraper.BackfillRange(
            fromDate,
            toDate,
            parallelism,
            force: true,
            marketMovementOnly: true);
        return 0;
        }
    }
}
