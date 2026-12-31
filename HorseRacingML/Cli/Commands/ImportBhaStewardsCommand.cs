using System;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Data;
using HorseRacingML.Scraping;

namespace HorseRacingML.Cli.Commands
{
    // Import BHA stewards' reports from the public read-only website feed.
    //   --import-bha-stewards [--from yyyy-MM-dd] [--to yyyy-MM-dd] [--max-days N]
    internal sealed class ImportBhaStewardsCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--import-bha-stewards");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            static string? ReadOption(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            DateTime to = DateTime.TryParse(ReadOption(args, "--to"), out var parsedTo)
                ? parsedTo.Date
                : DateTime.Today;
            DateTime from = DateTime.TryParse(ReadOption(args, "--from"), out var parsedFrom)
                ? parsedFrom.Date
                : to;
            int? maxDays = int.TryParse(ReadOption(args, "--max-days"), out var parsedMaxDays) &&
                           parsedMaxDays > 0
                ? parsedMaxDays
                : null;
            if (from > to)
            {
                (from, to) = (to, from);
            }

            int days = (to - from).Days + 1;
            if (maxDays.HasValue)
            {
                days = Math.Min(days, maxDays.Value);
            }

            var clientConfiguration = context.Configuration;
            if (int.TryParse(ReadOption(args, "--delay-ms"), out int parsedDelay) && parsedDelay > 0)
            {
                clientConfiguration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                    .AddConfiguration(context.Configuration)
                    .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?>
                    {
                        ["Bha:RequestDelayMs"] = Math.Clamp(parsedDelay, 200, 10_000).ToString()
                    })
                    .Build();
            }

            using var client = new BhaRacecardClient(clientConfiguration);
            var repository = new StewardReportRepository(context.ConnectionString);
            int totalReports = 0;
            int changed = 0;
            DateTime current = from;
            for (int offset = 0; offset < days; offset++)
            {
                DateTime date = current;
                IReadOnlyList<Models.BhaStewardReportInfo> reports;
                try
                {
                    reports = await client.GetStewardReportsAsync(date).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Console.WriteLine(
                        $"[stewards] {date:yyyy-MM-dd}: request failed ({ex.Message}); backing off 20s");
                    await Task.Delay(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
                    try
                    {
                        reports = await client.GetStewardReportsAsync(date).ConfigureAwait(false);
                    }
                    catch (Exception retryEx)
                    {
                        Console.WriteLine(
                            $"[stewards] {date:yyyy-MM-dd}: retry failed ({retryEx.Message}); stopping at {date:yyyy-MM-dd}");
                        break;
                    }
                }

                int touched = repository.SaveBatch(reports);
                totalReports += reports.Count;
                changed += touched;
                if (offset == 0 || offset == days - 1 || reports.Count > 0)
                {
                    Console.WriteLine(
                        $"[stewards] {date:yyyy-MM-dd}: {reports.Count} report(s), {touched} changed/inserted");
                }
                current = date.AddDays(1);
            }

            Console.WriteLine(
                $"[stewards] finished: {days} day(s), {totalReports} report(s), {changed} changed/inserted.");
            return 0;
        }
    }
}
