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
    // Prepare a betting-simulator snapshot from the command line. The web page
    // uses the same service through the background worker; this branch makes a
    // 12-month run reproducible without keeping a browser request open.
    internal sealed class PrepareSimulatorCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--prepare-simulator");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadSimulatorArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        int simulatorMonths = int.TryParse(ReadSimulatorArg(args, "--months"), out var parsedMonths)
            ? parsedMonths
            : 12;
        DateTime? simulatorFrom = DateTime.TryParse(ReadSimulatorArg(args, "--from"), out var parsedFrom)
            ? parsedFrom
            : null;
        DateTime? simulatorTo = DateTime.TryParse(ReadSimulatorArg(args, "--to"), out var parsedTo)
            ? parsedTo
            : null;
        var simulatorRequest = new SimulatorRunRequest
        {
            Months = simulatorMonths,
            FromDate = simulatorFrom,
            ToDate = simulatorTo
        };

        using var simulatorScope = context.Services.CreateScope();
        var simulatorService = simulatorScope.ServiceProvider
            .GetRequiredService<SimulatorSnapshotService>();
        Console.WriteLine(
            $"[simulator] preparing snapshot | months {simulatorMonths} | " +
            $"from {simulatorFrom:yyyy-MM-dd} to {simulatorTo:yyyy-MM-dd}");
        var simulatorResult = await simulatorService.PrepareAndStoreAsync(
            simulatorRequest,
            (message, percent) => Console.WriteLine(
                $"[simulator]{(percent.HasValue ? $" {percent.Value,3}%" : string.Empty)} {message}"),
            CancellationToken.None);
        Console.WriteLine(
            simulatorResult.Success
                ? $"[simulator] snapshot ready: {simulatorResult.SnapshotKey}"
                : $"[simulator] failed: {simulatorResult.Error}");
        if (!simulatorResult.Success)
        {
            Environment.ExitCode = 1;
        }

        return 0;
        }
    }
}
