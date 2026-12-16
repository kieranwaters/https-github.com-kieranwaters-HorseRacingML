using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HorseRacingML.Data;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Xunit;

namespace HorseRacingML.Tests
{
    public class RacecardSnapshotTests
    {
        [Fact]
        public void ParserReadsWeightsGoingStickAndWebsiteToken()
        {
            Assert.Equal((short?)164, BhaRacecardParser.ParseWeightLbs("11-10"));
            Assert.Equal((short?)157, BhaRacecardParser.ParseWeightLbs("11st 3lbs"));
            Assert.Equal((short?)135, BhaRacecardParser.ParseWeightLbs("9-9"));
            Assert.Null(BhaRacecardParser.ParseWeightLbs("not a weight"));

            Assert.Equal(6.9, BhaRacecardParser.ParseGoingStick("6.9"));
            Assert.Equal(
                6.9,
                BhaRacecardParser.ExtractGoingStickFromText(
                    "(GoingStick:6.9 on 11-12-2026 at 16:00) Going Stick to follow."));

            const string script = """
                //$httpProvider.defaults.headers.common['Authorization'] = 'Bearer 2|oldcommentedtoken';
                $httpProvider.defaults.headers.common['Authorization'] = 'Bearer 7|tecdyN6wexva9kLC3o39u1oOevFJy4SKQNnTyxSy';
                """;
            Assert.Equal(
                "7|tecdyN6wexva9kLC3o39u1oOevFJy4SKQNnTyxSy",
                BhaRacecardParser.ExtractBearerTokenFromAppJs(script));

            const string html = """
                <html><head><script src="/wp-content/themes/bha/library/js/angular/app.js?ver=1.19"></script></head></html>
                """;
            Assert.Equal(
                "https://www.britishhorseracing.com/wp-content/themes/bha/library/js/angular/app.js?ver=1.19",
                BhaRacecardParser.ExtractAppJsUrlFromPage(
                    html,
                    "https://www.britishhorseracing.com/racing/fixtures/upcoming/"));

            Assert.Equal(
                "Quaviste",
                BhaRacecardParser.SplitCountrySuffix("Quaviste (FR)", out string baseName, out string? suffix));
            Assert.Equal("Quaviste", baseName);
            Assert.Equal("FR", suffix);
        }

        [Fact]
        public void GoingMapperCapturesOfficialConditionsTracksAndHistory()
        {
            var fixture = ParseFixtures(FixtureJson).Single();
            using var goingDocument = JsonDocument.Parse(GoingJson);
            var going = BhaRacecardParser.ParseGoing(goingDocument.RootElement, 1338, 2026);
            Assert.NotNull(going);

            DateTime captured = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
            var snapshot = BhaRacecardMapper.MapConditionSnapshot(fixture, going, captured);

            Assert.Equal(1338, snapshot.FixtureId);
            Assert.Equal(2026, snapshot.FixtureYear);
            Assert.Equal("Plumpton", snapshot.CourseName);
            Assert.Equal(6.9, snapshot.GoingStick);
            Assert.Equal("Selective irrigation took place on Friday & Sunday.", snapshot.Watering);
            Assert.Equal("Watered", snapshot.WateringStatus);
            Assert.Contains("Top bend", snapshot.Rails);
            Assert.Equal(2, snapshot.Tracks.Count);
            var hurdle = snapshot.Tracks.Single(track => track.RaceType == "Hurdle");
            Assert.Equal(6.7, hurdle.GoingStick);
            Assert.Equal("Good", hurdle.GroundText);
            Assert.Equal("Good to Soft", hurdle.ConditionInPlacesText);
            Assert.NotEmpty(snapshot.History);
            var history = snapshot.History.First();
            Assert.Equal(new DateTime(2026, 12, 14, 8, 35, 58), history.SourceTimestamp);
            Assert.NotNull(history.TracksJson);
            Assert.Equal(64, snapshot.ContentHash.Length);

            var a = BhaRacecardMapper.MapConditionSnapshot(fixture, going, captured);
            var b = BhaRacecardMapper.MapConditionSnapshot(fixture, going, captured.AddHours(2));
            Assert.Equal(a.ContentHash, b.ContentHash);

            going.Conditions.GoingStick = 7.4;
            var changed = BhaRacecardMapper.MapConditionSnapshot(fixture, going, captured);
            Assert.NotEqual(a.ContentHash, changed.ContentHash);
        }

        [Fact]
        public void RacecardMapperCapturesWeightRatingClaimHeadgearWindSurgeryAndNonRunner()
        {
            var fixture = ParseFixtures(FixtureJson).Single();
            using var goingDocument = JsonDocument.Parse(GoingJson);
            var going = BhaRacecardParser.ParseGoing(goingDocument.RootElement, 1338, 2026);
            using var racesDocument = JsonDocument.Parse(RacesJson);
            var race = BhaRacecardParser.ParseRaces(racesDocument.RootElement).Single();
            using var entriesDocument = JsonDocument.Parse(EntriesJson);
            var entries = BhaRacecardParser.ParseEntries(entriesDocument.RootElement);
            using var nonRunnersDocument = JsonDocument.Parse(NonRunnersJson);
            var nonRunners = BhaRacecardParser.ParseNonRunners(nonRunnersDocument.RootElement);

            DateTime captured = new(2026, 12, 14, 11, 30, 0, DateTimeKind.Utc);
            var snapshot = BhaRacecardMapper.MapRacecardSnapshot(
                fixture,
                race,
                going,
                entries,
                nonRunners,
                captured);

            Assert.Equal(5927, snapshot.SourceRaceId);
            Assert.Equal(new DateTime(2026, 12, 14), snapshot.FixtureDate);
            Assert.Equal(new TimeSpan(12, 30, 0), snapshot.RaceTime);
            Assert.Equal("Hurdle", snapshot.RaceType);
            Assert.Equal((byte)4, snapshot.RaceClass);
            Assert.Equal(3507, snapshot.DistanceYards);
            Assert.Equal(84, snapshot.DistanceChangeYards);
            Assert.Equal("2m 71y", snapshot.DistanceChangeText);
            Assert.Equal(6.7, snapshot.TrackGoingStick);
            Assert.Equal("Good (Good to Soft in places)", snapshot.TrackConditionText);
            Assert.Equal(3, snapshot.Runners.Count);

            var runner = snapshot.Runners.Single(r => r.SourceAnimalId == 2950746);
            Assert.Equal("An Slanaitheoir", runner.HorseName);
            Assert.Equal("An Slanaitheoir (IRE)", runner.SourceHorseName);
            Assert.Equal((short?)157, runner.WeightLbs);
            Assert.Equal((short?)0, runner.PenaltyLbs);
            Assert.Equal((byte?)3, runner.JockeyClaimLbs);
            Assert.Null(runner.OfficialRating);
            Assert.Equal("FREDDIE MITCHELL", runner.JockeyName?.ToUpperInvariant());
            Assert.Equal("Richard Rowe", runner.TrainerName);
            Assert.False(runner.IsNonRunner);
            Assert.Equal((byte?)7, runner.Draw);

            var equipmentRunner = snapshot.Runners.Single(r => r.SourceAnimalId == 2950747);
            Assert.Equal("h", equipmentRunner.HeadgearCode);
            Assert.Equal("Hood, Tongue Strap", equipmentRunner.HeadgearDescription);
            Assert.Equal(true, equipmentRunner.WindSurgeryFirstRun);
            Assert.Equal((short?)114, equipmentRunner.OfficialRating);

            var withdrawn = snapshot.Runners.Single(r => r.SourceAnimalId == 2819574);
            Assert.True(withdrawn.IsNonRunner);
            Assert.Equal("Self Cert (Lame)", withdrawn.NonRunnerReason);
            Assert.Equal(new DateTime(2026, 12, 13, 19, 33, 8), withdrawn.NonRunnerDeclaredAt);

            var nonRunnerEvent = snapshot.NonRunnerEvents.Single(e => e.HorseName == "Quaviste (FR)");
            Assert.Equal("2026:5927:0", nonRunnerEvent.RaceKey);
            Assert.Equal("Self Cert (Lame)", nonRunnerEvent.Reason);
            Assert.Equal(new DateTime(2026, 12, 13, 19, 33, 8), nonRunnerEvent.DeclaredAt);

            Assert.Equal(64, snapshot.ContentHash.Length);
            var sameAgain = BhaRacecardMapper.MapRacecardSnapshot(
                fixture,
                race,
                going,
                entries,
                nonRunners,
                captured.AddMinutes(10));
            Assert.Equal(snapshot.ContentHash, sameAgain.ContentHash);

            entries[0].WeightValue = "11-9";
            var changedWeight = BhaRacecardMapper.MapRacecardSnapshot(
                fixture,
                race,
                going,
                entries,
                nonRunners,
                captured);
            Assert.NotEqual(snapshot.ContentHash, changedWeight.ContentHash);

            entries[0].WeightValue = "11-3";
            nonRunners[0].NonRunners[0].DeclaredReason = "Vet's Advice";
            var changedReason = BhaRacecardMapper.MapRacecardSnapshot(
                fixture,
                race,
                going,
                entries,
                nonRunners,
                captured);
            Assert.NotEqual(snapshot.ContentHash, changedReason.ContentHash);
        }

        [Fact]
        public void NewMigrationAndSnapshotTablesAreEmbeddedInTheProject()
        {
            var resources = DatabaseBootstrapper.GetMigrationResourceNames();
            var versions = resources
                .Select(resource =>
                {
                    Assert.True(DatabaseBootstrapper.TryGetMigrationVersion(resource, out int version));
                    return version;
                })
                .ToList();
            Assert.Contains(16, versions);

            var schemaManifest = typeof(DatabaseBootstrapper).Assembly
                .GetManifestResourceNames()
                .Single(name => name.EndsWith("Data.Schema.sql", StringComparison.OrdinalIgnoreCase));
            using var stream = typeof(DatabaseBootstrapper).Assembly.GetManifestResourceStream(schemaManifest);
            Assert.NotNull(stream);
            using var reader = new System.IO.StreamReader(stream!);
            string schema = reader.ReadToEnd();
            Assert.Contains("dbo.RacecardSnapshot", schema);
            Assert.Contains("dbo.RacecardRunnerSnapshot", schema);
            Assert.Contains("dbo.CourseConditionSnapshot", schema);
            Assert.Contains("dbo.CourseConditionHistory", schema);
            Assert.Contains("dbo.NonRunnerEvent", schema);
            Assert.Contains("dbo.HorseSourceIdentity", schema);
        }

        private static IReadOnlyList<BhaFixtureInfo> ParseFixtures(string json)
        {
            using var document = JsonDocument.Parse(json);
            return BhaRacecardParser.ParseFixtures(document.RootElement);
        }

        private const string FixtureJson = """
            {
              "success": true,
              "total": 1,
              "data": [
                {
                  "fixtureId": 1338,
                  "fixtureYear": "2026",
                  "fixtureDate": "2026-12-14",
                  "meetingId": 999,
                  "courseId": 40,
                  "courseName": "Plumpton",
                  "fixtureType": "JUMP",
                  "racingTrackType": "TURF",
                  "going": "(GoingStick:6.9 on 11-12-2026 at 16:00) Going Stick to follow.",
                  "weather": "3mm of rain on Saturday.",
                  "rail": "Split bends in use.",
                  "stalls": "",
                  "numberOfRaces": 7,
                  "firstRace": "2026-12-14 12:30:00"
                }
              ]
            }
            """;

        private const string GoingJson = """
            {
              "success": true,
              "data": {
                "fixtureId": 1338,
                "fixtureYear": 2026,
                "fixtureDate": "2026-12-14",
                "fixtureType": "JUMP",
                "courseId": 40,
                "conditions": {
                  "ground": null,
                  "groundComment": "",
                  "groundText": null,
                  "conditionInPlaces": null,
                  "conditionInPlacesText": null,
                  "goingStick": "6.9",
                  "goingStickAvailable": 1,
                  "goingStickUpdatedAt": "2026-12-11 16:00:00",
                  "goingStickComment": "Going Stick to follow.",
                  "rails": "Split bends in use. Top bend- Chase: +3yds. Hurdle +8yds",
                  "stalls": "Inside",
                  "weather": null,
                  "weatherComment": "3mm of rain on Saturday. Max temp 13C.",
                  "other": "Owners enquiries",
                  "inspectedAt": null,
                  "inspectionComment": null,
                  "inspectionStatus": "(Status: Pending)",
                  "preCautionary": null,
                  "watering": "Selective irrigation took place on Friday & Sunday.",
                  "wateringStatus": "Watered",
                  "lowSunProvision": "Low sun provision",
                  "abandonment": null,
                  "abandonmentText": null,
                  "abandonedWhen": null
                },
                "tracks": {
                  "Chase": {
                    "87": {
                      "trackId": 87,
                      "raceType": "Chase",
                      "subTrack": null,
                      "subCourse": null,
                      "ground": 4,
                      "groundText": "Good",
                      "groundComment": null,
                      "conditionInPlaces": null,
                      "conditionInPlacesText": null,
                      "goingStick": "7.1",
                      "goingStickUpdatedAt": "2026-12-14 08:30:00",
                      "goingStickComment": null
                    }
                  },
                  "Hurdle": {
                    "86": {
                      "trackId": 86,
                      "raceType": "Hurdle",
                      "subTrack": null,
                      "subCourse": null,
                      "ground": 4,
                      "groundText": "Good",
                      "groundComment": "90:10",
                      "conditionInPlaces": 5,
                      "conditionInPlacesText": "Good to Soft",
                      "goingStick": "6.7",
                      "goingStickUpdatedAt": "2026-12-14 08:30:00",
                      "goingStickComment": null,
                      "groundLastUpdatedAt": "2026-12-14 08:35:58"
                    }
                  }
                },
                "conditionsHistory": [
                  {
                    "fixtureId": 1338,
                    "fixtureYear": 2026,
                    "fixtureDate": "2026-12-14",
                    "trackType": "TURF",
                    "conditions": {
                      "ground": null,
                      "groundComment": "",
                      "goingStick": "6.9",
                      "goingStickUpdatedAt": "2026-12-11 16:00:00",
                      "rails": "Split bends in use.",
                      "watering": "Selective irrigation took place on Friday & Sunday.",
                      "wateringStatus": "Watered",
                      "creationTimestamp": "2026-12-14 08:35:58"
                    },
                    "tracks": [
                      {
                        "trackId": 86,
                        "raceType": "Hurdle",
                        "groundText": { "code": 4, "description": "Good" },
                        "conditionInPlacesText": { "code": 5, "description": "Good to Soft" },
                        "goingStick": "6.7",
                        "goingStickUpdatedAt": "2026-12-14 08:30:00"
                      }
                    ]
                  }
                ]
              }
            }
            """;

        private const string RacesJson = """
            {
              "success": true,
              "total": 1,
              "data": [
                {
                  "raceId": 5927,
                  "yearOfRace": "2026",
                  "divisionSequence": 0,
                  "raceTime": "12:30:00",
                  "raceName": "THE WEATHERBYS RACING BANK NOVICES' HURDLE RACE (CLASS 4) (GBB RACE)",
                  "raceDate": "2026-12-14",
                  "ageLimit": "3YO+",
                  "prizeAmount": 10000,
                  "raceClass": 4,
                  "distanceUnits": null,
                  "distanceValue": 3507,
                  "distanceText": "1m 7f 207y",
                  "distanceChange": 84,
                  "distanceChangeText": "2m 71y",
                  "raceCriteriaRaceType": "JUMP",
                  "goingText": " ",
                  "abandonedReasonCode": 0
                }
              ]
            }
            """;

        private const string EntriesJson = """
            {
              "success": true,
              "total": 3,
              "data": [
                {
                  "raceId": 5927,
                  "yearOfRace": "2026",
                  "divisionSequence": 0,
                  "animalId": 2819574,
                  "racehorseName": "Quaviste (FR)",
                  "ageYears": 6,
                  "clothNumber": 1,
                  "drawnStall": 0,
                  "reserveNumber": null,
                  "bhaRating": 114,
                  "weightValue": "11-10",
                  "weightText": "11st 10lbs",
                  "penaltyValue": 0,
                  "sexType": "GELDING",
                  "nonRunnerDeclaredReason": null,
                  "nonRunnerDeclaredDate": null,
                  "nonRunnerDeclaredTime": null,
                  "runner": 1,
                  "status": "Withdrawn",
                  "entryStatus": "Declared",
                  "jockeyId": 906246,
                  "jockeyName": "Harry Skelton",
                  "weightsJockeyClaiming": 0,
                  "trainerId": 848380,
                  "trainerName": "Dan Skelton",
                  "headGearWearingCode": null,
                  "headGearDescription": null,
                  "headGearAbbreviation": null,
                  "windSurgeryFirstRun": null,
                  "courseWinner": null,
                  "distanceWinner": null
                },
                {
                  "raceId": 5927,
                  "yearOfRace": "2026",
                  "divisionSequence": 0,
                  "animalId": 2950746,
                  "racehorseName": "An Slanaitheoir (IRE)",
                  "ageYears": 4,
                  "clothNumber": 2,
                  "drawnStall": 7,
                  "reserveNumber": null,
                  "bhaRating": null,
                  "weightValue": "11-3",
                  "weightText": "11st 3lbs",
                  "penaltyValue": 0,
                  "sexType": "GELDING",
                  "runner": 1,
                  "status": "Runner",
                  "entryStatus": "Declared",
                  "jockeyId": 1028017,
                  "jockeyName": "Freddie Mitchell",
                  "weightsJockeyClaiming": 3,
                  "trainerId": 520588,
                  "trainerName": "Richard Rowe",
                  "headGearWearingCode": null,
                  "windSurgeryFirstRun": null
                },
                {
                  "raceId": 5927,
                  "yearOfRace": "2026",
                  "divisionSequence": 0,
                  "animalId": 2950747,
                  "racehorseName": "Monrocco Moonlight (GB)",
                  "ageYears": 7,
                  "clothNumber": 7,
                  "drawnStall": 0,
                  "reserveNumber": null,
                  "bhaRating": 114,
                  "weightValue": "11-3",
                  "weightText": "11st 3lbs",
                  "penaltyValue": 4,
                  "sexType": "GELDING",
                  "runner": 1,
                  "status": "Runner",
                  "entryStatus": "Declared",
                  "jockeyId": 900001,
                  "jockeyName": "David Bass",
                  "weightsJockeyClaiming": 0,
                  "trainerId": 900002,
                  "trainerName": "Lawney Hill",
                  "headGearWearingCode": "h",
                  "headGearDescription": "Hood, Tongue Strap",
                  "headGearAbbreviation": "H T",
                  "windSurgeryFirstRun": true,
                  "courseWinner": true,
                  "distanceWinner": false
                }
              ]
            }
            """;

        private const string NonRunnersJson = """
            {
              "success": true,
              "total": 1,
              "data": [
                {
                  "raceTitle": "THE WEATHERBYS RACING BANK NOVICES' HURDLE RACE (CLASS 4) (GBB RACE)",
                  "raceDate": "2026-12-14",
                  "raceTime": "12:30:00",
                  "nonrunners": [
                    {
                      "horseName": "Quaviste (FR)",
                      "declaredDate": "2026-12-13",
                      "declaredTime": "19:33:08",
                      "declaredReason": "Self Cert (Lame)"
                    }
                  ]
                }
              ]
            }
            """;
    }
}
