using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Data;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.DependencyInjection;

namespace HorseRacingML.Cli.Commands
{
    // Multi-bookmaker odds panel + Timeform ratings from Sporting Life
    // racecards for today's UK/Irish meetings.
    //   --sync-odds-panel [--windows 60,30,15,5] [--tolerance 3] [--all-upcoming]
    internal sealed class SyncOddsPanelCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--sync-odds-panel");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? ReadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            var windows = new List<int>();
            string? windowsText = ReadOption(args, "--windows");
            if (!string.IsNullOrWhiteSpace(windowsText))
            {
                foreach (var token in windowsText.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(token, out var value) && value > 0)
                    {
                        windows.Add(value);
                    }
                }
            }
            int tolerance = int.TryParse(ReadOption(args, "--tolerance"), out var parsedTolerance)
                ? Math.Clamp(parsedTolerance, 1, 30)
                : 3;
            bool allUpcoming = args.Any(arg =>
                string.Equals(arg, "--all-upcoming", StringComparison.OrdinalIgnoreCase)) ||
                windows.Count == 0;

            using var client = new SportingLifeRacecardClient(context.Configuration);
            var marketRepository = new MarketDataRepository(context.ConnectionString);
            var racecardRepository = new BhaRacecardRepository(context.ConnectionString);
            var service = new OddsPanelIngestionService(
                client,
                marketRepository,
                racecardRepository);
            await service.CaptureUpcomingAsync(
                windows,
                tolerance,
                nowUtcOverride: null,
                includeAllUpcoming: allUpcoming,
                log: Console.WriteLine);
            return 0;
        }
    }
}
