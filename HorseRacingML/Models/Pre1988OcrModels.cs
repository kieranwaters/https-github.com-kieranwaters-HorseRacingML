namespace HorseRacingML.Models
{
    /// <summary>
    /// A public-domain OCR document (for example an Internet Archive Racing
    /// Calendar or Ruff's Guide volume) kept in staging before any manual or
    /// supervised promotion into the modern Race/RunnerResult tables.
    /// </summary>
    public sealed class Pre1988OcrDocument
    {
        public string Provider { get; set; } = "InternetArchive";
        public string Identifier { get; set; } = string.Empty;
        public string? Title { get; set; }
        public int? SourceYear { get; set; }
        public string? SourceUrl { get; set; }
        public string? OcrUrl { get; set; }
        public string? Rights { get; set; }
        public string OcrText { get; set; } = string.Empty;
        public string ContentHash { get; set; } = string.Empty;
    }

    public sealed class Pre1988OcrRaceCandidate
    {
        public int Sequence { get; set; }
        public string? MeetingName { get; set; }
        public DateTime? MeetingDate { get; set; }
        public string? RaceTitle { get; set; }
        public string? DistanceText { get; set; }
        public int StartLine { get; set; }
        public int EndLine { get; set; }
        public int Confidence { get; set; }
        public string RawText { get; set; } = string.Empty;
        public List<Pre1988OcrRunnerCandidate> Runners { get; set; } = new();
    }

    public sealed class Pre1988OcrRunnerCandidate
    {
        public int Sequence { get; set; }
        public string? HorseName { get; set; }
        public string? NormalizedHorseName { get; set; }
        public string? OwnerName { get; set; }
        public string? JockeyName { get; set; }
        public string? AgeText { get; set; }
        public string? WeightText { get; set; }
        public int? FinishPosition { get; set; }
        public string RawLine { get; set; } = string.Empty;
        public int LineNumber { get; set; }
        public int Confidence { get; set; }
    }

    public sealed class Pre1988OcrParseResult
    {
        public int LinesScanned { get; set; }
        public List<Pre1988OcrRaceCandidate> Races { get; set; } = new();
        public int RunnerCount => Races.Sum(race => race.Runners.Count);
    }

    public sealed class Pre1988OcrSaveResult
    {
        public long OcrSourceId { get; set; }
        public int RacesInserted { get; set; }
        public int RunnersInserted { get; set; }
    }

    // Read models for the staging-to-cleaned pass. They mirror the staging
    // tables so the cleaner can be tested without a database connection.
    public sealed class Pre1988StagedSource
    {
        public long OcrSourceId { get; set; }
        public string Provider { get; set; } = string.Empty;
        public string Identifier { get; set; } = string.Empty;
        public string? Title { get; set; }
        public int? SourceYear { get; set; }
        public string? Rights { get; set; }
    }

    public sealed class Pre1988StagedRace
    {
        public long OcrRaceCandidateId { get; set; }
        public long OcrSourceId { get; set; }
        public int SequenceNo { get; set; }
        public string? MeetingName { get; set; }
        public DateTime? MeetingDate { get; set; }
        public string? RaceTitle { get; set; }
        public string? DistanceText { get; set; }
        public int StartLine { get; set; }
        public int EndLine { get; set; }
        public int Confidence { get; set; }
        public string? RawText { get; set; }
    }

    public sealed class Pre1988StagedRunner
    {
        public long OcrRunnerCandidateId { get; set; }
        public long OcrRaceCandidateId { get; set; }
        public int SequenceNo { get; set; }
        public string? HorseName { get; set; }
        public string? NormalizedHorseName { get; set; }
        public string? OwnerName { get; set; }
        public string? JockeyName { get; set; }
        public string? AgeText { get; set; }
        public string? WeightText { get; set; }
        public int? FinishPosition { get; set; }
        public string? RawLine { get; set; }
        public int LineNumber { get; set; }
        public int Confidence { get; set; }
    }

    public sealed class Pre1988CleanRaceRecord
    {
        public long OcrRaceCandidateId { get; set; }
        public long OcrSourceId { get; set; }
        public string SourceIdentifier { get; set; } = string.Empty;
        public int? SourceYear { get; set; }
        public string MeetingName { get; set; } = string.Empty;
        public string? OriginalMeetingName { get; set; }
        public DateTime? MeetingDate { get; set; }
        public bool DateAccepted { get; set; }
        public string RaceTitle { get; set; } = string.Empty;
        public string? OriginalRaceTitle { get; set; }
        public string? DistanceText { get; set; }
        public int StartLine { get; set; }
        public int EndLine { get; set; }
        public int RunnerCount { get; set; }
        public int NamedRunnerCount { get; set; }
        public int PositionedRunnerCount { get; set; }
        public bool HasPositionConflict { get; set; }
        public string QualityTier { get; set; } = "C";
        public int QualityScore { get; set; }
        public int SourceConfidence { get; set; }
        public List<Pre1988CleanRunnerRecord> Runners { get; set; } = new();
    }

    public sealed class Pre1988CleanRunnerRecord
    {
        public long OcrRunnerCandidateId { get; set; }
        public int SequenceNo { get; set; }
        public string HorseName { get; set; } = string.Empty;
        public string NormalizedHorseName { get; set; } = string.Empty;
        public int HistoricalHorseOrdinal { get; set; }
        public string? OwnerName { get; set; }
        public string? JockeyName { get; set; }
        public int? AgeYears { get; set; }
        public string? WeightText { get; set; }
        public int? FinishPosition { get; set; }
        public int? OriginalFinishPosition { get; set; }
        public bool IsFinishPositionTrusted { get; set; }
        public string FinishPositionStatus { get; set; } = "Missing";
        public string? RawLine { get; set; }
        public int LineNumber { get; set; }
        public int SourceConfidence { get; set; }
    }

    /// <summary>
    /// A synthetic historical horse identity resolved from cleaned OCR names.
    /// It never links to modern Horse rows by name; identities are clustered
    /// by name plus plausible career continuity, owner and age constraints.
    /// </summary>
    public sealed class Pre1988HistoricalHorseRecord
    {
        public int Ordinal { get; set; }
        public string IdentityKey { get; set; } = string.Empty;
        public string HorseName { get; set; } = string.Empty;
        public string NormalizedHorseName { get; set; } = string.Empty;
        public string? PrimaryOwnerName { get; set; }
        public DateTime? FirstRaceDate { get; set; }
        public DateTime? LastRaceDate { get; set; }
        public int? BirthYearEstimate { get; set; }
        public int RaceCount { get; set; }
        public int WinCount { get; set; }
    }

    public sealed class Pre1988CleanResult
    {
        public int SourcesLoaded { get; set; }
        public int SourcesEligible { get; set; }
        public int SourcesExcluded { get; set; }
        public int RaceCandidatesLoaded { get; set; }
        public int RunnerCandidatesLoaded { get; set; }
        public int RacesCleanBeforeDedup { get; set; }
        public int RacesDuplicateRemoved { get; set; }
        public int RacesEligibleAfterDedup => RacesCleanBeforeDedup - RacesDuplicateRemoved;
        public int RunnersClean { get; set; }
        public int RunnersDropped { get; set; }
        public int RacesDroppedSource { get; set; }
        public int RacesDroppedTitle { get; set; }
        public int RacesDroppedTooFewNamedRunners { get; set; }
        public int RacesDroppedNoPosition { get; set; }
        public int RunnersDuplicateNameRemoved { get; set; }
        public int DatesRejected { get; set; }
        public int PositionConflicts { get; set; }
        public int InvalidFinishPositions { get; set; }
        public int HistoricalHorseIdentities => HistoricalHorses.Count;
        public List<string> ExcludedSourceNotes { get; set; } = new();
        public List<Pre1988CleanRaceRecord> Races { get; set; } = new();
        public List<Pre1988HistoricalHorseRecord> HistoricalHorses { get; set; } = new();
    }
}
