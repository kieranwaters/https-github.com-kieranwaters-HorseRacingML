using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Xunit;

namespace HorseRacingML.Tests
{
    public class Pre1988OcrCleanerTests
    {
        [Theory]
        [InlineData("Monday, May the 30th.- The Tibbersley Hunters' Plate of 22 sov.; entrance 2 sov.; two miles.",
            "The Tibbersley Hunters' Plate")]
        [InlineData("The Prince of Wales's (Handicap) Plate of 50L. for all ages.",
            "The Prince of Wales's (Handicap) Plate")]
        [InlineData("His Majesty's Plate of lOOgs, granted to the Hunt.",
            "His Majesty's Plate")]
        [InlineData("The Craven Stakes of", "The Craven Stakes")]
        [InlineData("WEDNSsDAr.- The Elford Hunters* Plate", "The Elford Hunters Plate")]
        [InlineData("The Queen *s Plate of 100 sov.", "The Queen's Plate")]
        [InlineData("A Selling Steeple Chase of. 150 soy", "A Selling Steeple Chase")]
        public void CleanRaceTitleNormalisesTitlesAndConditions(string raw, string expected)
        {
            var cleaned = Pre1988OcrCleaner.CleanRaceTitle(raw);

            Assert.True(cleaned.IsUsable);
            Assert.Equal(expected, cleaned.Title);
        }

        [Theory]
        [InlineData("Back his Stake.- T. Y. C. (72 Subscribers.)")]
        [InlineData("Neyer won a hurdle race or steeple chase")]
        [InlineData("second horse saved his stake.")]
        [InlineData("Purse (26 subscribers)")]
        [InlineData("4tb . maiden horses at the time of naming allowed")]
        [InlineData(null)]
        public void CleanRaceTitleRejectsProseAndConditionFragments(string? raw)
        {
            var cleaned = Pre1988OcrCleaner.CleanRaceTitle(raw);

            Assert.False(cleaned.IsUsable);
        }

        [Theory]
        [InlineData("br", null)]
        [InlineData("ch", null)]
        [InlineData("Bay", null)]
        [InlineData("Top Sawyer", "Top Sawyer")]
        [InlineData("Bay Barton", "Bay Barton")]
        [InlineData("Mai^ of Kent", "Mai of Kent")]
        [InlineData("Horse 2", null)]
        [InlineData("Mr Smith", null)]
        public void CleanHorseNameRejectsOcrColourNoiseButKeepsRealNames(string? raw, string? expected)
        {
            Assert.Equal(expected, Pre1988OcrCleaner.CleanHorseName(raw));
        }

        [Fact]
        public void CleanerExcludesNonTargetSourcesAndDeduplicatesRaces()
        {
            var sources = new List<Pre1988StagedSource>
            {
                new() { OcrSourceId = 1, Identifier = "racingcalendar01londgoog", Title = "The Racing Calendar", SourceYear = 1884 },
                new() { OcrSourceId = 2, Identifier = "racingcalendar99londgoog", Title = "The Racing Calendar", SourceYear = 1884 },
                new() { OcrSourceId = 3, Identifier = "calendrierdesco01unkngoog", Title = "Calendrier des courses de chevaux", SourceYear = 1839 },
                new() { OcrSourceId = 4, Identifier = "nslm-the-american-racing-calendar-for-1839", Title = "The American Racing Calendar for 1839", SourceYear = 1905 },
                new() { OcrSourceId = 5, Identifier = "bwb_KV-262-302", Title = "The History of the Racing Calendar and Stud-Book", SourceYear = 1926 }
            };
            var races = new List<Pre1988StagedRace>
            {
                new() { OcrRaceCandidateId = 10, OcrSourceId = 1, MeetingName = "Newmarket", MeetingDate = new DateTime(1884, 4, 10), RaceTitle = "Monday, The Trial Stakes of 50 sov. each.", Confidence = 85 },
                new() { OcrRaceCandidateId = 11, OcrSourceId = 2, MeetingName = "Newmarket", MeetingDate = new DateTime(1884, 4, 10), RaceTitle = "The Trial Stakes.", Confidence = 85 },
                new() { OcrRaceCandidateId = 12, OcrSourceId = 3, MeetingName = "Paris", MeetingDate = new DateTime(1838, 5, 1), RaceTitle = "The French Plate", Confidence = 85 },
                new() { OcrRaceCandidateId = 13, OcrSourceId = 1, MeetingName = "York", MeetingDate = new DateTime(1700, 5, 1), RaceTitle = "The York Stakes", Confidence = 80 }
            };
            var runnersByRace = new Dictionary<long, List<Pre1988StagedRunner>>
            {
                [10] = new()
                {
                    new() { OcrRunnerCandidateId = 100, OcrRaceCandidateId = 10, SequenceNo = 1, HorseName = "Top Sawyer", OwnerName = "Mr Blight", FinishPosition = 1, Confidence = 85 },
                    new() { OcrRunnerCandidateId = 101, OcrRaceCandidateId = 10, SequenceNo = 2, HorseName = "Friar Bacon", OwnerName = "Sir J. Byng", FinishPosition = 2, Confidence = 85 },
                    new() { OcrRunnerCandidateId = 102, OcrRaceCandidateId = 10, SequenceNo = 3, HorseName = "Top Sawyer", OwnerName = "Mr Blight", FinishPosition = null, Confidence = 70 }
                },
                [11] = new()
                {
                    new() { OcrRunnerCandidateId = 110, OcrRaceCandidateId = 11, SequenceNo = 1, HorseName = "Top Sawyer", OwnerName = "Mr Blight", FinishPosition = 1, Confidence = 85 },
                    new() { OcrRunnerCandidateId = 111, OcrRaceCandidateId = 11, SequenceNo = 2, HorseName = "Friar Bacon", OwnerName = "Sir J. Byng", FinishPosition = 2, Confidence = 85 }
                },
                [12] = new()
                {
                    new() { OcrRunnerCandidateId = 120, OcrRaceCandidateId = 12, SequenceNo = 1, HorseName = "French Horse", FinishPosition = 1, Confidence = 85 },
                    new() { OcrRunnerCandidateId = 121, OcrRaceCandidateId = 12, SequenceNo = 2, HorseName = "Another Horse", FinishPosition = 2, Confidence = 85 }
                },
                [13] = new()
                {
                    new() { OcrRunnerCandidateId = 130, OcrRaceCandidateId = 13, SequenceNo = 1, HorseName = "York Winner", FinishPosition = 1, Confidence = 85 },
                    new() { OcrRunnerCandidateId = 131, OcrRaceCandidateId = 13, SequenceNo = 2, HorseName = "York Second", FinishPosition = 2, Confidence = 85 }
                }
            };

            var result = new Pre1988OcrCleaner().Clean(sources, races, runnersByRace);

            Assert.Equal(3, result.SourcesExcluded);
            Assert.Equal(2, result.SourcesEligible);
            Assert.Equal(1, result.RacesDroppedSource);
            Assert.Equal(1, result.RacesDuplicateRemoved);
            Assert.Equal(1, result.RunnersDuplicateNameRemoved);
            Assert.Equal(1, result.DatesRejected);
            Assert.Equal(2, result.Races.Count);

            var trial = result.Races.Single(race => race.RaceTitle == "The Trial Stakes");
            Assert.Equal("Newmarket", trial.MeetingName);
            Assert.Equal(new DateTime(1884, 4, 10), trial.MeetingDate);
            Assert.Equal("A", trial.QualityTier);
            Assert.Equal(2, trial.NamedRunnerCount);
            Assert.Equal(2, trial.PositionedRunnerCount);
            Assert.Equal(2, trial.Runners.Count);
            Assert.Contains(trial.Runners, runner => runner.HorseName == "Top Sawyer" && runner.FinishPosition == 1);

            var york = result.Races.Single(race => race.RaceTitle == "The York Stakes");
            Assert.Null(york.MeetingDate);
            Assert.False(york.DateAccepted);
        }

        [Fact]
        public void CleanerNullsDuplicateFinishPositionsAndDropsUnpositionedRace()
        {
            var sources = new List<Pre1988StagedSource>
            {
                new() { OcrSourceId = 1, Identifier = "calendar", Title = "Racing Calendar", SourceYear = 1880 }
            };
            var races = new List<Pre1988StagedRace>
            {
                new() { OcrRaceCandidateId = 20, OcrSourceId = 1, MeetingName = "Newmarket", RaceTitle = "The Plate", Confidence = 85 }
            };
            var runners = new Dictionary<long, List<Pre1988StagedRunner>>
            {
                [20] = new()
                {
                    new() { OcrRunnerCandidateId = 200, OcrRaceCandidateId = 20, SequenceNo = 1, HorseName = "Alpha", FinishPosition = 1, Confidence = 85 },
                    new() { OcrRunnerCandidateId = 201, OcrRaceCandidateId = 20, SequenceNo = 2, HorseName = "Beta", FinishPosition = 1, Confidence = 85 }
                }
            };

            var result = new Pre1988OcrCleaner().Clean(sources, races, runners);

            Assert.Equal(1, result.PositionConflicts);
            Assert.Equal(1, result.RacesDroppedNoPosition);
            Assert.Empty(result.Races);
        }
    }
}
