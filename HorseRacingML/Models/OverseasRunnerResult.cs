using System;

namespace HorseRacingML.Models
{
    /// <summary>
    /// One overseas past-performance run imported for a horse that may run in
    /// the UK or Ireland. These rows are history only: they are never used as
    /// training examples, and only runs strictly before a target race can
    /// contribute to that race's features.
    /// </summary>
    public class OverseasRunnerResult
    {
        public long OverseasRunnerResultId { get; set; }
        public int HorseId { get; set; }
        public string Source { get; set; } = "OverseasCsv";
        public string? SourceRaceId { get; set; }
        public string? SourceRunnerId { get; set; }
        public string? HorseName { get; set; }
        public string Country { get; set; } = string.Empty;
        public DateTime RaceDate { get; set; }
        public string? CourseName { get; set; }
        public string? RaceType { get; set; }
        public string? Surface { get; set; }
        public string? Going { get; set; }
        public int? DistanceYards { get; set; }
        public byte? FinishPos { get; set; }
        public byte? RunnerCount { get; set; }
        public string? OutcomeCode { get; set; }
        public decimal? DistanceBeatenLengths { get; set; }
        public short? OfficialRating { get; set; }
        public byte? Age { get; set; }
        public byte? WeightLbs { get; set; }
        public string ImportKey { get; set; } = string.Empty;
        public DateTime? IngestedUtc { get; set; }
        public DateTime? UpdatedUtc { get; set; }
    }
}
