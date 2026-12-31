using System;
using System.Collections.Generic;

namespace HorseRacingML.Models
{
    public enum DayReportMode
    {
        AllRaces = 0,
        FilteredRaces = 1
    }

    public class DayReportViewModel
    {
        public DateTime GeneratedAt { get; set; }
        public decimal Bankroll { get; set; }
        public DayReportMode Mode { get; set; } = DayReportMode.AllRaces;
        public string ReportKey { get; set; } = string.Empty;
        public List<RaceDayReport> Races { get; set; } = new();
        public SimulatorFilterRequest RecommendationFilter { get; set; } = new();
        public List<DayReportRecommendation> Recommendations { get; set; } = new();
        public int RecommendationRacesConsidered { get; set; }
        public int RecommendationRacesPassedFilter { get; set; }
        public int RecommendationRacesSkippedLowSpread { get; set; }
        public int RecommendationRacesWithCandidate { get; set; }
        public int RecommendationRacesWithBet { get; set; }
        public DayReportFilterOptimizationResult? Optimization { get; set; }
        public string? OptimizationMessage { get; set; }
    }

    public sealed class DayReportFilterOptimizationResult
    {
        public string SnapshotKey { get; set; } = string.Empty;
        public DateTime ValidationStart { get; set; }
        public DateTime ValidationEnd { get; set; }
        public DateTime TuneStart { get; set; }
        public DateTime TuneEnd { get; set; }
        public DateTime ConfirmStart { get; set; }
        public DateTime ConfirmEnd { get; set; }
        public decimal ConfirmPercent { get; set; }
        public int EvaluatedCombinations { get; set; }
        public int UniqueBetSets { get; set; }
        public int ConfirmCandidatesEvaluated { get; set; }
        public int SearchSpaceCombinations { get; set; }
        public bool ExhaustiveSearchCompleted { get; set; }
        public int MinimumBets { get; set; }
        public int MinimumConfirmBets { get; set; }
        public int MinimumBetDays { get; set; }
        public int MinimumConfirmDays { get; set; }
        public int MinimumCourses { get; set; }
        public bool MultiFilterMode { get; set; }
        public int RequestedFilterCount { get; set; }
        public int ActualFilterCount { get; set; }
        public string? SearchNote { get; set; }
        public string? Message { get; set; }
        public List<DayReportOptimizedFilter> Combinations { get; set; } = new();
        public List<DayReportOptimizedFilter> PortfolioLegs { get; set; } = new();
    }

    public sealed class DayReportOptimizedFilter
    {
        public SimulatorFilterRequest Filter { get; set; } = new();
        public string Summary { get; set; } = string.Empty;
        /// <summary>Out-of-sample confirm-window ending bankroll (primary ranking window).</summary>
        public decimal EndingBankroll { get; set; }
        public decimal Profit { get; set; }
        public decimal Roi { get; set; }
        public int BetCount { get; set; }
        public int WinCount { get; set; }
        public double StrikeRate { get; set; }
        public decimal MaxDrawdownPercent { get; set; }
        public bool MeetsMinimumBets { get; set; }
        public bool IsPortfolio { get; set; }
        public string BetSelectionSignature { get; set; } = string.Empty;
        public string ConfirmSelectionSignature { get; set; } = string.Empty;
        public List<DayReportOptimizedFilter> PortfolioLegs { get; set; } = new();

        public decimal TuneEndingBankroll { get; set; }
        public decimal TuneProfit { get; set; }
        public decimal TuneRoi { get; set; }
        public int TuneBetCount { get; set; }
        public int TuneWinCount { get; set; }
        public double TuneStrikeRate { get; set; }
        public decimal TuneMaxDrawdownPercent { get; set; }
        public decimal TuneMaxDrawdown { get; set; }
        public int TuneDistinctRaceDays { get; set; }
        public int TuneDistinctCourses { get; set; }

        public decimal ConfirmEndingBankroll { get; set; }
        public decimal ConfirmProfit { get; set; }
        public decimal ConfirmRoi { get; set; }
        public int ConfirmBetCount { get; set; }
        public int ConfirmWinCount { get; set; }
        public double ConfirmStrikeRate { get; set; }
        public decimal ConfirmMaxDrawdownPercent { get; set; }
        public decimal ConfirmMaxDrawdown { get; set; }
        public int ConfirmDistinctRaceDays { get; set; }
        public int ConfirmDistinctCourses { get; set; }
        public decimal ConfirmProfitConfidenceLow { get; set; }
        public double ConfirmRoiConfidenceLow { get; set; }

        public decimal RobustScore { get; set; }
        public int DistinctRaceDays { get; set; }
        public int DistinctCourses { get; set; }
        public int FilterRestrictionCount { get; set; }
        public int RacesPassedRaceFilter { get; set; }
        public bool SmallSample { get; set; }
        public string? Warning { get; set; }
    }

    public class DayReportRecommendation
    {
        public string MarketId { get; set; } = string.Empty;
        public string? RaceTitle { get; set; }
        public string? VenueName { get; set; }
        public DateTime? RaceDate { get; set; }
        public TimeSpan? OffTime { get; set; }
        public string? RaceDetails { get; set; }
        public string? RaceType { get; set; }
        public byte? Class { get; set; }
        public int? DistanceYards { get; set; }
        public string? DistanceText { get; set; }
        public string? SelectionId { get; set; }
        public string? HorseName { get; set; }
        public SimulatorBetSide BetSide { get; set; } = SimulatorBetSide.Back;
        public decimal DecimalOdds { get; set; }
        public decimal EffectiveDecimalOdds { get; set; }
        public double AiProbability { get; set; }
        public double MarketProbability { get; set; }
        public double Edge { get; set; }
        public double Differential { get; set; }
        // Amount at risk: back stake for Back, liability for Lay.
        public decimal Stake { get; set; }
        // Amount to enter on Betfair: same as Stake for Back; the lay stake
        // (backer stake) for Lay, i.e. liability / (lay odds - 1).
        public decimal ExchangeStake { get; set; }
    }

    public class RaceDayReport
    {
        public string MarketId { get; set; } = string.Empty;
        public bool PassedRaceFilter { get; set; }
        public string? RaceTitle { get; set; }
        public string? VenueName { get; set; }
        public string? VenueCountry { get; set; }
        public DateTime? RaceDate { get; set; }
        public TimeSpan? OffTime { get; set; }
        public string? RaceDetails { get; set; }
        public decimal? BackBookPercentage { get; set; }
        public decimal? LayBookPercentage { get; set; }
        public string? RaceType { get; set; }
        public byte? Class { get; set; }
        public string? AgeRestriction { get; set; }
        public string? Surface { get; set; }
        public string? Going { get; set; }
        public int? DistanceYards { get; set; }
        public string? DistanceText { get; set; }
        public List<RunnerDayReport> Runners { get; set; } = new();
        public int? UpcomingRaceId { get; set; }
        /// <summary>Betfair market page URL captured during the scrape, used for per-race live reparses.</summary>
        public string? MarketUrl { get; set; }
        /// <summary>
        /// Feature-schema hash of the model that prepared the stored runner
        /// feature rows. Recalculation refuses rows that were not prepared for
        /// the currently active model.
        /// </summary>
        public string? ModelFeatureSchemaHash { get; set; }
        /// <summary>Non-null when AI probabilities were skipped/abstained for this race.</summary>
        public string? AiWarning { get; set; }
    }

    public class RunnerDayReport
    {
        public string? SelectionId { get; set; }
        public byte? ClothNumber { get; set; }
        public byte? Draw { get; set; }
        public string? HorseName { get; set; }
        public string? JockeyName { get; set; }
        public decimal? MarketDecimalOdds { get; set; }
        public decimal? LayDecimalOdds { get; set; }
        /// <summary>
        /// Lay price actually used when the report filter is Lay: the captured
        /// live lay quote when present, otherwise the price derived from the
        /// selected back price after slippage.
        /// </summary>
        public decimal? LayDecimalOddsUsed { get; set; }
        /// <summary>
        /// Side whose metrics are currently shown on this runner row. In
        /// Both mode this is the better of the Back/Lay evaluations, or the
        /// side that was actually recommended when highlighted.
        /// </summary>
        public SimulatorBetSide BetSide { get; set; } = SimulatorBetSide.Back;
        public decimal? EffectiveMarketDecimalOdds { get; set; }
        public decimal? CommissionRate { get; set; }
        public decimal? AiDecimalOdds { get; set; }
        public double? AiProbability { get; set; }
        public double? MarketProbability { get; set; }
        public double? Differential { get; set; }
        public decimal? KellyFraction { get; set; }
        public decimal? SuggestedStake { get; set; }
        public decimal? SuggestedExchangeStake { get; set; }
        public bool IsRecommended { get; set; }
        public decimal? RecommendedStake { get; set; }
        public decimal? RecommendedExchangeStake { get; set; }
        public double? Edge { get; set; }
        /// <summary>
        /// True only when live feature preparation matched a prepared feature
        /// row for this runner. A non-empty FeatureValues dictionary alone is
        /// not sufficient because RunnerCount and live prices are added even
        /// for unmatched runners.
        /// </summary>
        public bool HasPreparedFeatures { get; set; }
        public Dictionary<string, object?> FeatureValues { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}