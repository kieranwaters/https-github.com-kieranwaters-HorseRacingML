using System;
using System.Collections.Generic;

namespace HorseRacingML.Models
{
    /// <summary>
    /// Parsed fixture summary from the BHA public fixture list (/fixtures).
    /// </summary>
    public sealed class BhaFixtureInfo
    {
        public int FixtureId { get; set; }
        public int FixtureYear { get; set; }
        public DateTime FixtureDate { get; set; }
        public int? MeetingId { get; set; }
        public int? SourceCourseId { get; set; }
        public string? CourseName { get; set; }
        public string? FixtureType { get; set; }
        public string? RacingTrackType { get; set; }
        public string? GoingText { get; set; }
        public string? Rails { get; set; }
        public string? Stalls { get; set; }
        public string? Weather { get; set; }
        public string? Other { get; set; }
        public int? NumberOfRaces { get; set; }
        public DateTime? FirstRaceLocal { get; set; }
    }

    public sealed class BhaConditionsInfo
    {
        public string? GroundText { get; set; }
        public string? GroundComment { get; set; }
        public string? ConditionInPlacesText { get; set; }
        public double? GoingStick { get; set; }
        public DateTime? GoingStickUpdatedAt { get; set; }
        public string? GoingStickComment { get; set; }
        public string? Rails { get; set; }
        public string? Stalls { get; set; }
        public string? Weather { get; set; }
        public string? WeatherComment { get; set; }
        public string? Other { get; set; }
        public string? InspectionStatus { get; set; }
        public string? InspectionComment { get; set; }
        public string? PreCautionary { get; set; }
        public string? WateringStatus { get; set; }
        public string? Watering { get; set; }
        public bool Abandoned { get; set; }
        public string? AbandonmentText { get; set; }
        public string? LowSunProvision { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    public sealed class BhaTrackConditionInfo
    {
        public int? TrackId { get; set; }
        public string? RaceType { get; set; }
        public string? SubTrack { get; set; }
        public string? SubCourse { get; set; }
        public string? GroundText { get; set; }
        public string? GroundComment { get; set; }
        public string? ConditionInPlacesText { get; set; }
        public double? GoingStick { get; set; }
        public DateTime? GoingStickUpdatedAt { get; set; }
        public string? GoingStickComment { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    public sealed class BhaConditionHistoryInfo
    {
        public DateTime? SourceTimestamp { get; set; }
        public string? TrackType { get; set; }
        public BhaConditionsInfo Conditions { get; set; } = new();
        public List<BhaTrackConditionInfo> Tracks { get; set; } = new();
    }

    public sealed class BhaGoingInfo
    {
        public int FixtureId { get; set; }
        public int FixtureYear { get; set; }
        public DateTime? FixtureDate { get; set; }
        public int? SourceCourseId { get; set; }
        public string? FixtureType { get; set; }
        public BhaConditionsInfo Conditions { get; set; } = new();
        public List<BhaTrackConditionInfo> Tracks { get; set; } = new();
        public List<BhaConditionHistoryInfo> History { get; set; } = new();
    }

    public sealed class BhaRaceInfo
    {
        public int RaceId { get; set; }
        public int YearOfRace { get; set; }
        public int DivisionSequence { get; set; }
        public DateTime RaceDate { get; set; }
        public TimeSpan? RaceTime { get; set; }
        public string? RaceName { get; set; }
        public string? RaceType { get; set; }
        public string? RaceCriteriaRaceType { get; set; }
        public string? AgeLimit { get; set; }
        public string? RatingBand { get; set; }
        public byte? RaceClass { get; set; }
        public int? DistanceValue { get; set; }
        public string? DistanceText { get; set; }
        public string? RawDistanceText { get; set; }
        public int? DistanceChange { get; set; }
        public string? DistanceChangeText { get; set; }
        public decimal? PrizeAmount { get; set; }
        public string? PrizeCurrency { get; set; }
        public string? GoingText { get; set; }
        public string? Surface { get; set; }
        public bool Abandoned { get; set; }
    }

    public sealed class BhaEntryInfo
    {
        public int RaceId { get; set; }
        public int YearOfRace { get; set; }
        public int DivisionSequence { get; set; }
        public long? AnimalId { get; set; }
        public string? RacehorseName { get; set; }
        public int? AgeYears { get; set; }
        public int? ClothNumber { get; set; }
        public int? DrawnStall { get; set; }
        public int? ReserveNumber { get; set; }
        public int? BhaRating { get; set; }
        public string? WeightValue { get; set; }
        public string? WeightText { get; set; }
        public int? PenaltyValue { get; set; }
        public string? SexType { get; set; }
        public string? NonRunnerDeclaredReason { get; set; }
        public string? NonRunnerDeclaredDate { get; set; }
        public string? NonRunnerDeclaredTime { get; set; }
        public int? RunnerFlag { get; set; }
        public string? Status { get; set; }
        public string? EntryStatus { get; set; }
        public long? JockeyId { get; set; }
        public string? JockeyName { get; set; }
        public int? JockeyClaiming { get; set; }
        public long? TrainerId { get; set; }
        public string? TrainerName { get; set; }
        public string? HeadGearWearingCode { get; set; }
        public string? HeadGearDescription { get; set; }
        public string? HeadGearAbbreviation { get; set; }
        public bool? WindSurgeryFirstRun { get; set; }
        public bool? CourseWinner { get; set; }
        public bool? DistanceWinner { get; set; }
    }

    public sealed class BhaNonRunnerInfo
    {
        public string? HorseName { get; set; }
        public string? DeclaredDate { get; set; }
        public string? DeclaredTime { get; set; }
        public string? DeclaredReason { get; set; }
        public DateTime? DeclaredAt { get; set; }
    }

    public sealed class BhaNonRunnerRaceInfo
    {
        public string? RaceTitle { get; set; }
        public DateTime? RaceDate { get; set; }
        public TimeSpan? RaceTime { get; set; }
        public List<BhaNonRunnerInfo> NonRunners { get; set; } = new();
    }

    /// <summary>
    /// One version of a fixture's official going / course configuration.
    /// Repeated identical captures only advance LastObservedUtc.
    /// </summary>
    public sealed class CourseConditionSnapshot
    {
        public long ConditionSnapshotId { get; set; }
        public int FixtureYear { get; set; }
        public int FixtureId { get; set; }
        public short? CourseId { get; set; }
        public string? CourseName { get; set; }
        public DateTime FixtureDate { get; set; }
        public string? FixtureType { get; set; }
        public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastObservedUtc { get; set; } = DateTime.UtcNow;
        public string? OfficialGoing { get; set; }
        public string? GroundText { get; set; }
        public double? GoingStick { get; set; }
        public DateTime? GoingStickUpdatedAt { get; set; }
        public string? GoingStickComment { get; set; }
        public string? Rails { get; set; }
        public string? Stalls { get; set; }
        public string? WateringStatus { get; set; }
        public string? Watering { get; set; }
        public string? Weather { get; set; }
        public string? InspectionStatus { get; set; }
        public string? InspectionText { get; set; }
        public string? OtherText { get; set; }
        public bool Abandoned { get; set; }
        public string? AbandonmentText { get; set; }
        public string? LowSunProvision { get; set; }
        public DateTime? SourceUpdatedAt { get; set; }
        public string Source { get; set; } = "BHA";
        public string ContentHash { get; set; } = string.Empty;
        public List<CourseConditionTrackSnapshot> Tracks { get; set; } = new();
        public List<CourseConditionHistoryEntry> History { get; set; } = new();
    }

    public sealed class CourseConditionTrackSnapshot
    {
        public long TrackSnapshotId { get; set; }
        public long ConditionSnapshotId { get; set; }
        public int? SourceTrackId { get; set; }
        public string? RaceType { get; set; }
        public string? SubTrack { get; set; }
        public string? SubCourse { get; set; }
        public string? GroundText { get; set; }
        public string? ConditionInPlacesText { get; set; }
        public double? GoingStick { get; set; }
        public DateTime? GoingStickUpdatedAt { get; set; }
        public string? GoingStickComment { get; set; }
        public string? GroundComment { get; set; }
        public DateTime? SourceUpdatedAt { get; set; }
    }

    public sealed class CourseConditionHistoryEntry
    {
        public long ConditionHistoryId { get; set; }
        public int FixtureYear { get; set; }
        public int FixtureId { get; set; }
        public short? CourseId { get; set; }
        public string? CourseName { get; set; }
        public DateTime? FixtureDate { get; set; }
        public DateTime? SourceTimestamp { get; set; }
        public string? TrackType { get; set; }
        public string? GroundText { get; set; }
        public string? ConditionInPlacesText { get; set; }
        public double? GoingStick { get; set; }
        public DateTime? GoingStickUpdatedAt { get; set; }
        public string? GoingStickComment { get; set; }
        public string? GroundComment { get; set; }
        public string? Rails { get; set; }
        public string? Stalls { get; set; }
        public string? WateringStatus { get; set; }
        public string? Watering { get; set; }
        public string? Weather { get; set; }
        public bool Abandoned { get; set; }
        public string? AbandonmentText { get; set; }
        public string? TracksJson { get; set; }
        public string ContentHash { get; set; } = string.Empty;
        public DateTime FetchedUtc { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// One version of a race's declared racecard, captured at a point in time.
    /// </summary>
    public sealed class RacecardSnapshot
    {
        public long RacecardSnapshotId { get; set; }
        public int FixtureYear { get; set; }
        public int FixtureId { get; set; }
        public int SourceRaceId { get; set; }
        public short DivisionSequence { get; set; }
        public int? RaceId { get; set; }
        public short? CourseId { get; set; }
        public string? CourseName { get; set; }
        public DateTime FixtureDate { get; set; }
        public TimeSpan? RaceTime { get; set; }
        public string? RaceName { get; set; }
        public string? RaceType { get; set; }
        public string? Surface { get; set; }
        public byte? RaceClass { get; set; }
        public string? AgeLimit { get; set; }
        public int? DistanceYards { get; set; }
        public string? DistanceText { get; set; }
        public int? DistanceChangeYards { get; set; }
        public string? DistanceChangeText { get; set; }
        public string? GoingText { get; set; }
        public string? TrackConditionText { get; set; }
        public double? TrackGoingStick { get; set; }
        public DateTime? TrackGoingStickUpdatedAt { get; set; }
        public decimal? PrizeAmount { get; set; }
        public string? PrizeCurrency { get; set; }
        public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastObservedUtc { get; set; } = DateTime.UtcNow;
        public string Source { get; set; } = "BHA";
        public string ContentHash { get; set; } = string.Empty;
        public List<RacecardRunnerSnapshot> Runners { get; set; } = new();
        public List<NonRunnerEvent> NonRunnerEvents { get; set; } = new();

        public string SourceRaceKey => $"{FixtureYear}:{SourceRaceId}:{DivisionSequence}";
    }

    public sealed class RacecardRunnerSnapshot
    {
        public long RunnerSnapshotId { get; set; }
        public long RacecardSnapshotId { get; set; }
        public long? SourceAnimalId { get; set; }
        public int? HorseId { get; set; }
        public string? SourceHorseName { get; set; }
        public string HorseName { get; set; } = string.Empty;
        public byte? ClothNumber { get; set; }
        public byte? Draw { get; set; }
        public byte? Age { get; set; }
        public string? Sex { get; set; }
        public long? SourceTrainerId { get; set; }
        public short? TrainerId { get; set; }
        public string? TrainerName { get; set; }
        public long? SourceJockeyId { get; set; }
        public short? JockeyId { get; set; }
        public string? JockeyName { get; set; }
        public short? WeightLbs { get; set; }
        public string? WeightText { get; set; }
        public byte? JockeyClaimLbs { get; set; }
        public short? PenaltyLbs { get; set; }
        public short? OfficialRating { get; set; }
        public string? HeadgearCode { get; set; }
        public string? HeadgearDescription { get; set; }
        public string? HeadgearAbbreviation { get; set; }
        public bool? WindSurgeryFirstRun { get; set; }
        public bool IsReserve { get; set; }
        public byte? ReserveNumber { get; set; }
        public string? RunnerStatus { get; set; }
        public string? EntryStatus { get; set; }
        public bool IsNonRunner { get; set; }
        public string? NonRunnerReason { get; set; }
        public DateTime? NonRunnerDeclaredAt { get; set; }
        public bool? IsCourseWinner { get; set; }
        public bool? IsDistanceWinner { get; set; }
    }

    public sealed class NonRunnerEvent
    {
        public long NonRunnerEventId { get; set; }
        public string Source { get; set; } = "BHA";
        public string RaceKey { get; set; } = string.Empty;
        public string RunnerKey { get; set; } = string.Empty;
        public int FixtureYear { get; set; }
        public int FixtureId { get; set; }
        public int? SourceRaceId { get; set; }
        public short? DivisionSequence { get; set; }
        public DateTime? FixtureDate { get; set; }
        public string? CourseName { get; set; }
        public TimeSpan? ScheduledOff { get; set; }
        public string? RaceTitle { get; set; }
        public long? SourceAnimalId { get; set; }
        public string HorseName { get; set; } = string.Empty;
        public string NormalizedHorseName { get; set; } = string.Empty;
        public byte? ClothNumber { get; set; }
        public byte? Draw { get; set; }
        public string? Reason { get; set; }
        public DateTime? DeclaredAt { get; set; }
        public DateTime FirstObservedUtc { get; set; } = DateTime.UtcNow;
        public DateTime LastObservedUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class BhaRacecardIngestionSummary
    {
        public int DatesProcessed { get; set; }
        public int FixturesProcessed { get; set; }
        public int FixturesSkipped { get; set; }
        public int ConditionSnapshotsInserted { get; set; }
        public int ConditionSnapshotsUnchanged { get; set; }
        public int ConditionHistoryInserted { get; set; }
        public int RacecardSnapshotsInserted { get; set; }
        public int RacecardSnapshotsUnchanged { get; set; }
        public int RunnerSnapshotsInserted { get; set; }
        public int NonRunnerEventsTouched { get; set; }
        public int Warnings { get; set; }
    }

    public sealed class BhaRacecardStatusCounts
    {
        public int ConditionSnapshots { get; set; }
        public int ConditionHistoryRows { get; set; }
        public int RacecardSnapshots { get; set; }
        public int RunnerSnapshots { get; set; }
        public int NonRunnerEvents { get; set; }
        public int HorseSourceIdentities { get; set; }
        public int LinkedHorseSourceIdentities { get; set; }
    }
}
