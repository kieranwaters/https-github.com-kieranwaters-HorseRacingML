using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Services;

namespace HorseRacingML.Cli.Commands
{
    // Live Betfair order-book/liquidity capture at T-60/30/15/5.
    //   --capture-betfair-books [--windows 60,30,15,5] [--tolerance 3]
    // Without --windows every upcoming market tab is captured.
    internal sealed class CaptureBetfairBooksCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--capture-betfair-books")
            || CliArguments.HasFlag(args, "--capture-betfair-book");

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
            bool allUpcoming = windows.Count == 0 ||
                args.Any(arg => string.Equals(arg, "--all-upcoming", StringComparison.OrdinalIgnoreCase));

            using var navigation = new Scraping.BetfairNavigationService(context.Configuration);
            var service = new BetfairBookCaptureService(navigation, context.Configuration);
            await service.CaptureAsync(
                windows,
                tolerance,
                includeAllUpcoming: allUpcoming,
                log: Console.WriteLine);
            return 0;
        }
    }
}
