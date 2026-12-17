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
    // Snapshot coverage report for the BHA racecard / condition / identity tables:
    //   dotnet run --project HorseRacingML -- --bha-racecard-status
    internal sealed class BhaRacecardStatusCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--bha-racecard-status");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        var bhaStatusRepository = new BhaRacecardRepository(context.ConnectionString);
        var counts = bhaStatusRepository.GetCounts();
        Console.WriteLine(
            $"[bha] conditions={counts.ConditionSnapshots}, conditionHistory={counts.ConditionHistoryRows}, " +
            $"racecards={counts.RacecardSnapshots}, runners={counts.RunnerSnapshots}, " +
            $"nonRunners={counts.NonRunnerEvents}, identities={counts.HorseSourceIdentities} " +
            $"(linked={counts.LinkedHorseSourceIdentities}).");
        return 0;
        }
    }
}
