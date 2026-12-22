using System;
using System.Collections.Generic;

namespace HorseRacingML.Models
{
    /// <summary>
    /// One Betfair market reconstructed from a historical stream file. The
    /// importer accumulates runner changes line by line and emits this object
    /// once the file has been read.
    /// </summary>
    public sealed class BetfairMarketImport
    {
        public string MarketId { get; set; } = string.Empty;
        public string? MarketName { get; set; }
        public string? Venue { get; set; }
        public string? CountryCode { get; set; }
        public string? TimeZone { get; set; }
        public string? MarketType { get; set; }
        public int? NumberOfWinners { get; set; }
        public DateTime? MarketTimeUtc { get; set; }
        public DateTime? SuspendTimeUtc { get; set; }
        public bool BspMarket { get; set; }
        public bool BspReconciled { get; set; }
        public decimal? TotalMatched { get; set; }
        public List<BetfairRunnerImport> Runners { get; } = new();
    }

    /// <summary>
    /// Pre-off and reconciled values for one Betfair selection.
    /// </summary>
    public sealed class BetfairRunnerImport
    {
        public long SelectionId { get; set; }
        public string? Name { get; set; }
        public string? Status { get; set; }
        public int? SortPriority { get; set; }
        public decimal? Bsp { get; set; }
        public decimal? LastTradedPrice { get; set; }
        /// <summary>
        /// Last traded price at or before the pre-off anchor cutoff. The
        /// importer computes the cutoff from the market suspend/off time.
        /// </summary>
        public decimal? MarketAnchorPrice { get; set; }
        /// <summary>UTC timestamp of <see cref="MarketAnchorPrice"/>.</summary>
        public DateTime? MarketAnchorCapturedUtc { get; set; }
        public decimal? PreOffHigh { get; set; }
        public decimal? PreOffLow { get; set; }
        public decimal? LastTradedT60 { get; set; }
        public decimal? LastTradedT30 { get; set; }
        public decimal? LastTradedT15 { get; set; }
        public decimal? LastTradedT5 { get; set; }
        /// <summary>
        /// In-memory traded volume used to derive the market's total matched
        /// amount. It is not persisted per runner.
        /// </summary>
        public decimal? TradedVolume { get; set; }
        public decimal? ProjectedSp { get; set; }
        public decimal? BestBackPrice { get; set; }
        public decimal? BestBackSize { get; set; }
        public decimal? BestLayPrice { get; set; }
        public decimal? BestLaySize { get; set; }
        /// <summary>
        /// Time-aligned ADVANCED/PRO book observations used by the importer
        /// to persist T-60/30/15/5 snapshots into MarketBookSnapshot.
        /// </summary>
        public List<BetfairRunnerBookSnapshot> BookSnapshots { get; } = new();
    }

    public sealed class BetfairRunnerBookSnapshot
    {
        public DateTime CapturedUtc { get; set; }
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
        public decimal? ProjectedSp { get; set; }
    }

    public sealed record BetfairImportSummary(
        int FilesRead,
        int MarketsRead,
        int MarketsMatched,
        int RunnersMatched,
        int MarketsSkipped,
        int LinesRead);
}
