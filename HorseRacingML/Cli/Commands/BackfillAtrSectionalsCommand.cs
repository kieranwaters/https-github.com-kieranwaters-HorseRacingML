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
    // At The Races sectional gap fill. ATR carries the same TPD timing data as
    // the free RaceiQ archive but covers some British meetings that RaceiQ does
    // not. It needs an interactive Chrome session because of the site's
    // JavaScript client challenge, so this is a foreground backfill:
    //   dotnet run --project HorseRacingML -- --backfill-atr-sectionals
    //       [--from 2023-03-01] [--to yyyy-MM-dd] [--max-days 30] [--force]
    internal sealed class BackfillAtrSectionalsCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-atr-sectionals");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadAtTheRacesOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var atrRepository = new RacingTvRepository(context.ConnectionString);
        using var atrClient = new AtTheRacesClient(context.Configuration);
        var atrService = new AtTheRacesSectionalBackfillService(
            atrClient,
            atrRepository,
            context.Configuration);
        DateTime atrFrom = DateTime.TryParse(
            ReadAtTheRacesOption(args, "--from"),
            out var parsedAtrFrom)
            ? parsedAtrFrom.Date
            : atrService.DefaultFrom;
        DateTime atrTo = DateTime.TryParse(
            ReadAtTheRacesOption(args, "--to"),
            out var parsedAtrTo)
            ? parsedAtrTo.Date
            : DateTime.Today;
        int? atrMaxDays = int.TryParse(
            ReadAtTheRacesOption(args, "--max-days"),
            out var parsedAtrMaxDays) && parsedAtrMaxDays > 0
            ? parsedAtrMaxDays
            : (int?)null;
        bool atrForce = args.Any(
            arg => string.Equals(arg, "--force", StringComparison.OrdinalIgnoreCase));

        Console.WriteLine(
            "[atr] A Chrome window may open while the site's client challenge is solved.");
        var atrSummary = atrService.Backfill(
            atrFrom,
            atrTo,
            atrMaxDays,
            atrForce,
            Console.WriteLine);
        Console.WriteLine(
            $"[atr] {atrSummary.RowsInserted} rows inserted for {atrSummary.RacesWithSourceData} races; " +
            $"{atrSummary.RacesWithoutSourceData} gaps had no timed source data.");
        return 0;
        }
    }
}
