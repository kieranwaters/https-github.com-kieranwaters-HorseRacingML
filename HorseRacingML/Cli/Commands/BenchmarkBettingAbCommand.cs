using System;
using System.IO;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Cli.Commands
{
    // Betting/risk A/B benchmark over one cached simulator snapshot. Fits
    // uncertainty adjustments on tune only, reports them frozen on confirm,
    // and compares realistic execution assumptions. Report-only.
    internal sealed class BenchmarkBettingAbCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-betting-ab");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            static string? Read(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

            var configuration = new ConfigurationBuilder()
                .AddConfiguration(context.Configuration)
                .Build();
            var store = new BettingSimulatorStore(configuration);
            var snapshotKey = Read(args, "--snapshot");
            var snapshot = store.Get(snapshotKey)
                ?? store.Get()
                ?? throw new InvalidOperationException(
                    $"No simulator snapshot was found{(!string.IsNullOrWhiteSpace(snapshotKey) ? $" for key '{snapshotKey}'" : string.Empty)}. Prepare one first.");
            var modelPath = Read(args, "--model");
            decimal confirmPercent = decimal.TryParse(Read(args, "--confirm-percent"), out var parsedConfirm)
                ? Math.Clamp(parsedConfirm, 0m, 50m)
                : 30m;
            string output = Read(args, "--output")
                ?? Path.Combine(
                    Path.GetTempPath(),
                    $"betting-ab-{DateTime.Now:yyyyMMdd-HHmmss}.json");

            var repository = new RacingRepository(context.ConnectionString);
            var trainer = new HyperparameterTrainer(configuration);
            bool includeUncertainty = !args.Any(arg =>
                string.Equals(arg, "--skip-uncertainty", StringComparison.OrdinalIgnoreCase));
            var peerKeysValue = Read(args, "--peer-snapshots");
            var peerSnapshots = new List<BettingSimulationSnapshot>();
            if (!string.IsNullOrWhiteSpace(peerKeysValue))
            {
                foreach (var key in peerKeysValue.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var peer = store.Get(key.Trim());
                    if (peer is null)
                    {
                        throw new InvalidOperationException($"Peer snapshot '{key}' was not found.");
                    }
                    peerSnapshots.Add(peer);
                }
            }
            var report = BettingAbBenchmark.Run(
                configuration,
                repository,
                trainer,
                snapshot,
                modelPath,
                confirmPercent,
                includeUncertainty,
                peerSnapshots,
                Console.WriteLine);
            ReportWriter.WriteJson(output, report);
            Console.WriteLine($"[bet-ab] report written to {output}");
            return 0;
        }
    }
}
