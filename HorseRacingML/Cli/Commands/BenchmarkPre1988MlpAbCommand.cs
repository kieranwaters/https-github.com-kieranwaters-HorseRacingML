using System.Text.Json;
using HorseRacingML.Cli;
using HorseRacingML.ML;

namespace HorseRacingML.Cli.Commands
{
    // Reduced-scale A/B on the normal TensorFlow/RaceSoftmax MLP path:
    // modern-only vs modern + dated pre-1988 winner races in training.
    //   --benchmark-pre1988-mlp-ab [--max-races 5000] [--epochs 4]
    //       [--seed 42] [--minimum-race-date 2017-01-01] [--output path.json]
    internal sealed class BenchmarkPre1988MlpAbCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-pre1988-mlp-ab");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            try
            {
                int maxRaces = CliArguments.ReadInt(args, "--max-races") ?? 5000;
                int epochs = CliArguments.ReadInt(args, "--epochs") ?? 4;
                int seed = CliArguments.ReadInt(args, "--seed") ?? 42;
                DateTime minimumDate = CliArguments.ReadDate(args, "--minimum-race-date")
                    ?? new DateTime(2017, 1, 1);
                string outputPath = CliArguments.ReadOption(args, "--output")
                    ?? Path.Combine(
                        Path.GetTempPath(),
                        $"pre1988-mlp-ab-{DateTime.Now:yyyyMMdd-HHmmss}.json");
                string? progressPath = CliArguments.ReadOption(args, "--progress-file");
                string? progressDirectory = string.IsNullOrWhiteSpace(progressPath)
                    ? null
                    : Path.GetDirectoryName(Path.GetFullPath(progressPath));
                if (!string.IsNullOrWhiteSpace(progressDirectory))
                {
                    Directory.CreateDirectory(progressDirectory);
                }

                Action<string> log = message =>
                {
                    Console.WriteLine(message);
                    Console.Out.Flush();
                    if (!string.IsNullOrWhiteSpace(progressPath))
                    {
                        File.AppendAllText(
                            progressPath,
                            $"{DateTime.UtcNow:O} {message}{Environment.NewLine}");
                    }
                };

                var report = Pre1988MlpAbBenchmark.Run(
                    context.Configuration,
                    context.ConnectionString,
                    maxRaces,
                    epochs,
                    seed,
                    minimumDate,
                    log);

                string? directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(
                    outputPath,
                    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"[pre1988-mlp-ab] report written to {outputPath}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[pre1988-mlp-ab] failed: {ex.Message}");
                return 1;
            }
        }
    }
}
