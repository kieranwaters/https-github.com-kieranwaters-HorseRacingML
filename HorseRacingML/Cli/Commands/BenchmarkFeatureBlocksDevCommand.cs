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
    internal sealed class BenchmarkFeatureBlocksDevCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--benchmark-feature-blocks-dev");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        static string? ReadBlocksArg(string[] arguments, string name) => CliArguments.ReadOption(arguments, name);

        var blocksRepository = new RacingRepository(context.ConnectionString);
        int? blocksParameterId = int.TryParse(ReadBlocksArg(args, "--id"), out var parsedBlocksParameterId)
            ? parsedBlocksParameterId
            : null;
        var blocksTemplate = blocksParameterId.HasValue
            ? blocksRepository.GetMLParameterById(blocksParameterId.Value)
                ?? throw new InvalidOperationException(
                    $"No MLParameters row with Id {blocksParameterId.Value} was found.")
            : blocksRepository.GetMLParameterById(85)
                ?? blocksRepository.GetBestMLParameter()
                ?? new MLParameter
                {
                    Units = 128,
                    Layers = 2,
                    Dropout = 0.15,
                    LearningRate = 0.0007,
                    Epochs = 10,
                    BatchSize = 500,
                    Folds = 1,
                    RaceBatchSize = 64,
                    Seed = 42
                };
        bool removeBlocks = args.Any(
            arg => string.Equals(arg, "--remove-blocks", StringComparison.OrdinalIgnoreCase));
        var blocksFeatureBlocks = ReadBlocksArg(args, "--feature-blocks");
        if (!string.IsNullOrWhiteSpace(blocksFeatureBlocks))
        {
            blocksTemplate.FeatureBlocks = blocksFeatureBlocks;
        }

        static List<string> ParseBlocksFeatureList(string? value)
        {
            return (value ?? string.Empty)
                .Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(item => item.Trim())
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var blocksSeeds = ParseBlocksFeatureList(ReadBlocksArg(args, "--seeds"))
            .Select(value => int.TryParse(value, out var parsed) ? parsed : 0)
            .Where(value => value > 0)
            .Distinct()
            .ToList();
        if (blocksSeeds.Count == 0)
        {
            blocksSeeds.Add(int.TryParse(ReadBlocksArg(args, "--seed"), out var parsedBlocksSeed)
                ? parsedBlocksSeed
                : 42);
        }

        var blocksDropFeatures = ParseBlocksFeatureList(ReadBlocksArg(args, "--drop-features"));
        var blocksBaselineDropFeatures = ParseBlocksFeatureList(
            ReadBlocksArg(args, "--baseline-drop-features"));
        var blocksDropOneFeatures = ParseBlocksFeatureList(ReadBlocksArg(args, "--drop-one-features"));
        var blocksDropOneWeights = ReadBlocksArg(args, "--drop-one-weights");
        int? blocksMaxEpochs = int.TryParse(ReadBlocksArg(args, "--epochs"), out var parsedBlocksEpochs) &&
            parsedBlocksEpochs > 0
                ? parsedBlocksEpochs
                : null;
        var blocksDropOneSkip = ParseBlocksFeatureList(ReadBlocksArg(args, "--drop-one-skip"));
        var blocksDropOneSkipFile = ReadBlocksArg(args, "--drop-one-skip-file");
        if (!string.IsNullOrWhiteSpace(blocksDropOneSkipFile) && File.Exists(blocksDropOneSkipFile))
        {
            blocksDropOneSkip = blocksDropOneSkip
                .Concat(
                    File.ReadAllLines(blocksDropOneSkipFile)
                        .SelectMany(line => line.Split(
                            new[] { ',', ';', '|', ' ', '\t' },
                            StringSplitOptions.RemoveEmptyEntries)))
                .Select(item => item.Trim())
                .Where(item => item.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var blocksDropOneBlockText = ReadBlocksArg(args, "--drop-one-block");
        var blocksDropOneBlock = string.IsNullOrWhiteSpace(blocksDropOneBlockText)
            ? FeatureBlocks.None
            : FeatureBlockNames.Parse(blocksDropOneBlockText, FeatureBlocks.None);
        var blocksPermuteFeatures = ParseBlocksFeatureList(ReadBlocksArg(args, "--permute-features"));
        var blocksPermuteBlockText = ReadBlocksArg(args, "--permute-block");
        var blocksPermuteBlock = string.IsNullOrWhiteSpace(blocksPermuteBlockText)
            ? FeatureBlocks.None
            : FeatureBlockNames.Parse(blocksPermuteBlockText, FeatureBlocks.None);
        bool blocksPermuteOnly = blocksPermuteFeatures.Count > 0 ||
            blocksPermuteBlock != FeatureBlocks.None;
        int? blocksResumeSeed = int.TryParse(ReadBlocksArg(args, "--resume-seed"), out var parsedResumeSeed)
            ? parsedResumeSeed
            : null;

        DateTime? blocksTrainStart = DateTime.TryParse(
            ReadBlocksArg(args, "--train-start"),
            out var parsedBlocksTrainStart)
            ? parsedBlocksTrainStart
            : null;
        if (blocksTrainStart.HasValue)
        {
            blocksTemplate.TrainingStartDate = blocksTrainStart.Value;
        }

        DateTime? blocksDevStart = DateTime.TryParse(
            ReadBlocksArg(args, "--dev-start"),
            out var parsedBlocksDevStart)
            ? parsedBlocksDevStart
            : null;
        DateTime? blocksDevEnd = DateTime.TryParse(
            ReadBlocksArg(args, "--dev-end"),
            out var parsedBlocksDevEnd)
            ? parsedBlocksDevEnd
            : null;
        var blocksText = ReadBlocksArg(args, "--blocks")
            ?? (removeBlocks
                ? blocksTemplate.FeatureBlocks ?? FeatureBlockNames.Format(FeatureBlocks.Default)
                : blocksPermuteOnly
                    ? "none"
                    : "TrainerForm,FormContext,DeepForm,WeatherBalance,WeatherExtended");
        var blocksToTest = blocksText
            .Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(name => FeatureBlockNames.Parse(name, FeatureBlocks.None))
            .Where(block => block != FeatureBlocks.None)
            .ToList();
        var blocksOutputIndex = Array.FindIndex(
            args,
            arg => string.Equals(arg, "--output", StringComparison.OrdinalIgnoreCase));
        var blocksOutputPath = blocksOutputIndex >= 0 && blocksOutputIndex + 1 < args.Length
            ? args[blocksOutputIndex + 1]
            : Path.Combine(
                Path.GetTempPath(),
                $"feature-blocks-dev-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        var blocksJsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };
        FeatureBlockDevSweep.Report? blocksResumeReport = null;
        if (args.Any(arg => string.Equals(arg, "--resume", StringComparison.OrdinalIgnoreCase))
            && File.Exists(blocksOutputPath))
        {
            try
            {
                blocksResumeReport = JsonSerializer.Deserialize<FeatureBlockDevSweep.Report>(
                    File.ReadAllText(blocksOutputPath),
                    blocksJsonOptions);
                Console.WriteLine(
                    $"[blocks-dev] resuming from {blocksOutputPath} " +
                    $"({blocksResumeReport?.Candidates.Count ?? 0} candidate(s))");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[blocks-dev] could not resume from checkpoint: {ex.Message}");
            }
        }

        void WriteBlocksReport(FeatureBlockDevSweep.Report report)
        {
            File.WriteAllText(
                blocksOutputPath,
                JsonSerializer.Serialize(report, blocksJsonOptions));
        }

        var blocksReport = FeatureBlockDevSweep.Run(
            context.Configuration,
            blocksRepository,
            blocksTemplate,
            blocksDevStart ?? blocksTemplate.DevStartDate ?? new DateTime(2024, 12, 13),
            blocksDevEnd ?? blocksTemplate.DevEndDate ?? new DateTime(2025, 11, 29),
            blocksToTest,
            blocksSeeds,
            Console.WriteLine,
            WriteBlocksReport,
            blocksResumeReport,
            removeBlocks,
            blocksDropFeatures,
            blocksPermuteFeatures,
            blocksPermuteBlock,
            blocksResumeSeed,
            blocksPermuteOnly,
            blocksDropOneFeatures,
            blocksDropOneBlock,
            blocksBaselineDropFeatures,
            blocksDropOneWeights,
            blocksMaxEpochs,
            blocksDropOneSkip);
        WriteBlocksReport(blocksReport);
        Console.WriteLine($"[blocks-dev] report written to {blocksOutputPath}");
        return 0;
        }
    }
}
