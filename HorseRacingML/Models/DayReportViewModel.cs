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
        public decimal DecimalOdds { get; set; }
        public decimal EffectiveDecimalOdds { get; set; }
        public double AiProbability { get; set; }
        public double MarketProbability { get; set; }
        public double Edge { get; set; }
        public double Differential { get; set; }
        public decimal Stake { get; set; }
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
        public decimal? EffectiveMarketDecimalOdds { get; set; }
        public decimal? CommissionRate { get; set; }
        public decimal? AiDecimalOdds { get; set; }
        public double? AiProbability { get; set; }
        public double? MarketProbability { get; set; }
        public double? Differential { get; set; }
        public decimal? KellyFraction { get; set; }
        public decimal? SuggestedStake { get; set; }
        public bool IsRecommended { get; set; }
        public decimal? RecommendedStake { get; set; }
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