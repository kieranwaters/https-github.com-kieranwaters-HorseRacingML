using System;

namespace HorseRacingML.Models
{
    public sealed class BhaStewardReportInfo
    {
        public int FixtureId { get; set; }
        public int FixtureYear { get; set; }
        public DateTime ReportDate { get; set; }
        public string CourseName { get; set; } = string.Empty;
        public string? PdfReportUrl { get; set; }
        public string? AbandonedReason { get; set; }
        public string? FixtureComments { get; set; }
        public string? EnquiryHtml { get; set; }
    }

    public sealed class TattersallsSaleInfo
    {
        public string Source { get; set; } = "Tattersalls";
        public string? SaleCode { get; set; }
        public string? LotNumber { get; set; }
        public string HorseName { get; set; } = string.Empty;
        public string? Type { get; set; }
        public string? Consignor { get; set; }
        public string? Purchaser { get; set; }
        public decimal? Price { get; set; }
        public string? Currency { get; set; }
        public string? SourceUrl { get; set; }
        public string? RawText { get; set; }
    }
}
