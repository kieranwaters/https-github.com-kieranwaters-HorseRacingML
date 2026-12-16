using System;
using System.Collections.Generic;
using System.Threading;
using HorseRacingML.Models;

namespace HorseRacingML.Data
{
    public interface IRacingRepository
    {
        void InsertRaceScreen(RaceScreen screen);
        void InsertRunnerFlow(RunnerFlow flow);
        int UpsertUpcomingRace(UpcomingRace race);
        UpcomingRace? FindUpcomingRace(DateTime raceDate, string? raceTitle, string? venueName);
        UpcomingRace? GetUpcomingRaceByMarketId(string? marketId);

        // The defaults deliberately throw instead of returning a benign
        // no-op: a partial implementation that silently reported "no bet
        // placed yet" (HasPlacedBet => false) or dropped a placed-bet
        // record could double-place real bets. Fakes used in tests must
        // implement the members they exercise.
        bool HasPlacedBet(string marketId) => throw new NotImplementedException(
            $"{GetType().Name} does not implement HasPlacedBet; refusing to guess whether a bet was placed.");
        void InsertPlacedBet(PlacedBet bet) => throw new NotImplementedException(
            $"{GetType().Name} does not implement InsertPlacedBet.");
        int BackfillRunStyles(int batchSize = 20_000, int? maxRows = null, Action<string>? log = null, CancellationToken cancellationToken = default) => throw new NotImplementedException(
            $"{GetType().Name} does not implement BackfillRunStyles.");
    }
}