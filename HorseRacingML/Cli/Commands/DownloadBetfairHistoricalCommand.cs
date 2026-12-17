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
    // Download the free BASIC horse-racing archives from Betfair Historical Data
    // and import them in the same run. The downloader purchases only zero-cost
    // BASIC months, refuses any non-zero quote, and processes one month at a time.
    //   --download-betfair-historical --from 2015-04-01 --to 2026-11-30
    //       [--download-dir <dir>] [--keep-archives] [--no-import] [--filtered]
    // --filtered requests only WIN markets for GB/IE, which makes the archives
    // much smaller and faster to import.
    internal sealed class DownloadBetfairHistoricalCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--download-betfair-historical");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadBetfairDownloadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var downloadFrom = DateTime.TryParse(ReadBetfairDownloadOption(args, "--from"), out var parsedDownloadFrom)
            ? parsedDownloadFrom.Date
            : new DateTime(2015, 4, 1);
        var downloadTo = DateTime.TryParse(ReadBetfairDownloadOption(args, "--to"), out var parsedDownloadTo)
            ? parsedDownloadTo.Date
            : DateTime.Today;
        var downloadDirectory = ReadBetfairDownloadOption(args, "--download-dir");
        if (string.IsNullOrWhiteSpace(downloadDirectory))
        {
            downloadDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HorseRacingML",
                "betfair-historical");
        }

        var importDownloads = !args.Any(arg => string.Equals(arg, "--no-import", StringComparison.OrdinalIgnoreCase));
        var keepArchives = args.Any(arg => string.Equals(arg, "--keep-archives", StringComparison.OrdinalIgnoreCase));
        var filteredDownload = args.Any(arg => string.Equals(arg, "--filtered", StringComparison.OrdinalIgnoreCase));

        using var historicalDownloader = new BetfairHistoricalDownloader(
            context.Configuration,
            context.ConnectionString,
            downloadDirectory,
            Console.WriteLine);
        await historicalDownloader.RunAsync(downloadFrom, downloadTo, importDownloads, keepArchives, filteredDownload);
        return 0;
        }
    }
}
