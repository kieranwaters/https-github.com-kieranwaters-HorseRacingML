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
    // Beaten-distance backfill: re-read the server-rendered Sporting Life result
    // page, where the finish distance is not present in the JSON payload. Only
    // existing (RaceId, HorseId) rows are updated; the columns are post-race and
    // are not model features.
    //   --backfill-distance-beaten --from 2017-01-01 --to 2026-11-25 --parallelism 8
    internal sealed class BackfillDistanceBeatenCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-distance-beaten");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadDistanceOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var fromValue = ReadDistanceOption(args, "--from");
        var toValue = ReadDistanceOption(args, "--to");
        var parallelismValue = ReadDistanceOption(args, "--parallelism");
        var fromDate = DateTime.TryParse(fromValue, out var parsedFrom)
            ? parsedFrom.Date
            : new DateTime(2017, 1, 1);
        var toDate = DateTime.TryParse(toValue, out var parsedTo)
            ? parsedTo.Date
            : DateTime.Today;
        int parallelism = int.TryParse(parallelismValue, out var parsedParallelism)
            ? Math.Clamp(parsedParallelism, 1, 32)
            : 8;

        var distanceRepository = new RacingRepository(context.ConnectionString);
        var distanceStatus = new ScrapingStatusService();
        var distanceScraper = new RaceResultsJsonScraper(distanceRepository, distanceStatus);
        distanceScraper.BackfillRange(
            fromDate,
            toDate,
            parallelism,
            force: true,
            distanceBeatenOnly: true);
        return 0;
        }
    }
}
