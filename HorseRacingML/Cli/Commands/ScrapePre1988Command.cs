using System.Globalization;
using HorseRacingML.Cli;
using HorseRacingML.Data;
using HorseRacingML.Models;
using HorseRacingML.Scraping;

namespace HorseRacingML.Cli.Commands
{
    // Download public-domain pre-1988 OCR racing calendars/annuals from
    // Internet Archive and parse heuristic staging candidates. This command
    // never inserts into Race/RunnerResult/Horse and has no odds columns.
    //   --scrape-pre1988 [--from-year 1780] [--to-year 1987]
    //       [--max-items 200] [--delay-ms 1500] [--download-dir <dir>]
    //       [--query "<Internet Archive query>"] [--dry-run]
    //   --scrape-pre1988 --local-file <ocr.txt> [--identifier NAME]
    //       [--year 1824] [--dry-run]
    internal sealed class ScrapePre1988Command : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--scrape-pre1988");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            static string? ReadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            int fromYear = CliArguments.ReadInt(args, "--from-year") ?? 1780;
            int toYear = CliArguments.ReadInt(args, "--to-year") ?? 1987;
            if (fromYear < 1700 || toYear > 1987 || fromYear > toYear)
            {
                Console.Error.WriteLine(
                    "[pre1988] invalid year range; use 1700 <= --from-year <= --to-year <= 1987.");
                return 2;
            }

            int maxItems = CliArguments.ReadInt(args, "--max-items") ?? 200;
            if (maxItems <= 0)
            {
                maxItems = 200;
            }

            int delayMs = CliArguments.ReadInt(args, "--delay-ms") ?? 1500;
            delayMs = Math.Clamp(delayMs, 250, 60_000);

            bool dryRun = CliArguments.HasFlag(args, "--dry-run");
            string? localFile = ReadOption(args, "--local-file");
            string? queryOverride = ReadOption(args, "--query");
            string? identifierOverride = ReadOption(args, "--identifier");
            int? localYear = CliArguments.ReadInt(args, "--year");
            string downloadDirectory = ReadOption(args, "--download-dir")
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "HorseRacingML",
                    "pre-1988-ocr");

            var repository = new Pre1988OcrRepository(context.ConnectionString);

            if (!string.IsNullOrWhiteSpace(localFile))
            {
                return await ScrapeLocalFileAsync(
                    localFile,
                    identifierOverride,
                    localYear,
                    dryRun,
                    repository).ConfigureAwait(false);
            }

            Console.WriteLine(
                $"[pre1988] searching Internet Archive {fromYear}..{toYear}, max {maxItems} item(s), delay {delayMs} ms; dry-run={dryRun}");
            using var scraper = new Pre1988OcrArchiveScraper(Console.WriteLine);
            IReadOnlyList<Pre1988ArchiveSearchItem> items;
            try
            {
                items = await scraper.SearchAsync(
                    fromYear,
                    toYear,
                    maxItems,
                    queryOverride,
                    CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[pre1988] search failed: {ex.Message}");
                return 1;
            }

            Console.WriteLine($"[pre1988] found {items.Count} item(s).");
            int processed = 0;
            int parsed = 0;
            int skipped = 0;
            int failed = 0;
            int totalRaces = 0;
            int totalRunners = 0;

            foreach (var item in items)
            {
                processed++;
                try
                {
                    var (document, skipReason) = await scraper.DownloadAsync(
                        item,
                        downloadDirectory,
                        CancellationToken.None).ConfigureAwait(false);
                    if (document is null)
                    {
                        skipped++;
                        Console.WriteLine($"[pre1988] {item.Identifier}: skipped ({skipReason ?? "no OCR document"})");
                        continue;
                    }

                    var parseResult = Pre1988OcrParser.Parse(document.OcrText, document.SourceYear);
                    var saveResult = repository.Save(document, parseResult, dryRun);
                    parsed++;
                    totalRaces += parseResult.Races.Count;
                    totalRunners += parseResult.RunnerCount;
                    Console.WriteLine(
                        $"[pre1988] {document.Identifier} ({document.SourceYear?.ToString(CultureInfo.InvariantCulture) ?? "?"}): " +
                        $"{(dryRun ? "dry-run parsed" : "stored")} " +
                        $"{parseResult.Races.Count} race candidate(s), {parseResult.RunnerCount} runner candidate(s)");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.WriteLine($"[pre1988] {item.Identifier}: failed ({ex.Message})");
                }

                if (processed < items.Count && delayMs > 0)
                {
                    await Task.Delay(delayMs).ConfigureAwait(false);
                }
            }

            Console.WriteLine(
                $"[pre1988] finished: {processed} item(s), {parsed} parsed, " +
                $"{skipped} skipped, {failed} failed, {totalRaces} race candidate(s), {totalRunners} runner candidate(s).");
            if (dryRun)
            {
                Console.WriteLine("[pre1988] dry-run: no database rows were written.");
            }

            return failed > 0 && parsed == 0 ? 1 : 0;
        }

        private static async Task<int> ScrapeLocalFileAsync(
            string localFile,
            string? identifier,
            int? year,
            bool dryRun,
            Pre1988OcrRepository repository)
        {
            if (!File.Exists(localFile))
            {
                Console.Error.WriteLine($"[pre1988] local OCR file not found: {localFile}");
                return 2;
            }

            try
            {
                var document = await Pre1988OcrArchiveScraper.LoadLocalFileAsync(
                    localFile,
                    identifier,
                    year,
                    CancellationToken.None).ConfigureAwait(false);
                var parseResult = Pre1988OcrParser.Parse(document.OcrText, document.SourceYear);
                var saveResult = repository.Save(document, parseResult, dryRun);

                Console.WriteLine(
                    $"[pre1988] {document.Identifier}: scanned {parseResult.LinesScanned} line(s), " +
                    $"found {parseResult.Races.Count} race candidate(s), {parseResult.RunnerCount} runner candidate(s) " +
                    $"(provider={document.Provider}, sourceYear={document.SourceYear?.ToString(CultureInfo.InvariantCulture) ?? "?"})");
                foreach (var race in parseResult.Races.Take(5))
                {
                    string date = race.MeetingDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "unknown-date";
                    string title = race.RaceTitle ?? "(no title)";
                    if (title.Length > 120)
                    {
                        title = title[..120] + "...";
                    }

                    Console.WriteLine(
                        $"[pre1988]   sample race {race.Sequence}: {race.MeetingName ?? "unknown-meeting"} {date} | " +
                        $"{title} | runners={race.Runners.Count} confidence={race.Confidence}");
                }

                if (dryRun)
                {
                    Console.WriteLine("[pre1988] dry-run: no database rows were written.");
                }
                else
                {
                    Console.WriteLine(
                        $"[pre1988] stored source {saveResult.OcrSourceId}: {saveResult.RacesInserted} race candidate(s), " +
                        $"{saveResult.RunnersInserted} runner candidate(s).");
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[pre1988] local parse failed: {ex.Message}");
                return 1;
            }
        }
    }
}
