using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HorseRacingML.Models;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Maps parsed BHA API data into timestamped persistence models and produces
    /// deterministic content hashes so identical re-captures collapse to one
    /// version while late card/going/withdrawal changes create a new version.
    /// </summary>
    public static class BhaRacecardMapper
    {
        public static CourseConditionSnapshot MapConditionSnapshot(
            BhaFixtureInfo fixture,
            BhaGoingInfo? going,
            DateTime capturedUtc)
        {
            if (fixture is null)
            {
                throw new ArgumentNullException(nameof(fixture));
            }

            var conditions = going?.Conditions ?? new BhaConditionsInfo();
            var tracks = (going?.Tracks ?? new List<BhaTrackConditionInfo>())
                .Select(MapTrack)
                .ToList();

            double? goingStick = conditions.GoingStick
                ?? BhaRacecardParser.ExtractGoingStickFromText(fixture.GoingText);

            var snapshot = new CourseConditionSnapshot
            {
                FixtureYear = fixture.FixtureYear,
                FixtureId = fixture.FixtureId,
                CourseName = Clamp(fixture.CourseName, 256),
                FixtureDate = fixture.FixtureDate.Date,
                FixtureType = Clamp(Clean(fixture.FixtureType) ?? Clean(going?.FixtureType), 32),
                CapturedUtc = capturedUtc,
                LastObservedUtc = capturedUtc,
                OfficialGoing = Clamp(FirstNonEmpty(fixture.GoingText, conditions.GroundText), 1024),
                GroundText = Clamp(FirstNonEmpty(
                    conditions.GroundText,
                    tracks.Select(track => track.GroundText).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))), 128),
                GoingStick = goingStick,
                GoingStickUpdatedAt = conditions.GoingStickUpdatedAt,
                GoingStickComment = Clamp(conditions.GoingStickComment, 512),
                Rails = Clamp(FirstNonEmpty(conditions.Rails, fixture.Rails), 2000),
                Stalls = Clamp(FirstNonEmpty(conditions.Stalls, fixture.Stalls), 1000),
                WateringStatus = Clamp(conditions.WateringStatus, 128),
                Watering = Clamp(conditions.Watering, 2000),
                Weather = Clamp(FirstNonEmpty(conditions.WeatherComment, conditions.Weather, fixture.Weather), 2000),
                InspectionStatus = Clamp(conditions.InspectionStatus, 512),
                InspectionText = Clamp(JoinNonEmpty(" — ", conditions.InspectionComment, conditions.PreCautionary), 1000),
                OtherText = Clamp(FirstNonEmpty(conditions.Other, fixture.Other), 2000),
                Abandoned = conditions.Abandoned,
                AbandonmentText = Clamp(conditions.AbandonmentText, 1000),
                LowSunProvision = Clamp(conditions.LowSunProvision, 500),
                SourceUpdatedAt = conditions.UpdatedAt,
                Source = "BHA",
                Tracks = tracks
            };

            snapshot.History = (going?.History ?? new List<BhaConditionHistoryInfo>())
                .Select(history => MapHistory(fixture, history, capturedUtc))
                .ToList();
            snapshot.ContentHash = ComputeConditionHash(snapshot);
            return snapshot;
        }

        public static RacecardSnapshot MapRacecardSnapshot(
            BhaFixtureInfo fixture,
            BhaRaceInfo race,
            BhaGoingInfo? going,
            IReadOnlyList<BhaEntryInfo> entries,
            IReadOnlyList<BhaNonRunnerRaceInfo> nonRunnerGroups,
            DateTime capturedUtc)
        {
            if (fixture is null)
            {
                throw new ArgumentNullException(nameof(fixture));
            }

            if (race is null)
            {
                throw new ArgumentNullException(nameof(race));
            }

            string? raceType = InferRaceType(
                race.RaceName,
                race.RaceType,
                race.RaceCriteriaRaceType,
                fixture.FixtureType);
            var track = FindTrack(going?.Tracks, raceType);
            var fixtureConditions = going?.Conditions;
            var nonRunnerGroup = MatchNonRunnerGroup(race, nonRunnerGroups);
            var nonRunnerLookup = BuildNonRunnerLookup(nonRunnerGroup);

            var snapshot = new RacecardSnapshot
            {
                FixtureYear = fixture.FixtureYear,
                FixtureId = fixture.FixtureId,
                SourceRaceId = race.RaceId,
                DivisionSequence = ClampShort(race.DivisionSequence),
                CourseName = Clamp(fixture.CourseName, 256),
                FixtureDate = race.RaceDate == default ? fixture.FixtureDate.Date : race.RaceDate.Date,
                RaceTime = race.RaceTime,
                RaceName = Clamp(race.RaceName, 512),
                RaceType = Clamp(raceType, 64),
                Surface = Clamp(NormalizeSurface(race.Surface ?? fixture.RacingTrackType), 64),
                RaceClass = race.RaceClass,
                AgeLimit = Clamp(race.AgeLimit, 64),
                DistanceYards = race.DistanceValue,
                DistanceText = Clamp(Clean(race.DistanceText) ?? Clean(race.RawDistanceText), 64),
                DistanceChangeYards = race.DistanceChange,
                DistanceChangeText = Clamp(race.DistanceChangeText, 64),
                GoingText = Clamp(FirstNonEmpty(
                    race.GoingText,
                    fixture.GoingText,
                    track?.GroundText,
                    fixtureConditions?.GroundText), 512),
                TrackConditionText = Clamp(
                    FormatTrackCondition(track)
                    ?? FirstNonEmpty(
                        FormatConditions(
                            fixtureConditions?.GroundText,
                            fixtureConditions?.ConditionInPlacesText),
                        fixtureConditions?.GroundText),
                    512),
                TrackGoingStick = track?.GoingStick ?? fixtureConditions?.GoingStick,
                TrackGoingStickUpdatedAt = track?.GoingStickUpdatedAt ?? fixtureConditions?.GoingStickUpdatedAt,
                PrizeAmount = race.PrizeAmount,
                PrizeCurrency = Clamp(race.PrizeCurrency, 8),
                CapturedUtc = capturedUtc,
                LastObservedUtc = capturedUtc,
                Source = "BHA"
            };

            var events = new List<NonRunnerEvent>();

            foreach (var entry in (entries ?? Array.Empty<BhaEntryInfo>())
                         .Where(entry => entry is not null)
                         .OrderBy(entry => entry.ClothNumber ?? int.MaxValue)
                         .ThenBy(entry => entry.AnimalId ?? long.MaxValue)
                         .ThenBy(entry => entry.RacehorseName, StringComparer.OrdinalIgnoreCase))
            {
                string sourceName = Clean(entry.RacehorseName) ?? string.Empty;
                string normalized = RunnerMatcher.NormalizeHorseName(sourceName);
                if (string.IsNullOrWhiteSpace(normalized))
                {
                    continue;
                }

                BhaRacecardParser.SplitCountrySuffix(sourceName, out string baseName, out _);
                BhaNonRunnerInfo? withdrawn = null;
                nonRunnerLookup?.TryGetValue(normalized, out withdrawn);

                bool isNonRunner = BhaRacecardParser.IsNonRunnerStatus(entry.Status) || withdrawn is not null;
                string? reason = FirstNonEmpty(entry.NonRunnerDeclaredReason, withdrawn?.DeclaredReason);
                DateTime? declaredAt = BhaRacecardParser.CombineDateAndTime(
                        entry.NonRunnerDeclaredDate,
                        entry.NonRunnerDeclaredTime)
                    ?? withdrawn?.DeclaredAt;

                var runner = new RacecardRunnerSnapshot
                {
                    SourceAnimalId = entry.AnimalId,
                    SourceHorseName = Clamp(sourceName, 256),
                    HorseName = Clamp(string.IsNullOrWhiteSpace(baseName) ? sourceName : baseName, 256) ?? string.Empty,
                    ClothNumber = ToByte(entry.ClothNumber, allowZero: false),
                    Draw = ToByte(entry.DrawnStall, allowZero: false),
                    Age = ToByte(entry.AgeYears, allowZero: false),
                    Sex = Clamp(entry.SexType, 32),
                    SourceTrainerId = entry.TrainerId,
                    TrainerName = Clamp(entry.TrainerName, 256),
                    SourceJockeyId = entry.JockeyId,
                    JockeyName = Clamp(entry.JockeyName, 256),
                    WeightLbs = BhaRacecardParser.ParseWeightLbs(entry.WeightValue)
                        ?? BhaRacecardParser.ParseWeightLbs(entry.WeightText),
                    WeightText = Clamp(FirstNonEmpty(entry.WeightText, entry.WeightValue), 32),
                    JockeyClaimLbs = ToByte(entry.JockeyClaiming, allowZero: true),
                    PenaltyLbs = ToShort(entry.PenaltyValue),
                    OfficialRating = ToShort(entry.BhaRating),
                    HeadgearCode = Clamp(entry.HeadGearWearingCode, 16),
                    HeadgearDescription = Clamp(entry.HeadGearDescription, 128),
                    HeadgearAbbreviation = Clamp(entry.HeadGearAbbreviation, 32),
                    WindSurgeryFirstRun = entry.WindSurgeryFirstRun,
                    IsReserve = entry.ReserveNumber.HasValue && entry.ReserveNumber.Value > 0,
                    ReserveNumber = ToByte(entry.ReserveNumber, allowZero: false),
                    RunnerStatus = Clamp(Clean(entry.Status) ?? (isNonRunner ? "NonRunner" : "Runner"), 64),
                    EntryStatus = Clamp(entry.EntryStatus, 64),
                    IsNonRunner = isNonRunner,
                    NonRunnerReason = Clamp(reason, 256),
                    NonRunnerDeclaredAt = declaredAt,
                    IsCourseWinner = entry.CourseWinner,
                    IsDistanceWinner = entry.DistanceWinner
                };
                snapshot.Runners.Add(runner);

                if (isNonRunner)
                {
                    string runnerKey = RunnerKey(entry.AnimalId, normalized, runner.ClothNumber);
                    events.Add(BuildNonRunnerEvent(
                        snapshot,
                        runnerKey,
                        entry.AnimalId,
                        sourceName,
                        normalized,
                        runner.ClothNumber,
                        runner.Draw,
                        reason,
                        declaredAt,
                        capturedUtc));
                }
            }

            if (nonRunnerGroup is not null)
            {
                foreach (var nonRunner in nonRunnerGroup.NonRunners)
                {
                    if (nonRunner is null || string.IsNullOrWhiteSpace(nonRunner.HorseName))
                    {
                        continue;
                    }

                    string normalized = RunnerMatcher.NormalizeHorseName(nonRunner.HorseName);
                    if (string.IsNullOrWhiteSpace(normalized))
                    {
                        continue;
                    }

                    string runnerKey = RunnerKey(null, normalized, null);
                    if (snapshot.Runners.Any(runner =>
                            string.Equals(
                                RunnerMatcher.NormalizeHorseName(runner.SourceHorseName),
                                normalized,
                                StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    events.Add(BuildNonRunnerEvent(
                        snapshot,
                        runnerKey,
                        null,
                        nonRunner.HorseName.Trim(),
                        normalized,
                        null,
                        null,
                        Clean(nonRunner.DeclaredReason),
                        nonRunner.DeclaredAt,
                        capturedUtc));
                }
            }

            snapshot.NonRunnerEvents = events
                .GroupBy(e => e.RunnerKey, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.Last())
                .ToList();
            snapshot.ContentHash = ComputeRacecardHash(snapshot, snapshot.Runners);
            return snapshot;
        }

        public static IReadOnlyList<NonRunnerEvent> MapOrphanNonRunnerEvents(
            BhaFixtureInfo fixture,
            BhaNonRunnerRaceInfo group,
            DateTime capturedUtc)
        {
            if (fixture is null || group is null)
            {
                return Array.Empty<NonRunnerEvent>();
            }

            string normalizedTitle = RacingTvDataParser.NormalizeTitle(group.RaceTitle);
            string timeKey = group.RaceTime?.ToString(@"hh\:mm", CultureInfo.InvariantCulture) ?? "0000";
            string raceKey = Truncate(
                $"orphan:{fixture.FixtureYear}:{fixture.FixtureId}:{timeKey}:{normalizedTitle}",
                160);

            var events = new List<NonRunnerEvent>();
            foreach (var nonRunner in group.NonRunners)
            {
                if (nonRunner is null || string.IsNullOrWhiteSpace(nonRunner.HorseName))
                {
                    continue;
                }

                string normalized = RunnerMatcher.NormalizeHorseName(nonRunner.HorseName);
                if (string.IsNullOrWhiteSpace(normalized))
                {
                    continue;
                }

                events.Add(new NonRunnerEvent
                {
                    Source = "BHA",
                    RaceKey = raceKey,
                    RunnerKey = RunnerKey(null, normalized, null),
                    FixtureYear = fixture.FixtureYear,
                    FixtureId = fixture.FixtureId,
                    SourceRaceId = null,
                    DivisionSequence = null,
                    FixtureDate = group.RaceDate?.Date ?? fixture.FixtureDate.Date,
                    CourseName = Clean(fixture.CourseName),
                    ScheduledOff = group.RaceTime,
                    RaceTitle = Clean(group.RaceTitle),
                    SourceAnimalId = null,
                    HorseName = nonRunner.HorseName.Trim(),
                    NormalizedHorseName = normalized,
                    Reason = Clean(nonRunner.DeclaredReason),
                    DeclaredAt = nonRunner.DeclaredAt,
                    FirstObservedUtc = capturedUtc,
                    LastObservedUtc = capturedUtc
                });
            }

            return events;
        }

        public static BhaNonRunnerRaceInfo? MatchNonRunnerGroup(
            BhaRaceInfo race,
            IReadOnlyList<BhaNonRunnerRaceInfo>? groups)
        {
            if (race is null || groups is null || groups.Count == 0)
            {
                return null;
            }

            string normalizedTitle = RacingTvDataParser.NormalizeTitle(race.RaceName);
            var timed = race.RaceTime.HasValue
                ? groups.Where(group => group.RaceTime.HasValue &&
                                        group.RaceTime.Value == race.RaceTime.Value).ToList()
                : new List<BhaNonRunnerRaceInfo>();
            if (timed.Count > 0)
            {
                if (timed.Count == 1)
                {
                    return timed[0];
                }

                var timedAndTitled = timed
                    .Where(group => normalizedTitle.Length > 0 &&
                                    RacingTvDataParser.NormalizeTitle(group.RaceTitle) == normalizedTitle)
                    .ToList();
                if (timedAndTitled.Count == 1)
                {
                    return timedAndTitled[0];
                }

                return timed[0];
            }

            if (normalizedTitle.Length > 0)
            {
                var titled = groups
                    .Where(group => RacingTvDataParser.NormalizeTitle(group.RaceTitle) == normalizedTitle)
                    .ToList();
                if (titled.Count == 1)
                {
                    return titled[0];
                }
            }

            return null;
        }

        public static bool IsGroupMatched(
            BhaNonRunnerRaceInfo group,
            IReadOnlyList<BhaRaceInfo> races)
            => races.Any(race => ReferenceEquals(MatchNonRunnerGroup(race, new[] { group }), group));

        public static string? InferRaceType(
            string? raceName,
            string? raceType,
            string? raceCriteriaRaceType,
            string? fixtureType)
        {
            string combined = $"{raceName} {raceType} {raceCriteriaRaceType} {fixtureType}".ToUpperInvariant();
            if (combined.Contains("HURDLE", StringComparison.Ordinal))
            {
                return "Hurdle";
            }

            if (combined.Contains("CHASE", StringComparison.Ordinal) ||
                combined.Contains("STEEPLECHASE", StringComparison.Ordinal))
            {
                return "Chase";
            }

            if (combined.Contains("FLAT", StringComparison.Ordinal) ||
                combined.Contains("AWT", StringComparison.Ordinal))
            {
                return "Flat";
            }

            return Clean(raceType) ?? Clean(fixtureType);
        }

        public static string ComputeConditionHash(CourseConditionSnapshot snapshot)
        {
            var builder = new StringBuilder();
            void Add(string? value) => builder.Append(value ?? "\u0001").Append('\u001f');
            Add("condition-v1");
            Add(snapshot.FixtureYear.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.FixtureId.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.CourseName);
            Add(snapshot.FixtureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(snapshot.FixtureType);
            Add(snapshot.OfficialGoing);
            Add(snapshot.GroundText);
            Add(FormatNumber(snapshot.GoingStick));
            Add(FormatDateTime(snapshot.GoingStickUpdatedAt));
            Add(snapshot.GoingStickComment);
            Add(snapshot.Rails);
            Add(snapshot.Stalls);
            Add(snapshot.WateringStatus);
            Add(snapshot.Watering);
            Add(snapshot.Weather);
            Add(snapshot.InspectionStatus);
            Add(snapshot.InspectionText);
            Add(snapshot.OtherText);
            Add(snapshot.Abandoned ? "1" : "0");
            Add(snapshot.AbandonmentText);
            Add(snapshot.LowSunProvision);
            Add(FormatDateTime(snapshot.SourceUpdatedAt));

            foreach (var track in snapshot.Tracks
                         .OrderBy(track => track.RaceType, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(track => track.SourceTrackId)
                         .ThenBy(track => track.SubTrack, StringComparer.OrdinalIgnoreCase)
                         .ThenBy(track => track.SubCourse, StringComparer.OrdinalIgnoreCase))
            {
                Add("track");
                Add(track.SourceTrackId?.ToString(CultureInfo.InvariantCulture));
                Add(track.RaceType);
                Add(track.SubTrack);
                Add(track.SubCourse);
                Add(track.GroundText);
                Add(track.ConditionInPlacesText);
                Add(FormatNumber(track.GoingStick));
                Add(FormatDateTime(track.GoingStickUpdatedAt));
                Add(track.GoingStickComment);
                Add(track.GroundComment);
                Add(FormatDateTime(track.SourceUpdatedAt));
            }

            return Sha256(builder.ToString());
        }

        public static string ComputeHistoryHash(CourseConditionHistoryEntry entry)
        {
            var builder = new StringBuilder();
            void Add(string? value) => builder.Append(value ?? "\u0001").Append('\u001f');
            Add("history-v1");
            Add(entry.FixtureYear.ToString(CultureInfo.InvariantCulture));
            Add(entry.FixtureId.ToString(CultureInfo.InvariantCulture));
            Add(FormatDateTime(entry.SourceTimestamp));
            Add(entry.TrackType);
            Add(entry.GroundText);
            Add(entry.ConditionInPlacesText);
            Add(FormatNumber(entry.GoingStick));
            Add(FormatDateTime(entry.GoingStickUpdatedAt));
            Add(entry.GoingStickComment);
            Add(entry.GroundComment);
            Add(entry.Rails);
            Add(entry.Stalls);
            Add(entry.WateringStatus);
            Add(entry.Watering);
            Add(entry.Weather);
            Add(entry.Abandoned ? "1" : "0");
            Add(entry.AbandonmentText);
            Add(entry.TracksJson);
            return Sha256(builder.ToString());
        }

        public static string ComputeRacecardHash(
            RacecardSnapshot snapshot,
            IEnumerable<RacecardRunnerSnapshot> runners)
        {
            var builder = new StringBuilder();
            void Add(string? value) => builder.Append(value ?? "\u0001").Append('\u001f');
            Add("racecard-v1");
            Add(snapshot.FixtureYear.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.FixtureId.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.SourceRaceId.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.DivisionSequence.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.CourseName);
            Add(snapshot.FixtureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(snapshot.RaceTime?.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture));
            Add(snapshot.RaceName);
            Add(snapshot.RaceType);
            Add(snapshot.Surface);
            Add(snapshot.RaceClass?.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.AgeLimit);
            Add(snapshot.DistanceYards?.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.DistanceText);
            Add(snapshot.DistanceChangeYards?.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.DistanceChangeText);
            Add(snapshot.GoingText);
            Add(snapshot.TrackConditionText);
            Add(FormatNumber(snapshot.TrackGoingStick));
            Add(FormatDateTime(snapshot.TrackGoingStickUpdatedAt));
            Add(snapshot.PrizeAmount?.ToString(CultureInfo.InvariantCulture));
            Add(snapshot.PrizeCurrency);

            foreach (var runner in runners
                         .OrderBy(runner => runner.ClothNumber ?? byte.MaxValue)
                         .ThenBy(runner => runner.SourceAnimalId ?? long.MaxValue)
                         .ThenBy(runner => runner.SourceHorseName, StringComparer.OrdinalIgnoreCase))
            {
                Add("runner");
                Add(runner.SourceAnimalId?.ToString(CultureInfo.InvariantCulture));
                Add(runner.SourceHorseName);
                Add(runner.HorseName);
                Add(runner.ClothNumber?.ToString(CultureInfo.InvariantCulture));
                Add(runner.Draw?.ToString(CultureInfo.InvariantCulture));
                Add(runner.Age?.ToString(CultureInfo.InvariantCulture));
                Add(runner.Sex);
                Add(runner.SourceTrainerId?.ToString(CultureInfo.InvariantCulture));
                Add(runner.TrainerName);
                Add(runner.SourceJockeyId?.ToString(CultureInfo.InvariantCulture));
                Add(runner.JockeyName);
                Add(runner.WeightLbs?.ToString(CultureInfo.InvariantCulture));
                Add(runner.WeightText);
                Add(runner.JockeyClaimLbs?.ToString(CultureInfo.InvariantCulture));
                Add(runner.PenaltyLbs?.ToString(CultureInfo.InvariantCulture));
                Add(runner.OfficialRating?.ToString(CultureInfo.InvariantCulture));
                Add(runner.HeadgearCode);
                Add(runner.HeadgearDescription);
                Add(runner.HeadgearAbbreviation);
                Add(runner.WindSurgeryFirstRun.HasValue ? (runner.WindSurgeryFirstRun.Value ? "1" : "0") : null);
                Add(runner.IsReserve ? "1" : "0");
                Add(runner.ReserveNumber?.ToString(CultureInfo.InvariantCulture));
                Add(runner.RunnerStatus);
                Add(runner.EntryStatus);
                Add(runner.IsNonRunner ? "1" : "0");
                Add(runner.NonRunnerReason);
                Add(FormatDateTime(runner.NonRunnerDeclaredAt));
                Add(runner.IsCourseWinner.HasValue ? (runner.IsCourseWinner.Value ? "1" : "0") : null);
                Add(runner.IsDistanceWinner.HasValue ? (runner.IsDistanceWinner.Value ? "1" : "0") : null);
            }

            return Sha256(builder.ToString());
        }

        private static CourseConditionTrackSnapshot MapTrack(BhaTrackConditionInfo track)
        {
            return new CourseConditionTrackSnapshot
            {
                SourceTrackId = track.TrackId,
                RaceType = Clamp(track.RaceType, 64),
                SubTrack = Clamp(track.SubTrack, 128),
                SubCourse = Clamp(track.SubCourse, 128),
                GroundText = Clamp(track.GroundText, 128),
                ConditionInPlacesText = Clamp(track.ConditionInPlacesText, 128),
                GoingStick = track.GoingStick,
                GoingStickUpdatedAt = track.GoingStickUpdatedAt,
                GoingStickComment = Clamp(track.GoingStickComment, 512),
                GroundComment = Clamp(track.GroundComment, 128),
                SourceUpdatedAt = track.UpdatedAt
            };
        }

        private static CourseConditionHistoryEntry MapHistory(
            BhaFixtureInfo fixture,
            BhaConditionHistoryInfo history,
            DateTime capturedUtc)
        {
            var conditions = history.Conditions ?? new BhaConditionsInfo();
            var tracks = (history.Tracks ?? new List<BhaTrackConditionInfo>())
                .Select(MapTrack)
                .ToList();
            string? tracksJson = tracks.Count == 0 ? null : SerializeTracks(tracks);
            var entry = new CourseConditionHistoryEntry
            {
                FixtureYear = fixture.FixtureYear,
                FixtureId = fixture.FixtureId,
                CourseName = Clamp(fixture.CourseName, 256),
                FixtureDate = fixture.FixtureDate.Date,
                SourceTimestamp = history.SourceTimestamp ?? conditions.UpdatedAt,
                TrackType = Clamp(history.TrackType, 32),
                GroundText = Clamp(FirstNonEmpty(
                    conditions.GroundText,
                    tracks.Select(track => track.GroundText).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))), 128),
                ConditionInPlacesText = Clamp(FirstNonEmpty(
                    conditions.ConditionInPlacesText,
                    tracks.Select(track => track.ConditionInPlacesText).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))), 128),
                GoingStick = conditions.GoingStick,
                GoingStickUpdatedAt = conditions.GoingStickUpdatedAt,
                GoingStickComment = Clamp(conditions.GoingStickComment, 512),
                GroundComment = Clean(conditions.GroundComment),
                Rails = Clamp(FirstNonEmpty(conditions.Rails, fixture.Rails), 2000),
                Stalls = Clamp(FirstNonEmpty(conditions.Stalls, fixture.Stalls), 1000),
                WateringStatus = Clamp(conditions.WateringStatus, 128),
                Watering = Clamp(conditions.Watering, 2000),
                Weather = Clamp(FirstNonEmpty(conditions.WeatherComment, conditions.Weather), 2000),
                Abandoned = conditions.Abandoned,
                AbandonmentText = Clamp(conditions.AbandonmentText, 1000),
                TracksJson = tracksJson,
                FetchedUtc = capturedUtc
            };
            entry.ContentHash = ComputeHistoryHash(entry);
            return entry;
        }

        private static string SerializeTracks(IEnumerable<CourseConditionTrackSnapshot> tracks)
        {
            var ordered = tracks
                .OrderBy(track => track.RaceType, StringComparer.OrdinalIgnoreCase)
                .ThenBy(track => track.SourceTrackId)
                .ThenBy(track => track.SubTrack, StringComparer.OrdinalIgnoreCase)
                .ThenBy(track => track.SubCourse, StringComparer.OrdinalIgnoreCase)
                .Select(track => new
                {
                    track.SourceTrackId,
                    track.RaceType,
                    track.SubTrack,
                    track.SubCourse,
                    track.GroundText,
                    track.ConditionInPlacesText,
                    track.GoingStick,
                    track.GoingStickUpdatedAt,
                    track.GoingStickComment,
                    track.GroundComment,
                    track.SourceUpdatedAt
                })
                .ToList();
            return JsonSerializer.Serialize(ordered);
        }

        private static BhaTrackConditionInfo? FindTrack(
            IReadOnlyList<BhaTrackConditionInfo>? tracks,
            string? raceType)
        {
            if (tracks is null || tracks.Count == 0)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(raceType))
            {
                var exact = tracks.FirstOrDefault(track =>
                    string.Equals(track.RaceType, raceType, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                {
                    return exact;
                }

                var contains = tracks.FirstOrDefault(track =>
                    !string.IsNullOrWhiteSpace(track.RaceType) &&
                    (track.RaceType.Contains(raceType, StringComparison.OrdinalIgnoreCase) ||
                     raceType.Contains(track.RaceType, StringComparison.OrdinalIgnoreCase)));
                if (contains is not null)
                {
                    return contains;
                }
            }

            return tracks.FirstOrDefault(track => !string.IsNullOrWhiteSpace(track.GroundText));
        }

        private static Dictionary<string, BhaNonRunnerInfo>? BuildNonRunnerLookup(
            BhaNonRunnerRaceInfo? group)
        {
            if (group is null || group.NonRunners.Count == 0)
            {
                return null;
            }

            return group.NonRunners
                .Where(item => !string.IsNullOrWhiteSpace(item.HorseName))
                .GroupBy(item => RunnerMatcher.NormalizeHorseName(item.HorseName), StringComparer.OrdinalIgnoreCase)
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
                .ToDictionary(
                    pair => pair.Key,
                    pair => pair.Last(),
                    StringComparer.OrdinalIgnoreCase);
        }

        private static NonRunnerEvent BuildNonRunnerEvent(
            RacecardSnapshot snapshot,
            string runnerKey,
            long? sourceAnimalId,
            string horseName,
            string normalizedHorseName,
            byte? cloth,
            byte? draw,
            string? reason,
            DateTime? declaredAt,
            DateTime capturedUtc)
        {
            return new NonRunnerEvent
            {
                Source = "BHA",
                RaceKey = snapshot.SourceRaceKey,
                RunnerKey = runnerKey,
                FixtureYear = snapshot.FixtureYear,
                FixtureId = snapshot.FixtureId,
                SourceRaceId = snapshot.SourceRaceId,
                DivisionSequence = snapshot.DivisionSequence,
                FixtureDate = snapshot.FixtureDate,
                CourseName = snapshot.CourseName,
                ScheduledOff = snapshot.RaceTime,
                RaceTitle = snapshot.RaceName,
                SourceAnimalId = sourceAnimalId,
                HorseName = horseName,
                NormalizedHorseName = normalizedHorseName,
                ClothNumber = cloth,
                Draw = draw,
                Reason = reason,
                DeclaredAt = declaredAt,
                FirstObservedUtc = capturedUtc,
                LastObservedUtc = capturedUtc
            };
        }

        private static string RunnerKey(long? animalId, string normalizedHorseName, byte? cloth)
        {
            return animalId.HasValue && animalId.Value > 0
                ? $"animal:{animalId.Value.ToString(CultureInfo.InvariantCulture)}"
                : $"name:{normalizedHorseName}|cloth:{(cloth?.ToString(CultureInfo.InvariantCulture) ?? "0")}";
        }

        private static string? FormatTrackCondition(BhaTrackConditionInfo? track)
        {
            if (track is null)
            {
                return null;
            }

            return FormatConditions(track.GroundText, track.ConditionInPlacesText);
        }

        private static string? FormatConditions(string? groundValue, string? inPlacesValue)
        {
            string? ground = Clean(groundValue);
            string? inPlaces = Clean(inPlacesValue);
            if (string.IsNullOrWhiteSpace(ground))
            {
                return inPlaces;
            }

            if (string.IsNullOrWhiteSpace(inPlaces))
            {
                return ground;
            }

            bool alreadyHasPhrase = inPlaces.Contains("in places", StringComparison.OrdinalIgnoreCase);
            return alreadyHasPhrase
                ? $"{ground} ({inPlaces})"
                : $"{ground} ({inPlaces} in places)";
        }

        private static string? Clamp(string? value, int maxLength)
        {
            string? cleaned = Clean(value);
            if (cleaned is null)
            {
                return null;
            }

            return cleaned.Length <= maxLength ? cleaned : cleaned[..maxLength];
        }

        private static string? NormalizeSurface(string? value)
        {
            string? cleaned = Clean(value);
            if (cleaned is null)
            {
                return null;
            }

            return cleaned.ToUpperInvariant() switch
            {
                "TURF" => "Turf",
                "AWT" => "Allweather",
                "ALL WEATHER" or "ALLWEATHER" => "Allweather",
                "DIRT" => "Dirt",
                _ => cleaned
            };
        }

        private static string? FirstNonEmpty(params string?[] values)
        {
            foreach (var value in values)
            {
                string? cleaned = Clean(value);
                if (!string.IsNullOrWhiteSpace(cleaned))
                {
                    return cleaned;
                }
            }

            return null;
        }

        private static string? JoinNonEmpty(string separator, params string?[] values)
        {
            var parts = values
                .Select(Clean)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .ToList();
            return parts.Count == 0 ? null : string.Join(separator, parts);
        }

        private static string? Clean(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string trimmed = value.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        private static string? FormatNumber(double? value)
            => value.HasValue && double.IsFinite(value.Value)
                ? value.Value.ToString("0.####", CultureInfo.InvariantCulture)
                : null;

        private static string? FormatDateTime(DateTime? value)
            => value?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        private static string Sha256(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            byte[] hash = SHA256.HashData(bytes);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static byte? ToByte(int? value, bool allowZero)
        {
            if (!value.HasValue)
            {
                return null;
            }

            if (value.Value == 0)
            {
                return allowZero ? (byte)0 : null;
            }

            return value.Value is > 0 and <= byte.MaxValue ? (byte)value.Value : null;
        }

        private static short? ToShort(int? value)
            => value is >= short.MinValue and <= short.MaxValue ? (short)value.Value : null;

        private static short ClampShort(int value)
            => (short)Math.Clamp(value, short.MinValue, short.MaxValue);

        private static string Truncate(string value, int maxLength)
            => value.Length <= maxLength ? value : value[..maxLength];
    }
}
