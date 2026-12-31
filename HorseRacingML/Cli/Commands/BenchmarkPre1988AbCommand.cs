using System.Text.Json;
using HorseRacingML.Cli;
using HorseRacingML.ML;

namespace HorseRacingML.Cli.Commands
{
    // Fast screening A/B: modern-only training vs modern + pre-1988 cleaned
    // races, using resolved historical horse identities and a common
    // no-market feature set. Never writes Race/RunnerResult or a model artifact.
    //   --benchmark-pre1988-ab [--max-races 30000] [--iterations 200]
    //       [--seed 42] [--minimum-race-date 2017-01-01] [--output path.json]
    internal sealed class BenchmarkPre1988AbCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-pre1988-ab");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            try
            {
                int maxRaces = CliArguments.ReadInt(args, "--max-races") ?? 30000;
                int iterations = CliArguments.ReadInt(args, "--iterations") ?? 200;
                int seed = CliArguments.ReadInt(args, "--seed") ?? 42;
                DateTime minimumDate = CliArguments.ReadDate(args, "--minimum-race-date")
                    ?? new DateTime(2017, 1, 1);
                string outputPath = CliArguments.ReadOption(args, "--output")
                    ?? Path.Combine(
                        Path.GetTempPath(),
                        $"pre1988-ab-{DateTime.Now:yyyyMMdd-HHmmss}.json");

                var report = Pre1988AbBenchmark.Run(
                    context.ConnectionString,
                    maxRaces,
                    iterations,
                    seed,
                    minimumDate,
                    Console.WriteLine);

                string? directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(
                    outputPath,
                    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"[pre1988-ab] report written to {outputPath}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[pre1988-ab] failed: {ex.Message}");
                return 1;
            }
        }
    }
}
