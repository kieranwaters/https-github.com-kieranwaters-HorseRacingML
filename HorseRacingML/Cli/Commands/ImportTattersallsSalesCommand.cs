using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Data;
using HorseRacingML.Scraping;

namespace HorseRacingML.Cli.Commands
{
    // Scrape public Tattersalls quickfind pages for a list of horse names and
    // store sale lots in dbo.AuctionSale.
    //   --import-tattersalls-sales --horses-file names.txt [--limit N] [--delay-ms 500]
    internal sealed class ImportTattersallsSalesCommand : ICliCommand
    {
        private const string BaseUrl = "https://secure.tattersalls.com";

        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--import-tattersalls-sales");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            static string? ReadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            string? file = ReadOption(args, "--horses-file");
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
            {
                Console.Error.WriteLine(
                    "[sales] --horses-file is required and must point to a newline-delimited horse-name file.");
                return 2;
            }

            int limit = int.TryParse(ReadOption(args, "--limit"), out int parsedLimit) && parsedLimit > 0
                ? parsedLimit
                : int.MaxValue;
            int delayMs = int.TryParse(ReadOption(args, "--delay-ms"), out int parsedDelay)
                ? Math.Clamp(parsedDelay, 200, 10_000)
                : 500;

            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in File.ReadLines(file))
            {
                string name = raw.Trim();
                if (name.Length > 0 && seen.Add(name))
                {
                    names.Add(name);
                    if (names.Count >= limit)
                    {
                        break;
                    }
                }
            }

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36");
            http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,*/*;q=0.8");
            var repository = new AuctionSaleRepository(context.ConnectionString);
            int totalLots = 0;
            int changed = 0;
            int matchedHorses = 0;
            foreach (string name in names)
            {
                string url = $"{BaseUrl}/4DCGI/Entry/Quickfind?criterion={Uri.EscapeDataString(name)}";
                try
                {
                    string html = await http.GetStringAsync(url).ConfigureAwait(false);
                    var lots = TattersallsSaleParser.ParseQuickfind(html, url);
                    if (lots.Count > 0)
                    {
                        matchedHorses++;
                        int touched = repository.SaveBatch(lots);
                        totalLots += lots.Count;
                        changed += touched;
                        Console.WriteLine($"[sales] {name}: {lots.Count} lot(s), {touched} changed/inserted");
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[sales] {name}: failed ({ex.Message})");
                }

                await Task.Delay(delayMs).ConfigureAwait(false);
            }

            Console.WriteLine(
                $"[sales] finished: {names.Count} horse name(s), {matchedHorses} with lots, " +
                $"{totalLots} lot(s), {changed} changed/inserted.");
            return 0;
        }
    }
}
