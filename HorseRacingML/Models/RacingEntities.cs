using System;
using System.Collections.Generic;

namespace HorseRacingML.Models
{
    // Domain models that map to the SQL schema
    public class Course
    {
        public short CourseId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Country { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public string? TimeZoneId { get; set; }
    }

    public class Race
    {
        public int RaceId { get; set; }
        public short CourseId { get; set; }
        public DateTime RaceDate { get; set; }
        public TimeSpan ScheduledOff { get; set; }
        public TimeSpan? ActualOff { get; set; }
        public string Title { get; set; } = string.Empty;
        public string RaceType { get; set; } = string.Empty;
        public byte? Class { get; set; }
        public string? AgeRestriction { get; set; }
        public string? Surface { get; set; }
        public string? Going { get; set; }
        public short DistanceYards { get; set; }
        public string DistanceText { get; set; } = string.Empty;
        public byte? RunnerCount { get; set; }
        public string? Status { get; set; }
        public int? WinningTimeMs { get; set; }
        public string? WinningTimeText { get; set; }
        public decimal? Purse { get; set; }

        /// <summary>
        /// Winner's share of the prize fund. Racing TV racecards expose this
        /// figure but not the total prize money stored in <see cref="Purse"/>.
        /// </summary>
        public decimal? FirstPrize { get; set; }
        public string? Source { get; set; }
        public string? SourceRaceId { get; set; }
        public string? BetfairMarketId { get; set; }
        public string? BetfairMarketName { get; set; }
        public decimal? BetfairTotalMatched { get; set; }
        public bool? BetfairBspReconciled { get; set; }
    }

    public class Trainer
    {
        public short TrainerId { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class Jockey
    {
        public short JockeyId { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class Horse
    {
        public int HorseId { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class RunnerResult
    {
        public int RunnerResultId { get; set; }
        public int RaceId { get; set; }
        public int HorseId { get; set; }
        public short? TrainerId { get; set; }
        public short? JockeyId { get; set; }
        public byte? SaddleclothNumber { get; set; }
        public byte? Draw { get; set; }
        public byte? Age { get; set; }
        public byte? WeightLbs { get; set; }
        public string? WeightText { get; set; }
        public short? OfficialRating { get; set; }
        public string? Headgear { get; set; }
        public string? Medication { get; set; }
        public short? FinishPos { get; set; }
        public string? OutcomeCode { get; set; }
        public string? DistanceBeatenText { get; set; }
        public decimal? DistanceBeatenLengths { get; set; }
        public string? SP_Fraction { get; set; }
        public decimal? SP_Decimal { get; set; }
        public string? FavTag { get; set; }
        public string? OpeningFraction { get; set; }
        public string? TouchedHighFraction { get; set; }
        public string? TouchedLowFraction { get; set; }
        public long? BetfairSelectionId { get; set; }
        public decimal? BetfairSP { get; set; }
        public decimal? BetfairPreOffHigh { get; set; }
        public decimal? BetfairPreOffLow { get; set; }
        public decimal? BetfairLastTradedPrice { get; set; }
        /// <summary>
        /// Last traded price observed at or before the configured anchor point
        /// (typically five minutes before the off). Null when the imported
        /// stream has no observation before the cutoff.
        /// </summary>
        public decimal? MarketAnchorPrice { get; set; }
        /// <summary>UTC timestamp of <see cref="MarketAnchorPrice"/>.</summary>
        public DateTime? MarketAnchorCapturedUtc { get; set; }
        public decimal? BetfairProjectedSP { get; set; }
        public decimal? BetfairLastTradedT60 { get; set; }
        public decimal? BetfairLastTradedT30 { get; set; }
        public decimal? BetfairLastTradedT15 { get; set; }
        public decimal? BetfairLastTradedT5 { get; set; }
        public string? Comment { get; set; }
        public string? Going { get; set; }
        public string? Surface { get; set; }
        public short? CourseId { get; set; }
        public short DistanceYards { get; set; }
        public string? Source { get; set; }
        public string? SourceRunnerId { get; set; }
    }
    public class RaceScreen
    {
        public long RaceScreenId { get; set; }
        public string? MarketId { get; set; }
        public DateTime? RaceDate { get; set; }
        public TimeSpan? OffTime { get; set; }
        public string? Title { get; set; }
        public string? VenueName { get; set; }
        public string? VenueCountry { get; set; }
        public string? EventDateText { get; set; }
        public string? RaceDetails { get; set; }
        public decimal? BackBookPercentage { get; set; }
        public decimal? LayBookPercentage { get; set; }
    }


    public class RunnerFlow
    {
        public long RunnerFlowId { get; set; }
        public string? MarketId { get; set; }
        public string? SelectionId { get; set; }
        public byte? ClothNumber { get; set; }
        public byte? Draw { get; set; }
        public string? HorseName { get; set; }
        public string? JockeyName { get; set; }
        public decimal? BackPrice1 { get; set; }
        public decimal? BackPrice2 { get; set; }
        public decimal? BackPrice3 { get; set; }
        public decimal? BackSize1 { get; set; }
        public decimal? BackSize2 { get; set; }
        public decimal? BackSize3 { get; set; }
        public decimal? LayPrice1 { get; set; }
        public decimal? LayPrice2 { get; set; }
        public decimal? LayPrice3 { get; set; }
        public decimal? LaySize1 { get; set; }
        public decimal? LaySize2 { get; set; }
        public decimal? LaySize3 { get; set; }
        public decimal? TotalMatched { get; set; }
        public decimal? ProjectedSP { get; set; }
        public decimal? LastTradedPrice { get; set; }
        public decimal? BackBookPercentage { get; set; }
        public decimal? LayBookPercentage { get; set; }
        public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
        public double? AiOdds { get; set; }
        public double? LegacyProbability { get; set; }
        public Dictionary<string, object?>? FeatureValues { get; set; }
        public bool HasPreparedFeatures { get; set; }
    }
    public class UpcomingRace
    {
        public int UpcomingRaceId { get; set; }
        public string MarketId { get; set; } = string.Empty;
        public DateTime RaceDate { get; set; }
        public TimeSpan? ScheduledOff { get; set; }
        public string? VenueName { get; set; }
        public string? VenueCountry { get; set; }
        public string? Title { get; set; }
        public string? RaceDetails { get; set; }
        public string? RaceType { get; set; }
        public byte? Class { get; set; }
        public string? AgeRestriction { get; set; }
        public string? Surface { get; set; }
        public string? Going { get; set; }
        public short? DistanceYards { get; set; }
        public string? DistanceText { get; set; }
        public byte? RunnerCount { get; set; }
        public decimal? BackBookPercentage { get; set; }
        public decimal? LayBookPercentage { get; set; }
        public DateTime? CreatedUtc { get; set; }
        public DateTime? LastUpdatedUtc { get; set; }
    }

    public class RaceSummary
    {
        public int RaceId { get; set; }
        public DateTime? RaceDate { get; set; }
        public string? Title { get; set; }
        public string? CourseName { get; set; }
        public string? RaceType { get; set; }
        public byte? Class { get; set; }
        public string? AgeRestriction { get; set; }
        public string? Surface { get; set; }
        public string? Going { get; set; }
        public short? DistanceYards { get; set; }
        public string? DistanceText { get; set; }
        public byte? RunnerCount { get; set; }
    }

    /// <summary>
    /// Record of a bet the automated path attempted to place. Matched prices are
    /// reconciled separately; this row prevents a second scan from betting the
    /// same market again and gives an auditable request record.
    /// </summary>
    public class PlacedBet
    {
        public long PlacedBetId { get; set; }
        public string MarketId { get; set; } = string.Empty;
        public string? SelectionId { get; set; }
        public string? HorseName { get; set; }
        public decimal RequestedOdds { get; set; }
        public decimal EffectiveOdds { get; set; }
        public decimal Stake { get; set; }
        public double AiProbability { get; set; }
        public double MarketProbability { get; set; }
        public double Differential { get; set; }
        public DateTime PlacedUtc { get; set; }
    }

}