using System;
using System.Linq;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Data;

namespace HorseRacingML.Cli.Commands
{
    // Import licensed external rating/speed-figure or tracking-data CSV
    // exports into the new snapshot tables. Idempotent by content hash.
    //   --import-external-ratings <csv> [--source Timeform|RacingPost|Topspeed]
    //   --import-tracking-data <csv> [--source TPD|Trakus]
    internal sealed class ImportExternalDataCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--import-external-ratings")
            || CliArguments.HasFlag(args, "--import-tracking-data");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? ReadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            string? ratingsPath = ReadOption(args, "--import-external-ratings");
            string? trackingPath = ReadOption(args, "--import-tracking-data");
            string? source = ReadOption(args, "--source");
            bool postRace = args.Any(arg => string.Equals(arg, "--post-race", StringComparison.OrdinalIgnoreCase));
            var repository = new MarketDataRepository(context.ConnectionString);
            var importer = new ExternalDataCsvImporter(repository);
            if (!string.IsNullOrWhiteSpace(ratingsPath))
            {
                importer.ImportRatings(
                    ratingsPath,
                    source ?? "ExternalRatings",
                    isPreRace: !postRace,
                    log: Console.WriteLine);
            }
            if (!string.IsNullOrWhiteSpace(trackingPath))
            {
                importer.ImportTracking(
                    trackingPath,
                    source ?? "ExternalTracking",
                    log: Console.WriteLine);
            }
            return 0;
        }
    }
}
