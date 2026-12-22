using System;
using System.Collections.Generic;

namespace HorseRacingML.Models
{
    public sealed class HriRaceLink
    {
        public string MeetingKey { get; set; } = string.Empty;
        public string RaceKey { get; set; } = string.Empty;
        public string CourseName { get; set; } = string.Empty;
        public string? RaceTimeText { get; set; }
        public string? RaceTitle { get; set; }
        public string Url { get; set; } = string.Empty;
    }

    public sealed class HriRunnerEntry
    {
        public string HorseName { get; set; } = string.Empty;
        public long? SourceHorseId { get; set; }
        public byte? ClothNumber { get; set; }
        public byte? Draw { get; set; }
        public byte? Age { get; set; }
        public string? Sex { get; set; }
        public string? Colour { get; set; }
        public string? TrainerName { get; set; }
        public string? JockeyName { get; set; }
        public string? OwnerName { get; set; }
        public short? WeightLbs { get; set; }
        public string? WeightText { get; set; }
        public short? OfficialRating { get; set; }
        public string? HeadgearCode { get; set; }
        public string? HeadgearDescription { get; set; }
        public bool IsNonRunner { get; set; }
        public string? NonRunnerReason { get; set; }
        public string? Form { get; set; }
    }

    public sealed class HriRacecardDetails
    {
        public string MeetingKey { get; set; } = string.Empty;
        public string RaceKey { get; set; } = string.Empty;
        public string CourseName { get; set; } = string.Empty;
        public DateTime FixtureDate { get; set; }
        public TimeSpan? RaceTime { get; set; }
        public string? RaceName { get; set; }
        public string? RaceType { get; set; }
        public string? Surface { get; set; }
        public byte? RaceClass { get; set; }
        public string? AgeLimit { get; set; }
        public int? DistanceYards { get; set; }
        public string? DistanceText { get; set; }
        public decimal? PrizeAmount { get; set; }
        public string? GoingText { get; set; }
        public string? StageText { get; set; }
        public List<HriRunnerEntry> Runners { get; set; } = new();
    }

    public sealed class IhrbGroundUpdate
    {
        public string CourseName { get; set; } = string.Empty;
        public string? FixtureDateText { get; set; }
        public DateTime? FixtureDate { get; set; }
        public DateTime? SourceTimestamp { get; set; }
        public string Text { get; set; } = string.Empty;
        public string? GoingText { get; set; }
        public string? Rails { get; set; }
        public string? Stalls { get; set; }
        public string? Watering { get; set; }
        public string? Weather { get; set; }
        public string? InspectionText { get; set; }
        public bool Abandoned { get; set; }
        public string? AbandonmentText { get; set; }
    }

    public sealed class HriCaptureSummary
    {
        public int DatesProcessed { get; set; }
        public int MeetingsProcessed { get; set; }
        public int RacecardsRead { get; set; }
        public int RacecardSnapshotsInserted { get; set; }
        public int RacecardSnapshotsUnchanged { get; set; }
        public int RunnerSnapshotsInserted { get; set; }
        public int NonRunnerEventsTouched { get; set; }
        public int ConditionSnapshotsInserted { get; set; }
        public int ConditionSnapshotsUnchanged { get; set; }
        public int GroundUpdatesRead { get; set; }
        public int Warnings { get; set; }
    }
}
