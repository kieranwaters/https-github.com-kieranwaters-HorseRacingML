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
    // Irish results from the official HRI archive. This fills the 2000-2002 gap,
    // which is missing from the historical result source. The importer is
    // resumable by date and writes Source='HRI'.
    //   --import-hri --from 2000-01-01 --to 2002-12-31 [--max-days N] [--force]
    internal sealed class ImportHriCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--import-hri");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadHriOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var hriFrom = DateTime.TryParse(ReadHriOption(args, "--from"), out var parsedHriFrom)
            ? parsedHriFrom.Date
            : new DateTime(2000, 1, 1);
        var hriTo = DateTime.TryParse(ReadHriOption(args, "--to"), out var parsedHriTo)
            ? parsedHriTo.Date
            : new DateTime(2002, 12, 31);
        var hriMaxDaysValue = ReadHriOption(args, "--max-days");
        int? hriMaxDays = int.TryParse(hriMaxDaysValue, out var parsedHriMaxDays) && parsedHriMaxDays > 0
            ? parsedHriMaxDays
            : null;
        var hriDelayValue = ReadHriOption(args, "--delay-ms");
        var hriDelay = int.TryParse(hriDelayValue, out var parsedHriDelay)
            ? Math.Clamp(parsedHriDelay, 0, 10000)
            : 300;
        var hriForce = args.Any(arg => string.Equals(arg, "--force", StringComparison.OrdinalIgnoreCase));

        using var hriImporter = new HriResultsImporter(context.ConnectionString, Console.WriteLine, hriDelay);
        hriImporter.ImportRange(hriFrom, hriTo, hriMaxDays, hriForce);
        return 0;
        }
    }
}
