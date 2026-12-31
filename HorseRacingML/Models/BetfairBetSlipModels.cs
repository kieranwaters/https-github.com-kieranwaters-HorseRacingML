using System;
using System.Collections.Generic;

namespace HorseRacingML.Models
{
    public sealed class BetfairBetSlipItem
    {
        public string? SelectionId { get; init; }
        public string? HorseName { get; init; }
        public decimal RequiredOdds { get; init; }
    }

    public sealed class BetfairBetSlipPreparation
    {
        public string MarketId { get; init; } = string.Empty;
        public string? MarketUrl { get; init; }
        public SimulatorBetSide BetSide { get; init; } = SimulatorBetSide.Back;
        public IReadOnlyList<BetfairBetSlipItem> Items { get; init; } = Array.Empty<BetfairBetSlipItem>();
    }

    public sealed class BetfairBetSlipPreparationResult
    {
        public bool Success { get; init; }
        public string Message { get; init; } = string.Empty;
        public string? HorseName { get; init; }
        public SimulatorBetSide BetSide { get; init; } = SimulatorBetSide.Back;
        public int SelectionCount { get; init; }
        public decimal? Stake { get; init; }
        public decimal? Odds { get; init; }
        public decimal? Bankroll { get; init; }
        public decimal? Liability { get; init; }
    }
}
