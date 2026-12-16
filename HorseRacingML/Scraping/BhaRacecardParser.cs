using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using HorseRacingML.Models;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Pure JSON parsing and value normalisation for the BHA public racecard
    /// feed. Kept separate from the HTTP client and SQL repository so it can be
    /// exercised against captured payloads without network or database access.
    /// </summary>
    public static class BhaRacecardParser
    {
        private static readonly Regex WeightHyphen = new(
            @"^\s*(\d{1,2})\s*[-\u2013]\s*(\d{1,2})\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex WeightStones = new(
            @"^\s*(\d{1,2})\s*st\s*(\d{1,2})?\s*(?:lbs?|pounds?)?\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex GoingStickInText = new(
            @"GoingStick\s*[:\-]?\s*(\d+(?:\.\d+)?)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex AppJsScriptRegex = new(
            @"<script[^>]+src=[""']([^""']*angular/app\.js[^""']*)[""']",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Regex BearerRegex = new(
            @"Bearer\s+([A-Za-z0-9|._\-]+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Lazy<TimeZoneInfo> UkTimeZone = new(FindUkTimeZone);

        public static IReadOnlyList<BhaFixtureInfo> ParseFixtures(JsonElement root)
        {
            var results = new List<BhaFixtureInfo>();
            if (!TryGetDataArray(root, out var data))
            {
                return results;
            }

            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int? fixtureId = GetInt(item, "fixtureId");
                if (!fixtureId.HasValue)
                {
                    continue;
                }

                int? fixtureYear = GetInt(item, "fixtureYear");
                DateTime? fixtureDate = ParseDateTime(GetStringLike(item, "fixtureDate"));
                if (!fixtureYear.HasValue || !fixtureDate.HasValue)
                {
                    continue;
                }

                results.Add(new BhaFixtureInfo
                {
                    FixtureId = fixtureId.Value,
                    FixtureYear = fixtureYear.Value,
                    FixtureDate = fixtureDate.Value.Date,
                    MeetingId = GetInt(item, "meetingId"),
                    SourceCourseId = GetInt(item, "courseId"),
                    CourseName = Clean(GetStringLike(item, "courseName")),
                    FixtureType = Clean(GetStringLike(item, "fixtureType")),
                    RacingTrackType = Clean(GetStringLike(item, "racingTrackType")),
                    GoingText = Clean(GetStringLike(item, "going")),
                    Rails = Clean(GetStringLike(item, "rail")),
                    Stalls = Clean(GetStringLike(item, "stalls")),
                    Weather = Clean(GetStringLike(item, "weather")),
                    Other = Clean(GetStringLike(item, "other")),
                    NumberOfRaces = GetInt(item, "numberOfRaces"),
                    FirstRaceLocal = ParseDateTime(GetStringLike(item, "firstRace"))
                });
            }

            return results;
        }

        public static BhaGoingInfo? ParseGoing(JsonElement root, int fallbackYear, int fallbackFixtureId)
        {
            if (!TryGetDataObject(root, out var data))
            {
                return null;
            }

            var going = new BhaGoingInfo
            {
                FixtureId = GetInt(data, "fixtureId") ?? fallbackFixtureId,
                FixtureYear = GetInt(data, "fixtureYear") ?? fallbackYear,
                FixtureDate = ParseDateTime(GetStringLike(data, "fixtureDate")),
                SourceCourseId = GetInt(data, "courseId"),
                FixtureType = Clean(GetStringLike(data, "fixtureType")),
                Conditions = ParseConditions(data),
                Tracks = ParseTracks(data)
            };

            if (TryGetProperty(data, "conditionsHistory", out var history) &&
                history.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in history.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var conditions = ParseConditions(item);
                    var tracks = ParseTracks(item);
                    DateTime? sourceTimestamp = conditions.UpdatedAt
                        ?? ParseDateTime(GetStringLike(item, "creationTimestamp"));
                    going.History.Add(new BhaConditionHistoryInfo
                    {
                        SourceTimestamp = sourceTimestamp,
                        TrackType = Clean(GetStringLike(item, "trackType")),
                        Conditions = conditions,
                        Tracks = tracks
                    });
                }
            }

            return going;
        }

        public static IReadOnlyList<BhaRaceInfo> ParseRaces(JsonElement root)
        {
            var results = new List<BhaRaceInfo>();
            if (!TryGetDataArray(root, out var data))
            {
                return results;
            }

            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int? raceId = GetInt(item, "raceId");
                int? year = GetInt(item, "yearOfRace");
                DateTime? raceDate = ParseDateTime(GetStringLike(item, "raceDate"));
                if (!raceId.HasValue || !raceDate.HasValue)
                {
                    continue;
                }

                results.Add(new BhaRaceInfo
                {
                    RaceId = raceId.Value,
                    YearOfRace = year ?? raceDate.Value.Year,
                    DivisionSequence = GetInt(item, "divisionSequence") ?? 0,
                    RaceDate = raceDate.Value.Date,
                    RaceTime = ParseTimeSpan(GetStringLike(item, "raceTime")),
                    RaceName = Clean(GetStringLike(item, "raceName")),
                    RaceType = Clean(GetStringLike(item, "raceType")),
                    RaceCriteriaRaceType = Clean(GetStringLike(item, "raceCriteriaRaceType")),
                    AgeLimit = Clean(GetStringLike(item, "ageLimit")),
                    RatingBand = Clean(GetStringLike(item, "ratingBand")),
                    RaceClass = ToByte(GetInt(item, "raceClass")),
                    DistanceValue = GetInt(item, "distanceValue"),
                    DistanceText = Clean(GetStringLike(item, "distanceText")),
                    RawDistanceText = Clean(GetStringLike(item, "rawDistanceText")),
                    DistanceChange = GetInt(item, "distanceChange"),
                    DistanceChangeText = Clean(GetStringLike(item, "distanceChangeText")),
                    PrizeAmount = GetDecimal(item, "prizeAmount"),
                    PrizeCurrency = Clean(GetStringLike(item, "prizeCurrency")),
                    GoingText = Clean(GetStringLike(item, "goingText")),
                    Surface = Clean(GetStringLike(item, "trackType")),
                    Abandoned = (GetInt(item, "abandonedReasonCode") ?? 0) != 0
                });
            }

            return results;
        }

        public static IReadOnlyList<BhaEntryInfo> ParseEntries(JsonElement root)
        {
            var results = new List<BhaEntryInfo>();
            if (!TryGetDataArray(root, out var data))
            {
                return results;
            }

            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                results.Add(new BhaEntryInfo
                {
                    RaceId = GetInt(item, "raceId") ?? 0,
                    YearOfRace = GetInt(item, "yearOfRace") ?? 0,
                    DivisionSequence = GetInt(item, "divisionSequence") ?? 0,
                    AnimalId = GetLong(item, "animalId"),
                    RacehorseName = Clean(GetStringLike(item, "racehorseName")),
                    AgeYears = GetInt(item, "ageYears"),
                    ClothNumber = GetInt(item, "clothNumber"),
                    DrawnStall = GetInt(item, "drawnStall"),
                    ReserveNumber = GetInt(item, "reserveNumber"),
                    BhaRating = GetInt(item, "bhaRating"),
                    WeightValue = Clean(GetStringLike(item, "weightValue")),
                    WeightText = Clean(GetStringLike(item, "weightText")),
                    PenaltyValue = GetInt(item, "penaltyValue"),
                    SexType = Clean(GetStringLike(item, "sexType")),
                    NonRunnerDeclaredReason = Clean(GetStringLike(item, "nonRunnerDeclaredReason")),
                    NonRunnerDeclaredDate = Clean(GetStringLike(item, "nonRunnerDeclaredDate")),
                    NonRunnerDeclaredTime = Clean(GetStringLike(item, "nonRunnerDeclaredTime")),
                    RunnerFlag = GetInt(item, "runner"),
                    Status = Clean(GetStringLike(item, "status")),
                    EntryStatus = Clean(GetStringLike(item, "entryStatus")),
                    JockeyId = GetLong(item, "jockeyId"),
                    JockeyName = Clean(GetStringLike(item, "jockeyName")),
                    JockeyClaiming = GetInt(item, "weightsJockeyClaiming"),
                    TrainerId = GetLong(item, "trainerId"),
                    TrainerName = Clean(GetStringLike(item, "trainerName")),
                    HeadGearWearingCode = Clean(GetStringLike(item, "headGearWearingCode")),
                    HeadGearDescription = Clean(GetStringLike(item, "headGearDescription")),
                    HeadGearAbbreviation = Clean(GetStringLike(item, "headGearAbbreviation")),
                    WindSurgeryFirstRun = GetNullableBool(item, "windSurgeryFirstRun"),
                    CourseWinner = GetNullableBool(item, "courseWinner"),
                    DistanceWinner = GetNullableBool(item, "distanceWinner")
                });
            }

            return results;
        }

        /// <summary>
        /// Older BHA race archives do not expose the live /entries endpoint
        /// (it returns 422). The /results endpoint is available for those years
        /// and carries runner identity, draw, age, sex, headgear, trainer,
        /// jockey and non-runner declaration fields. Ratings/weights that are
        /// absent remain null and are surfaced by missing indicators.
        /// </summary>
        public static IReadOnlyList<BhaEntryInfo> ParseResultsAsEntries(JsonElement root)
        {
            var results = new List<BhaEntryInfo>();
            if (!TryGetDataArray(root, out var data))
            {
                return results;
            }

            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                int? rating = GetInt(item, "ratingFlat")
                    ?? GetInt(item, "ratingHurdle")
                    ?? GetInt(item, "ratingChase")
                    ?? GetInt(item, "ratingAwt");

                results.Add(new BhaEntryInfo
                {
                    RaceId = GetInt(item, "raceId") ?? 0,
                    YearOfRace = GetInt(item, "yearOfRace") ?? 0,
                    DivisionSequence = GetInt(item, "divisionSequence") ?? 0,
                    AnimalId = GetLong(item, "animalId"),
                    RacehorseName = Clean(GetStringLike(item, "racehorseName")),
                    AgeYears = GetInt(item, "age"),
                    ClothNumber = GetInt(item, "clothNumber"),
                    DrawnStall = GetInt(item, "drawnStall"),
                    ReserveNumber = GetInt(item, "reserveNoOfEntry"),
                    BhaRating = rating,
                    PenaltyValue = null,
                    SexType = Clean(GetStringLike(item, "sex")),
                    NonRunnerDeclaredReason = Clean(GetStringLike(item, "nonRunnerDeclaredReason")),
                    NonRunnerDeclaredDate = Clean(GetStringLike(item, "nonRunnerDeclaredDate")),
                    NonRunnerDeclaredTime = Clean(GetStringLike(item, "nonRunnerDeclaredTime")),
                    RunnerFlag = GetInt(item, "runner"),
                    Status = Clean(GetStringLike(item, "status")),
                    JockeyId = GetLong(item, "jockeyId"),
                    JockeyName = Clean(GetStringLike(item, "jockeyName")),
                    TrainerId = GetLong(item, "trainerId"),
                    TrainerName = Clean(GetStringLike(item, "trainerName")),
                    HeadGearWearingCode = Clean(GetStringLike(item, "headGearWearingCode"))
                });
            }

            return results;
        }

        public static IReadOnlyList<BhaNonRunnerRaceInfo> ParseNonRunners(JsonElement root)
        {
            var results = new List<BhaNonRunnerRaceInfo>();
            if (!TryGetDataArray(root, out var data))
            {
                return results;
            }

            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var group = new BhaNonRunnerRaceInfo
                {
                    RaceTitle = Clean(GetStringLike(item, "raceTitle")),
                    RaceDate = ParseDateTime(GetStringLike(item, "raceDate")),
                    RaceTime = ParseTimeSpan(GetStringLike(item, "raceTime"))
                };

                if (TryGetProperty(item, "nonrunners", out var nonRunners) &&
                    nonRunners.ValueKind == JsonValueKind.Array)
                {
                    foreach (var runner in nonRunners.EnumerateArray())
                    {
                        if (runner.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        string? declaredDate = Clean(GetStringLike(runner, "declaredDate"));
                        string? declaredTime = Clean(GetStringLike(runner, "declaredTime"));
                        group.NonRunners.Add(new BhaNonRunnerInfo
                        {
                            HorseName = Clean(GetStringLike(runner, "horseName")),
                            DeclaredDate = declaredDate,
                            DeclaredTime = declaredTime,
                            DeclaredReason = Clean(GetStringLike(runner, "declaredReason")),
                            DeclaredAt = CombineDateAndTime(declaredDate, declaredTime)
                        });
                    }
                }

                results.Add(group);
            }

            return results;
        }

        public static short? ParseWeightLbs(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string text = value.Trim();
            var hyphen = WeightHyphen.Match(text);
            if (hyphen.Success)
            {
                int stones = int.Parse(hyphen.Groups[1].Value, CultureInfo.InvariantCulture);
                int pounds = int.Parse(hyphen.Groups[2].Value, CultureInfo.InvariantCulture);
                return ToPounds(stones, pounds);
            }

            var stonesMatch = WeightStones.Match(text);
            if (stonesMatch.Success)
            {
                int stones = int.Parse(stonesMatch.Groups[1].Value, CultureInfo.InvariantCulture);
                int pounds = stonesMatch.Groups[2].Success
                    ? int.Parse(stonesMatch.Groups[2].Value, CultureInfo.InvariantCulture)
                    : 0;
                return ToPounds(stones, pounds);
            }

            return null;
        }

        public static double? ParseGoingStick(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (double.TryParse(
                    value.Trim(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out double parsed) &&
                double.IsFinite(parsed))
            {
                return parsed;
            }

            var match = GoingStickInText.Match(value);
            if (match.Success &&
                double.TryParse(
                    match.Groups[1].Value,
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out parsed) &&
                double.IsFinite(parsed))
            {
                return parsed;
            }

            return null;
        }

        public static double? ExtractGoingStickFromText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var match = GoingStickInText.Match(value);
            return match.Success &&
                   double.TryParse(
                       match.Groups[1].Value,
                       NumberStyles.Float,
                       CultureInfo.InvariantCulture,
                       out double parsed) &&
                   double.IsFinite(parsed)
                ? parsed
                : null;
        }

        public static DateTime? ParseDateTime(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string text = value.Trim();
            string[] formats =
            {
                "yyyy-MM-dd HH:mm:ss",
                "yyyy-MM-ddTHH:mm:ss",
                "yyyy-MM-dd HH:mm",
                "yyyy-MM-ddTHH:mm",
                "yyyy-MM-dd",
                "dd-MM-yyyy HH:mm:ss",
                "dd-MM-yyyy HH:mm"
            };
            if (DateTime.TryParseExact(
                    text,
                    formats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime parsed))
            {
                return parsed;
            }

            if (DateTimeOffset.TryParse(
                    text,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces,
                    out DateTimeOffset parsedOffset))
            {
                return parsedOffset.DateTime;
            }

            return DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out parsed)
                ? parsed
                : null;
        }

        public static TimeSpan? ParseTimeSpan(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string text = value.Trim();
            if (TimeSpan.TryParseExact(
                    text,
                    new[] { @"hh\:mm\:ss", @"h\:mm\:ss", @"hh\:mm", @"h\:mm" },
                    CultureInfo.InvariantCulture,
                    out TimeSpan parsed))
            {
                return parsed;
            }

            return TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out parsed)
                ? parsed
                : null;
        }

        public static DateTime? CombineDateAndTime(string? date, string? time)
        {
            if (string.IsNullOrWhiteSpace(date))
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(time))
            {
                return ParseDateTime(date);
            }

            if (DateTime.TryParseExact(
                    date.Trim(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime datePart) &&
                TimeSpan.TryParse(time.Trim(), CultureInfo.InvariantCulture, out TimeSpan timePart))
            {
                return datePart.Date.Add(timePart);
            }

            return ParseDateTime($"{date.Trim()} {time.Trim()}");
        }

        public static bool IsNonRunnerStatus(string? status)
        {
            if (string.IsNullOrWhiteSpace(status))
            {
                return false;
            }

            string normalized = status.Trim().Replace("-", string.Empty).Replace(" ", string.Empty);
            return normalized.Equals("nonrunner", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("withdrawn", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("withdrew", StringComparison.OrdinalIgnoreCase)
                || normalized.Equals("nr", StringComparison.OrdinalIgnoreCase);
        }

        public static string? SplitCountrySuffix(string? horseName, out string baseName, out string? countrySuffix)
        {
            baseName = string.Empty;
            countrySuffix = null;
            if (string.IsNullOrWhiteSpace(horseName))
            {
                return null;
            }

            string trimmed = horseName.Trim();
            var match = Regex.Match(trimmed, @"^(?<base>.*?)\s*\((?<suffix>[A-Za-z]{2,4})\)\s*$");
            if (match.Success)
            {
                baseName = match.Groups["base"].Value.Trim();
                countrySuffix = match.Groups["suffix"].Value.Trim().ToUpperInvariant();
            }
            else
            {
                baseName = trimmed;
            }

            return baseName.Length > 0 ? baseName : null;
        }

        public static string? ExtractAppJsUrlFromPage(string? html, string? pageUrl)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            var match = AppJsScriptRegex.Match(html);
            if (!match.Success)
            {
                return null;
            }

            string src = match.Groups[1].Value.Trim();
            if (Uri.TryCreate(src, UriKind.Absolute, out var absolute))
            {
                return absolute.ToString();
            }

            if (!string.IsNullOrWhiteSpace(pageUrl) &&
                Uri.TryCreate(new Uri(pageUrl, UriKind.Absolute), src, out var resolved))
            {
                return resolved.ToString();
            }

            return null;
        }

        public static string? ExtractBearerTokenFromAppJs(string? script)
        {
            if (string.IsNullOrWhiteSpace(script))
            {
                return null;
            }

            foreach (var rawLine in script.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("//", StringComparison.Ordinal) ||
                    line.StartsWith("*", StringComparison.Ordinal) ||
                    line.StartsWith("/*", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!line.Contains("Authorization", StringComparison.OrdinalIgnoreCase) ||
                    !line.Contains("Bearer", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var match = BearerRegex.Match(line);
                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }

            return null;
        }

        public static DateTime ToUkLocal(DateTime utc)
        {
            var unspecifiedUtc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
            return TimeZoneInfo.ConvertTimeFromUtc(unspecifiedUtc, UkTimeZone.Value);
        }

        public static DateTimeOffset ToUkOffset(DateTime local)
        {
            var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            return new DateTimeOffset(unspecified, UkTimeZone.Value.GetUtcOffset(unspecified));
        }

        private static TimeZoneInfo FindUkTimeZone()
        {
            foreach (var id in new[] { "Europe/London", "GMT Standard Time" })
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(id);
                }
                catch (TimeZoneNotFoundException)
                {
                }
                catch (InvalidTimeZoneException)
                {
                }
            }

            return TimeZoneInfo.Utc;
        }

        private static BhaConditionsInfo ParseConditions(JsonElement owner)
        {
            var conditions = new BhaConditionsInfo();
            if (!TryGetProperty(owner, "conditions", out var element) ||
                element.ValueKind != JsonValueKind.Object)
            {
                if (owner.ValueKind == JsonValueKind.Object &&
                    TryGetProperty(owner, "groundText", out _))
                {
                    element = owner;
                }
                else
                {
                    return conditions;
                }
            }

            conditions.GroundText = Clean(GetDescription(element, "groundText"));
            conditions.GroundComment = Clean(GetStringLike(element, "groundComment"));
            conditions.ConditionInPlacesText = Clean(GetDescription(element, "conditionInPlacesText"));
            conditions.GoingStick = ParseGoingStick(GetStringLike(element, "goingStick"));
            conditions.GoingStickUpdatedAt = ParseDateTime(GetStringLike(element, "goingStickUpdatedAt"));
            conditions.GoingStickComment = Clean(GetStringLike(element, "goingStickComment"));
            conditions.Rails = Clean(GetStringLike(element, "rails"));
            conditions.Stalls = Clean(GetStringLike(element, "stalls"));
            conditions.Weather = Clean(GetStringLike(element, "weather"));
            conditions.WeatherComment = Clean(GetStringLike(element, "weatherComment"));
            conditions.Other = Clean(GetStringLike(element, "other"));
            conditions.InspectionStatus = Clean(GetStringLike(element, "inspectionStatus"));
            conditions.InspectionComment = Clean(GetStringLike(element, "inspectionComment"));
            conditions.PreCautionary = Clean(GetStringLike(element, "preCautionary"));
            conditions.WateringStatus = Clean(GetStringLike(element, "wateringStatus"));
            conditions.Watering = Clean(GetStringLike(element, "watering"));
            conditions.AbandonmentText = Clean(GetStringLike(element, "abandonmentText"));
            conditions.Abandoned = !string.IsNullOrWhiteSpace(conditions.AbandonmentText)
                || !IsNullOrJsonNull(element, "abandonment")
                || !string.IsNullOrWhiteSpace(GetStringLike(element, "abandonedWhen"));
            conditions.LowSunProvision = Clean(GetStringLike(element, "lowSunProvision"));
            conditions.UpdatedAt = ParseDateTime(
                GetStringLike(element, "groundLastUpdatedAt")
                ?? GetStringLike(element, "creationTimestamp"));
            return conditions;
        }

        private static List<BhaTrackConditionInfo> ParseTracks(JsonElement owner)
        {
            var results = new List<BhaTrackConditionInfo>();
            if (!TryGetProperty(owner, "tracks", out var tracks) ||
                (tracks.ValueKind != JsonValueKind.Object && tracks.ValueKind != JsonValueKind.Array))
            {
                return results;
            }

            if (tracks.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in tracks.EnumerateArray())
                {
                    var track = ParseTrack(item, null);
                    if (track is not null)
                    {
                        results.Add(track);
                    }
                }

                return results;
            }

            foreach (var raceTypeProperty in tracks.EnumerateObject())
            {
                if (raceTypeProperty.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var trackProperty in raceTypeProperty.Value.EnumerateObject())
                    {
                        var track = ParseTrack(trackProperty.Value, raceTypeProperty.Name);
                        if (track is not null)
                        {
                            results.Add(track);
                        }
                    }
                }
                else if (raceTypeProperty.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in raceTypeProperty.Value.EnumerateArray())
                    {
                        var track = ParseTrack(item, raceTypeProperty.Name);
                        if (track is not null)
                        {
                            results.Add(track);
                        }
                    }
                }
            }

            return results;
        }

        private static BhaTrackConditionInfo? ParseTrack(JsonElement element, string? outerRaceType)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return new BhaTrackConditionInfo
            {
                TrackId = GetInt(element, "trackId"),
                RaceType = Clean(GetStringLike(element, "raceType")) ?? Clean(outerRaceType),
                SubTrack = Clean(GetStringLike(element, "subTrack")),
                SubCourse = Clean(GetStringLike(element, "subCourse")),
                GroundText = Clean(GetDescription(element, "groundText")),
                GroundComment = Clean(GetStringLike(element, "groundComment")),
                ConditionInPlacesText = Clean(GetDescription(element, "conditionInPlacesText")),
                GoingStick = ParseGoingStick(GetStringLike(element, "goingStick")),
                GoingStickUpdatedAt = ParseDateTime(GetStringLike(element, "goingStickUpdatedAt")),
                GoingStickComment = Clean(GetStringLike(element, "goingStickComment")),
                UpdatedAt = ParseDateTime(GetStringLike(element, "groundLastUpdatedAt"))
            };
        }

        private static bool TryGetDataArray(JsonElement root, out JsonElement data)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                data = root;
                return true;
            }

            if (root.ValueKind == JsonValueKind.Object &&
                TryGetProperty(root, "data", out data) &&
                data.ValueKind == JsonValueKind.Array)
            {
                return true;
            }

            data = default;
            return false;
        }

        private static bool TryGetDataObject(JsonElement root, out JsonElement data)
        {
            if (root.ValueKind == JsonValueKind.Object &&
                TryGetProperty(root, "data", out data))
            {
                if (data.ValueKind == JsonValueKind.Object)
                {
                    return true;
                }

                if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0)
                {
                    data = data[0];
                    return data.ValueKind == JsonValueKind.Object;
                }
            }

            data = default;
            return false;
        }

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                if (element.TryGetProperty(name, out value))
                {
                    return true;
                }

                foreach (var property in element.EnumerateObject())
                {
                    if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        value = property.Value;
                        return true;
                    }
                }
            }

            value = default;
            return false;
        }

        private static string? GetStringLike(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                return null;
            }

            return ValueToString(value);
        }

        private static string? GetDescription(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }

            if (value.ValueKind == JsonValueKind.Object)
            {
                if (TryGetProperty(value, "description", out var description))
                {
                    return ValueToString(description);
                }

                if (TryGetProperty(value, "text", out var text))
                {
                    return ValueToString(text);
                }
            }

            return null;
        }

        private static string? ValueToString(JsonElement value)
        {
            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.Object => TryGetProperty(value, "description", out var description)
                    ? ValueToString(description)
                    : null,
                _ => null
            };
        }

        private static int? GetInt(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String &&
                int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.True)
            {
                return 1;
            }

            if (value.ValueKind == JsonValueKind.False)
            {
                return 0;
            }

            return null;
        }

        private static long? GetLong(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String &&
                long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            {
                return number;
            }

            return null;
        }

        private static decimal? GetDecimal(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number))
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String &&
                decimal.TryParse(value.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out number))
            {
                return number;
            }

            return null;
        }

        private static bool? GetNullableBool(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number when value.TryGetInt32(out int number) => number != 0,
                JsonValueKind.String => value.GetString()?.Trim().ToLowerInvariant() switch
                {
                    "true" or "1" or "yes" or "y" or "t" => true,
                    "false" or "0" or "no" or "n" or "f" => false,
                    _ => null
                },
                _ => null
            };
        }

        private static bool IsNullOrJsonNull(JsonElement element, string name)
        {
            return !TryGetProperty(element, name, out var value) ||
                   value.ValueKind == JsonValueKind.Null ||
                   value.ValueKind == JsonValueKind.Undefined ||
                   (value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())) ||
                   (value.ValueKind == JsonValueKind.Object && !value.EnumerateObject().Any());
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

        private static short? ToPounds(int stones, int pounds)
        {
            if (stones < 0 || stones > 30 || pounds < 0 || pounds > 14)
            {
                return null;
            }

            int total = stones * 14 + pounds;
            return total is >= 0 and <= short.MaxValue ? (short)total : null;
        }

        private static byte? ToByte(int? value)
            => value is >= 0 and <= byte.MaxValue ? (byte)value.Value : null;
    }
}
