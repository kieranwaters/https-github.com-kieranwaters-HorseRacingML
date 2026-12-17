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
    // BHA public racecard feed: timestamped racecard entries, official going /
    // GoingStick / rails / stalls / watering / distance changes, and non-runner
    // declarations. Content-hash deduped, so rerunning only records changed
    // versions and refreshes LastObservedUtc for unchanged cards.
    //   --sync-bha-racecards [--from yyyy-MM-dd] [--to yyyy-MM-dd] [--max-days N] [--upcoming-only]
    //   --bha-racecard-status
    internal sealed class SyncBhaRacecardsCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--sync-bha-racecards")
            || CliArguments.HasFlag(args, "--backfill-bha-racecards");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadBhaOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        DateTime bhaToday = DateTime.Today;
        DateTime? bhaFrom = DateTime.TryParse(ReadBhaOption(args, "--from"), out var parsedBhaFrom)
            ? parsedBhaFrom.Date
            : (DateTime?)null;
        DateTime? bhaTo = DateTime.TryParse(ReadBhaOption(args, "--to"), out var parsedBhaTo)
            ? parsedBhaTo.Date
            : (DateTime?)null;
        int? bhaMaxDays = int.TryParse(ReadBhaOption(args, "--max-days"), out var parsedBhaMaxDays) &&
                          parsedBhaMaxDays > 0
            ? parsedBhaMaxDays
            : (int?)null;
        bool bhaUpcomingOnly = args.Any(arg =>
            string.Equals(arg, "--upcoming-only", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "--skip-started", StringComparison.OrdinalIgnoreCase));
        bool bhaForce = args.Any(arg => string.Equals(arg, "--force", StringComparison.OrdinalIgnoreCase));
        bool bhaFixturesOnly = args.Any(arg => string.Equals(arg, "--fixtures-only", StringComparison.OrdinalIgnoreCase));

        DateTime bhaStart = bhaFrom ?? bhaTo ?? bhaToday;
        DateTime bhaEnd = bhaTo ?? bhaToday;
        using var bhaClient = new BhaRacecardClient(context.Configuration);
        var bhaRepository = new BhaRacecardRepository(context.ConnectionString);
        var bhaService = new BhaRacecardIngestionService(bhaClient, bhaRepository, context.Configuration);
        await bhaService.CaptureDateRangeAsync(
            bhaStart,
            bhaEnd,
            bhaMaxDays,
            bhaUpcomingOnly,
            Console.WriteLine,
            resumeCompleted: !bhaForce,
            fixturesOnly: bhaFixturesOnly);
        return 0;
        }
    }
}
