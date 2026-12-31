using System;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Scraping;
using Xunit;

namespace HorseRacingML.Tests
{
    public class Pre1988OcrParserTests
    {
        [Fact]
        public void ParserExtractsMeetingRaceRunnersAndProvenance()
        {
            const string ocr = """
                NEWMARKET, Tuesday, April 10, 1877.
                The Oatlands Stakes of 50 sov. each, h. ft.
                Mr. O. Powlett's b. c. Figaro, by Haphazard, 5 yrs old, 8st 11lb (W. Scott) 1
                Sir J. Byng's ch. c. Friar Bacon, 4 yrs old, 8st (J. Robinson) 2
                Mr. L. Fox's b. c. Bay Barton, 5 yrs old, 7st 5lb 3
                Even betting on Figaro, 5 to 1 agst Centaur.
                The Plate of 50 sov., one mile.
                Mr. Smith's b. g. Bayard, 4 yrs old, 8st 7lb (J. Jones) 1
                """;

            var result = Pre1988OcrParser.Parse(ocr, 1877);

            Assert.Equal(2, result.Races.Count);
            var first = result.Races[0];
            Assert.Equal("Newmarket", first.MeetingName);
            Assert.Equal(new DateTime(1877, 4, 10), first.MeetingDate);
            Assert.Contains("Oatlands Stakes", first.RaceTitle);
            Assert.Equal(3, first.Runners.Count);
            Assert.True(first.Confidence >= 75);
            Assert.Equal(2, first.StartLine);
            Assert.Equal(6, first.EndLine);
            Assert.Contains("Mr. O. Powlett's", first.RawText);

            var figaro = first.Runners[0];
            Assert.Equal("Figaro", figaro.HorseName);
            Assert.Equal("Mr. O. Powlett", figaro.OwnerName);
            Assert.Equal("W. Scott", figaro.JockeyName);
            Assert.Equal("5 yrs", figaro.AgeText);
            Assert.Equal("8st 11lb", figaro.WeightText);
            Assert.Equal(1, figaro.FinishPosition);
            Assert.Equal(3, figaro.LineNumber);
            Assert.Contains("Figaro", figaro.RawLine);
            Assert.True(figaro.Confidence >= 75);

            var friarBacon = first.Runners[1];
            Assert.Equal("Friar Bacon", friarBacon.HorseName);
            Assert.Equal("Sir J. Byng", friarBacon.OwnerName);
            Assert.Equal("J. Robinson", friarBacon.JockeyName);
            Assert.Equal(2, friarBacon.FinishPosition);

            var bayBarton = first.Runners[2];
            Assert.Equal("Bay Barton", bayBarton.HorseName);
            Assert.Null(bayBarton.JockeyName);
            Assert.Equal(3, bayBarton.FinishPosition);

            var second = result.Races[1];
            Assert.Equal("Newmarket", second.MeetingName);
            Assert.Contains("Plate", second.RaceTitle);
            Assert.Equal("one mile", second.DistanceText, StringComparer.OrdinalIgnoreCase);
            var bayard = Assert.Single(second.Runners);
            Assert.Equal("Bayard", bayard.HorseName);
            Assert.Equal("Mr. Smith", bayard.OwnerName);
            Assert.Equal("J. Jones", bayard.JockeyName);
            Assert.Equal("8st 7lb", bayard.WeightText);
        }

        [Fact]
        public void ParserKeepsUnnamedRunnersAndMessyOcrAsLowConfidenceCandidates()
        {
            const string ocr = """
                NEWMARKET.
                Sweepstakes of 100gs each, h. ft. for colts, 8st 5lb.
                Mr. Rush's b.f. by Pioneer, out of Discord, .... 2
                Mr  O.  PowlettV  br*  cA  Figaro,  by  Haphazard,  5  yn  old,  Sst  llb.-rW.  Scott,..,., *......;...     1
                """;

            var result = Pre1988OcrParser.Parse(ocr, 1823);

            var race = Assert.Single(result.Races);
            Assert.Equal("Newmarket", race.MeetingName);
            Assert.Equal(2, race.Runners.Count);

            var unnamed = race.Runners[0];
            Assert.Null(unnamed.HorseName);
            Assert.Equal("Mr. Rush", unnamed.OwnerName);
            Assert.Equal(2, unnamed.FinishPosition);
            Assert.Contains("by Pioneer", unnamed.RawLine);

            var noisy = race.Runners[1];
            Assert.Equal(1, noisy.FinishPosition);
            Assert.Equal("5 yrs", noisy.AgeText);
            Assert.Contains("PowlettV", noisy.RawLine);
            Assert.InRange(noisy.Confidence, 0, 100);
        }

        [Fact]
        public void ParserStripsColorAndSexAbbreviationsBeforeHorseName()
        {
            const string ocr = """
                NEWMARKET.
                The Trial Stakes of 100 sov.
                Mr Blight's br. g. Top Sawyer, aged, 12st 7lb - Horton 1
                Mr. Bacon's br. f. Wallflower, 4 yrs old, 8st 6lb 2
                Mr. Rush's b.f. by Pioneer, out of Discord, .... 3
                """;

            var result = Pre1988OcrParser.Parse(ocr, 1823);

            var race = Assert.Single(result.Races);
            Assert.Equal(3, race.Runners.Count);
            Assert.Equal("Top Sawyer", race.Runners[0].HorseName);
            Assert.Equal("Wallflower", race.Runners[1].HorseName);
            Assert.Null(race.Runners[2].HorseName);
            Assert.Equal(1, race.Runners[0].FinishPosition);
            Assert.Equal(2, race.Runners[1].FinishPosition);
            Assert.Equal(3, race.Runners[2].FinishPosition);
        }

        [Fact]
        public void ParserReadsMeetingDateWrittenAsMonthTheOrdinalAndOcrIst()
        {
            const string ocr = """
                LEICESTER.
                On Thursday, September the 6th, the Melton Plate of 100 sov.
                Mr. T. Spence's Society, by Strat)iconan, 6 yrs, 12st - owner 1
                Mr. E. Jay's Kempsey, 6 yrs, 15st - Mr. A. Brocklehurst 2
                MANCHESTER.
                TUESDAY, January the Ist, a Handicap Plate of 70 sov.
                Mr. A. Smith's First Run, 5 yrs, 11st (J. Jones) I
                Mr. B. Jones's Second Run, 4 yrs, 10st (W. Smith) 2
                """;

            var result = Pre1988OcrParser.Parse(ocr, 1884);

            Assert.Equal(2, result.Races.Count);
            Assert.Equal(new DateTime(1884, 9, 6), result.Races[0].MeetingDate);
            Assert.Equal(new DateTime(1884, 1, 1), result.Races[1].MeetingDate);
        }

        [Fact]
        public void ParserReadsOcrLetterAsWinningPositionOne()
        {
            const string ocr = """
                NEWMARKET.
                The Craven Stakes of 100 sov.
                Mr. Udny's b. c. Emilius, by Orville, out of Emily - F. Buckle I
                Mr. Greville's b. f. Jane Shore, by Woful (T. Goodison) l
                Mr. Dundas's b. c. Encore, by Ditto (J. Robinson) 2
                """;

            var result = Pre1988OcrParser.Parse(ocr, 1823);

            var race = Assert.Single(result.Races);
            Assert.Equal(3, race.Runners.Count);
            Assert.Equal(1, race.Runners[0].FinishPosition);
            Assert.Equal(1, race.Runners[1].FinishPosition);
            Assert.Equal(2, race.Runners[2].FinishPosition);
        }

        [Fact]
        public void ParserIgnoresFrontMatterWithoutRunnerLines()
        {
            const string ocr = """
                RACES TO COME.
                PAGE
                Newmarket 229 and the end
                The King's Plate Articles.
                A subscription of 50 sov. each.
                LIST OF SUBSCRIBERS.
                Mr. Smith's entry in a book.
                """;

            var result = Pre1988OcrParser.Parse(ocr, 1824);

            Assert.Empty(result.Races);
            Assert.Equal(0, result.RunnerCount);
            Assert.True(result.LinesScanned >= 7);
        }

        [Fact]
        public void ParserFindsDateFromMeetingIntroAndContinuesUntilNextMeeting()
        {
            const string ocr = """
                DURHAM.
                On Wednesday the 23rd of April, the Trial Stakes of 20gs each.
                Mr. Jaques's b. f. by Walton, out of Victress, 3 yrs old (T. Shepherd) 1
                Mr. Riddell's b. f. by X Y Z, out of Juggler's dam, 3 yrs old 2
                YORK.
                The Great Stakes.
                Mr. Brown's b. c. Winner, 4 yrs old (J. Day) 1
                """;

            var result = Pre1988OcrParser.Parse(ocr, 1823);

            Assert.Equal(2, result.Races.Count);
            Assert.Equal("Durham", result.Races[0].MeetingName);
            Assert.Equal(new DateTime(1823, 4, 23), result.Races[0].MeetingDate);
            Assert.Equal(2, result.Races[0].Runners.Count);
            Assert.Equal("York", result.Races[1].MeetingName);
            Assert.Null(result.Races[1].MeetingDate);
            var winner = Assert.Single(result.Races[1].Runners);
            Assert.Equal("Winner", winner.HorseName);
            Assert.Equal(1, winner.FinishPosition);
        }

        [Fact]
        public void RepositoryHashIsDeterministicAndContentSensitive()
        {
            string first = Pre1988OcrRepository.ComputeHash("RACING CALENDAR 1824");
            string same = Pre1988OcrRepository.ComputeHash("RACING CALENDAR 1824");
            string different = Pre1988OcrRepository.ComputeHash("RACING CALENDAR 1825");

            Assert.Equal(64, first.Length);
            Assert.Equal(first, same);
            Assert.NotEqual(first, different);
        }
    }
}
