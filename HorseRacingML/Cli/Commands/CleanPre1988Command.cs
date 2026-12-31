using System.Diagnostics;
using HorseRacingML.Cli;
using HorseRacingML.Data;

namespace HorseRacingML.Cli.Commands
{
    // Rebuild the deterministic cleaned layer from the raw pre-1988 OCR
    // staging tables. Never modifies staging or modern Race/RunnerResult rows.
    //   --clean-pre1988 [--dry-run]
    internal sealed class CleanPre1988Command : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--clean-pre1988");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
            bool dryRun = CliArguments.HasFlag(args, "--dry-run");

            try
            {
                var stopwatch = Stopwatch.StartNew();
                var repository = new Pre1988CleanRepository(context.ConnectionString);
                var (sources, races, runnersByRace) = repository.LoadStaging();
                Console.WriteLine(
                    $"[pre1988-clean] loaded {sources.Count} source(s), {races.Count} race candidate(s), " +
                    $"{runnersByRace.Values.Sum(list => list.Count)} runner candidate(s).");

                var cleaner = new Pre1988OcrCleaner();
                var result = cleaner.Clean(sources, races, runnersByRace);

                Console.WriteLine(
                    $"[pre1988-clean] excluded {result.SourcesExcluded} non-UK/Ireland/non-result source(s); " +
                    $"{result.SourcesEligible} eligible source(s).");
                foreach (string note in result.ExcludedSourceNotes)
                {
                    Console.WriteLine($"[pre1988-clean]   excluded: {note}");
                }

                Console.WriteLine(
                    $"[pre1988-clean] removed: source={result.RacesDroppedSource}, title={result.RacesDroppedTitle}, " +
                    $"tooFewNamedRunners={result.RacesDroppedTooFewNamedRunners}, noPosition={result.RacesDroppedNoPosition}, " +
                    $"duplicateRaces={result.RacesDuplicateRemoved}, invalidPositions={result.InvalidFinishPositions}, " +
                    $"duplicatePositionRaces={result.PositionConflicts}, rejectedDates={result.DatesRejected}, " +
                    $"droppedRunners={result.RunnersDropped}, duplicateRunnerNames={result.RunnersDuplicateNameRemoved}.");

                int tierA = result.Races.Count(race => race.QualityTier == "A");
                int tierB = result.Races.Count(race => race.QualityTier == "B");
                int tierC = result.Races.Count(race => race.QualityTier == "C");
                int dated = result.Races.Count(race => race.DateAccepted);
                int conflictRaces = result.Races.Count(race => race.HasPositionConflict);
                Console.WriteLine(
                    $"[pre1988-clean] clean result: {result.Races.Count} race(s), {result.RunnersClean} runner(s); " +
                    $"dated={dated}, tiers A={tierA}, B={tierB}, C={tierC}, positionConflictRaces={conflictRaces}, " +
                    $"historicalHorseIdentities={result.HistoricalHorseIdentities}.");

                if (dryRun)
                {
                    Console.WriteLine("[pre1988-clean] dry-run: no database rows were written.");
                }
                else
                {
                    repository.ReplaceCleaned(result);
                    stopwatch.Stop();
                    Console.WriteLine(
                        $"[pre1988-clean] stored cleaned tables in {stopwatch.Elapsed:hh\\:mm\\:ss}: " +
                        $"{result.Races.Count} race(s), {result.RunnersClean} runner(s).");
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[pre1988-clean] failed: {ex.Message}");
                return 1;
            }
        }
    }
}
