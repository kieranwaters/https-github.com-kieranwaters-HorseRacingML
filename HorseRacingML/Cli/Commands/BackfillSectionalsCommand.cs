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
    // Racing TV backfills. Sectionals are free from March 2023 (GB) and January
    // 2024 (IRE). The breeding pass reads sire/dam/damsire from the public
    // racecards and is useful from the start of the racecard archive (2009+).
    // The racecard pass fills the winner's prize (not total purse), class and
    // draw for the pre-2017 archive; Racing TV does not expose official ratings.
    //   --backfill-sectionals [--from 2023-03-01] [--to 2026-12-31] [--max-days 30] [--force]
    //   --backfill-breeding   [--from 2009-01-01] [--to 2026-12-31] [--max-days 30] [--force]
    //   --backfill-racingtv-racecard [--from 2009-01-01] [--to 2016-12-31] [--max-days 30] [--force]
    internal sealed class BackfillSectionalsCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-sectionals")
            || CliArguments.HasFlag(args, "--backfill-breeding")
            || CliArguments.HasFlag(args, "--backfill-racingtv-racecard");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadRacingTvOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        bool includeSectionals = args.Any(
            arg => string.Equals(arg, "--backfill-sectionals", StringComparison.OrdinalIgnoreCase));
        bool includeBreeding = args.Any(
            arg => string.Equals(arg, "--backfill-breeding", StringComparison.OrdinalIgnoreCase));
        bool includeRacecardData = args.Any(
            arg => string.Equals(arg, "--backfill-racingtv-racecard", StringComparison.OrdinalIgnoreCase));
        DateTime defaultFrom = includeSectionals
            ? context.Configuration.GetValue<DateTime?>("RacingTv:SectionalBackfillFrom") ?? new DateTime(2023, 3, 1)
            : includeBreeding
                ? context.Configuration.GetValue<DateTime?>("RacingTv:BreedingBackfillFrom") ?? new DateTime(2009, 1, 1)
                : new DateTime(2009, 1, 1);
        DateTime defaultTo = includeRacecardData && !includeSectionals && !includeBreeding
            ? new DateTime(2016, 12, 31)
            : DateTime.Today;

        var fromValue = ReadRacingTvOption(args, "--from");
        var toValue = ReadRacingTvOption(args, "--to");
        var maxDaysValue = ReadRacingTvOption(args, "--max-days");
        bool force = args.Any(arg => string.Equals(arg, "--force", StringComparison.OrdinalIgnoreCase));
        DateTime fromDate = DateTime.TryParse(fromValue, out var parsedRacingTvFrom)
            ? parsedRacingTvFrom.Date
            : defaultFrom.Date;
        DateTime toDate = DateTime.TryParse(toValue, out var parsedRacingTvTo)
            ? parsedRacingTvTo.Date
            : defaultTo;
        int? maxDays = int.TryParse(maxDaysValue, out var parsedMaxDays) && parsedMaxDays > 0
            ? parsedMaxDays
            : (int?)null;

        using var racingTvClient = new RacingTvClient(context.Configuration);
        var racingTvRepository = new RacingTvRepository(context.ConnectionString);
        var racingTvBackfill = new RacingTvBackfillService(
            racingTvClient,
            racingTvRepository,
            context.Configuration);
        var racingTvSummary = await racingTvBackfill.BackfillAsync(
            fromDate,
            toDate,
            includeSectionals,
            includeBreeding,
            includeRacecardData,
            force,
            maxDays,
            Console.WriteLine);

        Console.WriteLine(
            $"[racingtv] {(includeSectionals ? "sectionals" : includeBreeding ? "breeding" : "racecard")}: " +
            $"{racingTvSummary.SectionalRowsUpserted} sectional rows, " +
            $"{racingTvSummary.PedigreeRowsUpserted} pedigree rows, " +
            $"{racingTvSummary.RacecardRacesUpdated} racecard rows, " +
            $"{racingTvSummary.DrawsUpdated} draws.");
        return 0;
        }
    }
}
