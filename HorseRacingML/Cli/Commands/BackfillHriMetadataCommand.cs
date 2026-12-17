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
    // Update-only HRI metadata backfill for years already present in the database.
    // Matches by date/course/off time and fills NULL ratings/weights/draw; also
    // refreshes pedigrees for 2003-2008 horses.
    //   --backfill-hri-metadata --from 2003-01-01 --to 2016-12-31
    //       [--max-days N] [--delay-ms 200] [--no-pedigrees]
    internal sealed class BackfillHriMetadataCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-hri-metadata");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadHriMetaOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var metaFrom = DateTime.TryParse(ReadHriMetaOption(args, "--from"), out var parsedMetaFrom)
            ? parsedMetaFrom.Date
            : new DateTime(2003, 1, 1);
        var metaTo = DateTime.TryParse(ReadHriMetaOption(args, "--to"), out var parsedMetaTo)
            ? parsedMetaTo.Date
            : new DateTime(2016, 12, 31);
        var metaMaxDaysValue = ReadHriMetaOption(args, "--max-days");
        int? metaMaxDays = int.TryParse(metaMaxDaysValue, out var parsedMetaMaxDays) && parsedMetaMaxDays > 0
            ? parsedMetaMaxDays
            : null;
        var metaDelayValue = ReadHriMetaOption(args, "--delay-ms");
        var metaDelay = int.TryParse(metaDelayValue, out var parsedMetaDelay)
            ? Math.Clamp(parsedMetaDelay, 0, 10000)
            : 200;
        var metaPedigrees = !args.Any(arg => string.Equals(arg, "--no-pedigrees", StringComparison.OrdinalIgnoreCase));

        using var hriMetaImporter = new HriResultsImporter(context.ConnectionString, Console.WriteLine, metaDelay);
        hriMetaImporter.BackfillMetadata(metaFrom, metaTo, metaPedigrees, metaMaxDays);
        return 0;
        }
    }
}
