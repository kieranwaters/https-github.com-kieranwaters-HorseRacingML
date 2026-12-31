using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Xunit;

namespace HorseRacingML.Tests
{
    public class Pre1988HorseIdentityTests
    {
        [Fact]
        public void ResolverSeparatesSameNameAcrossCenturiesAndDifferentOwners()
        {
            var races = new List<Pre1988CleanRaceRecord>
            {
                Race(1, new DateTime(1790, 5, 1), "Maid", "Mr A", 5, 1),
                Race(2, new DateTime(1880, 5, 1), "Maid", "Mr B", 4, 2),
                Race(3, new DateTime(1880, 6, 1), "Maid", "Mr C", 4, 1)
            };

            var identities = Pre1988HorseIdentityResolver.Resolve(races);

            Assert.Equal(3, identities.Count);
            Assert.Equal(3, races.SelectMany(race => race.Runners).Select(runner => runner.HistoricalHorseOrdinal).Distinct().Count());
        }

        [Fact]
        public void ResolverLinksSameHorseByOwnerDateAndAgeContinuity()
        {
            var races = new List<Pre1988CleanRaceRecord>
            {
                Race(1, new DateTime(1880, 4, 1), "Maid", "Mr A", 4, 2),
                Race(2, new DateTime(1881, 5, 1), "Maid", "Mr A", 5, 1),
                Race(3, new DateTime(1882, 6, 1), "Maid", "Mr A", 6, 3)
            };

            var identities = Pre1988HorseIdentityResolver.Resolve(races);
            var runners = races.SelectMany(race => race.Runners).ToList();

            var identity = Assert.Single(identities);
            Assert.Equal(3, identity.RaceCount);
            Assert.Equal(1, identity.WinCount);
            Assert.Equal(new DateTime(1880, 4, 1), identity.FirstRaceDate);
            Assert.Equal(new DateTime(1882, 6, 1), identity.LastRaceDate);
            Assert.Equal(1876, identity.BirthYearEstimate);
            Assert.All(runners, runner => Assert.Equal(identity.Ordinal, runner.HistoricalHorseOrdinal));
        }

        [Fact]
        public void ResolverBreaksClustersOnAgeConflictAndMultiYearGap()
        {
            var ageConflictRaces = new List<Pre1988CleanRaceRecord>
            {
                Race(1, new DateTime(1880, 4, 1), "Maid", "Mr A", 3, 1),
                Race(2, new DateTime(1882, 4, 1), "Maid", "Mr A", 9, 2)
            };
            var ageIdentities = Pre1988HorseIdentityResolver.Resolve(ageConflictRaces);
            Assert.Equal(2, ageIdentities.Count);

            var gapRaces = new List<Pre1988CleanRaceRecord>
            {
                Race(1, new DateTime(1880, 4, 1), "Maid", "Mr A", 4, 1),
                Race(2, new DateTime(1910, 4, 1), "Maid", "Mr A", 4, 1)
            };
            var gapIdentities = Pre1988HorseIdentityResolver.Resolve(gapRaces);
            Assert.Equal(2, gapIdentities.Count);
        }

        [Fact]
        public void ResolverDoesNotLinkUndatedRacesToDatedIdentities()
        {
            var undated = Race(2, null, "Maid", "Mr A", 5, 1);
            var races = new List<Pre1988CleanRaceRecord>
            {
                Race(1, new DateTime(1880, 4, 1), "Maid", "Mr A", 5, 1),
                undated
            };

            var identities = Pre1988HorseIdentityResolver.Resolve(races);

            Assert.Equal(2, identities.Count);
            Assert.NotEqual(
                races[0].Runners[0].HistoricalHorseOrdinal,
                undated.Runners[0].HistoricalHorseOrdinal);
        }

        private static Pre1988CleanRaceRecord Race(
            long id,
            DateTime? date,
            string horse,
            string owner,
            int age,
            int finish)
        {
            return new Pre1988CleanRaceRecord
            {
                OcrRaceCandidateId = id,
                MeetingName = "Newmarket",
                MeetingDate = date,
                RaceTitle = "The Trial Stakes",
                SourceYear = date?.Year,
                SourceIdentifier = "test",
                Runners = new List<Pre1988CleanRunnerRecord>
                {
                    new()
                    {
                        OcrRunnerCandidateId = id * 10,
                        SequenceNo = 1,
                        HorseName = horse,
                        NormalizedHorseName = horse.ToLowerInvariant(),
                        OwnerName = owner,
                        AgeYears = age,
                        FinishPosition = finish,
                        IsFinishPositionTrusted = true,
                        FinishPositionStatus = "OK"
                    }
                }
            };
        }
    }
}
