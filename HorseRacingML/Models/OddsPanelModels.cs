using System;
using System.Collections.Generic;

namespace HorseRacingML.Models
{
    public sealed class SportingLifeRaceInfo
    {
        public int RaceId { get; set; }
        public string CourseName { get; set; } = string.Empty;
        public string? CountryShortName { get; set; }
        public DateTime RaceDate { get; set; }
        public TimeSpan? RaceTime { get; set; }
        public string? RaceName { get; set; }
        public string? RaceStage { get; set; }
        public string? Going { get; set; }
        public string? RaceClass { get; set; }
        public string? Age { get; set; }
        public string? Distance { get; set; }
        public int? RideCount { get; set; }
    }

    public sealed class SportingLifeBookmakerOdd
    {
        public string BookmakerName { get; set; } = string.Empty;
        public decimal DecimalOdds { get; set; }
        public string? FractionalOdds { get; set; }
        public bool BestOdds { get; set; }
        public string? MarketName { get; set; }
        public string? Outcome { get; set; }
    }

    public sealed class SportingLifeRide
    {
        public int? ClothNumber { get; set; }
        public string? RideStatus { get; set; }
        public string HorseName { get; set; } = string.Empty;
        public int? Age { get; set; }
        public string? Sex { get; set; }
        public int? OfficialRating { get; set; }
        public string? TrainerName { get; set; }
        public string? JockeyName { get; set; }
        public string? WeightText { get; set; }
        public string? Headgear { get; set; }
        public string? Medication { get; set; }
        public int? TimeformStars { get; set; }
        public int? TimeformRating123 { get; set; }
        public List<SportingLifeBookmakerOdd> BookmakerOdds { get; set; } = new();
    }

    public sealed class SportingLifeRacecard
    {
        public int RaceId { get; set; }
        public string CourseName { get; set; } = string.Empty;
        public DateTime RaceDate { get; set; }
        public TimeSpan? RaceTime { get; set; }
        public string? RaceName { get; set; }
        public string? RaceStage { get; set; }
        public string? Going { get; set; }
        public string? RaceClass { get; set; }
        public string? Age { get; set; }
        public string? Distance { get; set; }
        public List<SportingLifeRide> Rides { get; set; } = new();
    }

    public sealed class OddsPanelCaptureSummary
    {
        public int RacesRead { get; set; }
        public int RacesCaptured { get; set; }
        public int OddsRowsInserted { get; set; }
        public int OddsRowsUnchanged { get; set; }
        public int RatingRowsInserted { get; set; }
        public int RatingRowsUnchanged { get; set; }
        public int NonRunnerEventsTouched { get; set; }
        public int Warnings { get; set; }
    }
}
