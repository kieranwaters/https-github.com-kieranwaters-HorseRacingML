using System;

namespace HorseRacingML.Models
{
    /// <summary>
    /// Runner-level exchange order-book snapshot captured from the live
    /// Betfair market page (or reconstructed from Betfair Historical Data
    /// ADVANCED/PRO streams) at a known time relative to the off.
    /// </summary>
    public sealed class MarketBookSnapshot
    {
        public long MarketBookSnapshotId { get; set; }
        public string Source { get; set; } = "BetfairLive";
        public string? MarketId { get; set; }
        public int? RaceId { get; set; }
        public int? UpcomingRaceId { get; set; }
        public DateTime? FixtureDate { get; set; }
        public string? CourseName { get; set; }
        public TimeSpan? ScheduledOff { get; set; }
        public string? RaceTitle { get; set; }
        public string? SelectionId { get; set; }
        public string? HorseName { get; set; }
        public string? NormalizedHorseName { get; set; }
        public byte? ClothNumber { get; set; }
        public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
        public DateTime? ScheduledOffUtc { get; set; }
        public double? MinutesToOff { get; set; }
        public short? SnapshotWindowMinutes { get; set; }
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
        public decimal? LastTradedPrice { get; set; }
        public decimal? TradedVolume { get; set; }
        public decimal? MarketTotalMatched { get; set; }
        public decimal? ProjectedSP { get; set; }
        public decimal? BackBookPercentage { get; set; }
        public decimal? LayBookPercentage { get; set; }
        public string? PriceLadderJson { get; set; }
        public string ContentHash { get; set; } = string.Empty;
    }

    /// <summary>
    /// One bookmaker's win price for one runner at one observation time.
    /// Repeated identical captures only advance LastObservedUtc.
    /// </summary>
    public sealed class BookmakerOddsSnapshot
    {
        public long BookmakerOddsSnapshotId { get; set; }
        public string Source { get; set; } = "SportingLife";
        public int? RaceId { get; set; }
        public int? UpcomingRaceId { get; set; }
        public string? MarketId { get; set; }
        public DateTime FixtureDate { get; set; }
        public string? CourseName { get; set; }
        public TimeSpan? ScheduledOff { get; set; }
        public string? RaceTitle { get; set; }
        public string? HorseName { get; set; }
        public string NormalizedHorseName { get; set; } = string.Empty;
        public byte? ClothNumber { get; set; }
        public string Bookmaker { get; set; } = string.Empty;
        public decimal DecimalOdds { get; set; }
        public string? FractionalOdds { get; set; }
        public bool BestOdds { get; set; }
        public string? MarketName { get; set; }
        public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastObservedUtc { get; set; } = DateTime.UtcNow;
        public string ContentHash { get; set; } = string.Empty;
    }

    /// <summary>
    /// Independent pre-race rating snapshot (Timeform stars/1-2-3 from
    /// Sporting Life racecards, BHA performance figures, or licensed
    /// speed-figure imports).
    /// </summary>
    public sealed class RunnerRatingSnapshot
    {
        public long RunnerRatingSnapshotId { get; set; }
        public string Source { get; set; } = string.Empty;
        public int? RaceId { get; set; }
        public int? UpcomingRaceId { get; set; }
        public DateTime FixtureDate { get; set; }
        public string? CourseName { get; set; }
        public TimeSpan? ScheduledOff { get; set; }
        public string? RaceTitle { get; set; }
        public string? HorseName { get; set; }
        public string NormalizedHorseName { get; set; } = string.Empty;
        public byte? ClothNumber { get; set; }
        public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastObservedUtc { get; set; } = DateTime.UtcNow;
        public byte? TimeformStars { get; set; }
        public byte? TimeformRating123 { get; set; }
        public short? OfficialRating { get; set; }
        public float? PerformanceFigure { get; set; }
        public float? RatingValue { get; set; }
        public string? RatingType { get; set; }
        public bool IsPreRace { get; set; } = true;
        public string ContentHash { get; set; } = string.Empty;
    }

    /// <summary>
    /// Optional GPS/tracking metrics for one runner (ground loss, wide trip,
    /// stride/position data) imported from a licensed provider export.
    /// </summary>
    public sealed class RunnerTrackingData
    {
        public long RunnerTrackingDataId { get; set; }
        public string Source { get; set; } = string.Empty;
        public int? RaceId { get; set; }
        public DateTime? FixtureDate { get; set; }
        public string? CourseName { get; set; }
        public string? HorseName { get; set; }
        public string NormalizedHorseName { get; set; } = string.Empty;
        public float? GroundLossLengths { get; set; }
        public float? GroundLossYards { get; set; }
        public bool? WideTripFlag { get; set; }
        public float? WideTripYards { get; set; }
        public float? StrideLengthM { get; set; }
        public float? StrideFrequencyHz { get; set; }
        public float? EarlyPositionNorm { get; set; }
        public float? ClosingPositionNorm { get; set; }
        public float? MaxSpeedMps { get; set; }
        public float? AverageSpeedMps { get; set; }
        public string? PositionDataJson { get; set; }
        public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
        public string? SourceKey { get; set; }
        public string ContentHash { get; set; } = string.Empty;
    }
}
