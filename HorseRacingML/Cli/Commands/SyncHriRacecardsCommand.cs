using System;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Data;
using HorseRacingML.Scraping;
using HorseRacingML.Services;

namespace HorseRacingML.Cli.Commands
{
    // Irish official racecards, going and IHRB ground reports.
    //   --sync-hri-racecards [--from yyyy-MM-dd] [--to yyyy-MM-dd] [--max-days N]
    //       [--upcoming-only] [--ground-reports-only]
    internal sealed class SyncHriRacecardsCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--sync-hri-racecards")
            || CliArguments.HasFlag(args, "--backfill-hri-racecards");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? ReadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            DateTime today = DateTime.Today;
            DateTime? from = DateTime.TryParse(ReadOption(args, "--from"), out var parsedFrom)
                ? parsedFrom.Date
                : (DateTime?)null;
            DateTime? to = DateTime.TryParse(ReadOption(args, "--to"), out var parsedTo)
                ? parsedTo.Date
                : (DateTime?)null;
            int? maxDays = int.TryParse(ReadOption(args, "--max-days"), out var parsedMaxDays) && parsedMaxDays > 0
                ? parsedMaxDays
                : (int?)null;
            bool upcomingOnly = args.Any(arg =>
                string.Equals(arg, "--upcoming-only", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--skip-started", StringComparison.OrdinalIgnoreCase));
            bool groundReportsOnly = args.Any(arg =>
                string.Equals(arg, "--ground-reports-only", StringComparison.OrdinalIgnoreCase));

            DateTime start = from ?? to ?? today;
            DateTime end = to ?? today;
            using var client = new HriRacecardClient(context.Configuration);
            var repository = new BhaRacecardRepository(context.ConnectionString);
            var service = new HriRacecardIngestionService(client, repository, context.Configuration);
            await service.CaptureDateRangeAsync(
                start,
                end,
                maxDays,
                skipStartedRaces: upcomingOnly,
                includeGroundReports: true,
                groundReportsOnly: groundReportsOnly,
                log: Console.WriteLine);
            return 0;
        }
    }
}
