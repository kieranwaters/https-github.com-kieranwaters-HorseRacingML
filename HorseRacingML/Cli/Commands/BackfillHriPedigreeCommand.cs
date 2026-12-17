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
    // Re-read the already imported HRI race pages and fill sire/dam/sex/colour in
    // HorsePedigree. Existing Racing TV values are preserved.
    //   --backfill-hri-pedigree [--max-races N] [--delay-ms 300]
    internal sealed class BackfillHriPedigreeCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--backfill-hri-pedigree");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadHriPedigreeOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var maxRacesValue = ReadHriPedigreeOption(args, "--max-races");
        int? maxRaces = int.TryParse(maxRacesValue, out var parsedMaxRaces) && parsedMaxRaces > 0
            ? parsedMaxRaces
            : null;
        var delayValue = ReadHriPedigreeOption(args, "--delay-ms");
        var delay = int.TryParse(delayValue, out var parsedDelay)
            ? Math.Clamp(parsedDelay, 0, 10000)
            : 300;

        using var hriPedigreeImporter = new HriResultsImporter(context.ConnectionString, Console.WriteLine, delay);
        hriPedigreeImporter.BackfillPedigrees(maxRaces);
        return 0;
        }
    }
}
