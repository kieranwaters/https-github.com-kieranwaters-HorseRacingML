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
    // Closing-line value report: bet price versus the last recorded pre-off
    // RunnerFlow price. Needs the Betfair/Sporting Life snapshot history.
    internal sealed class ClvReportCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--clv-report");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        var clvRepository = new RacingRepository(context.ConnectionString);
        var clvRows = clvRepository.GetClvRows();
        if (clvRows.Count == 0)
        {
            Console.WriteLine("No placed bets with RunnerFlow snapshots yet.");
            return 0;
        }

        foreach (var row in clvRows)
        {
            Console.WriteLine(
                $"{row.PlacedUtc:yyyy-MM-dd HH:mm} {row.HorseName}: bet {row.BetOdds:F2}, " +
                $"close {row.ClosingOdds:F2}, CLV {(row.Clv.HasValue ? row.Clv.Value.ToString("P2") : "n/a")}");
        }

        var clvValues = clvRows.Where(row => row.Clv.HasValue).Select(row => row.Clv!.Value).ToList();
        if (clvValues.Count > 0)
        {
            Console.WriteLine($"Average CLV: {clvValues.Average():P2} over {clvValues.Count} bets.");
        }
        return 0;
        }
    }
}
