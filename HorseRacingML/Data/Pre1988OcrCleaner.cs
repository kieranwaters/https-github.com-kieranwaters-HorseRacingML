using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HorseRacingML.Models;
using HorseRacingML.Scraping;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Deterministic cleaning pass over the pre-1988 OCR staging tables. It
    /// removes non-result/non-UK sources, cleans titles and names, validates
    /// dates and finish positions, deduplicates horse entries and near-duplicate
    /// races, and writes a separate cleaned layer. Raw staging data is never
    /// modified by this class.
    /// </summary>
    public sealed class Pre1988OcrCleaner
    {
        private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex LeadingWeekdayRegex = new(
            @"^(?:on\s+)?(?:(?:mon|tue|wed|thu|fri|sat|sun|tubs|thubs|tnti|ffti|fhti|fbidat|thues)[a-z]{0,8}\b[.,\-:;^]+|(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)\b[\s,.\-]*)\s*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LeadingOrdinalDateRegex = new(
            @"^(?:the\s+)?\d{1,2}(?:st|nd|rd|th)?(?:\s+of)?\s+(?:jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|jun(?:e)?|jul(?:y)?|aug(?:ust)?|sep(?:t(?:ember)?)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\b[.,\s\-]*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LeadingMonthDateRegex = new(
            @"^(?:the\s+)?(?:jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|jun(?:e)?|jul(?:y)?|aug(?:ust)?|sep(?:t(?:ember)?)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)\s+(?:the\s+)?\d{1,2}(?:st|nd|rd|th)?\b[.,\s\-]*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex LeadingDayRegex = new(
            @"^(?:the\s+)?\d{1,2}(?:st|nd|rd|th)\b[.,\s\-]*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex TitleBoundaryRegex = new(
            @",|;|\s+for\s+|\s+(?:value|entrance|weight|weights|winner|second|third|fourth|each|about|added|with)\b|\s+of\b[.\s]+(?=(?:\d|[£$]|a\s|an\s|one\b|two\b|three\b|four\b|five\b|six\b|seven\b|eight\b|nine\b|ten\b|the\b|added\b|sovereigns?\b|guineas?\b|sov\b|sot\b|gs\b|boy\b|soy\b|\S{1,8}(?:gs|g8|sov|sot|soy|boy|guineas?|sovereigns?)\b|(?:\S{1,6}\s+){1,2}(?:sov|sot|soy|gs|guineas?|sovereigns?)\b))",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RaceKeywordRegex = new(
            @"\b(stakes?|stake|plate|cup|sweepstakes?|handicap|purse|match|derby|oaks|leger|guineas|hurdle|chase|chose|steeple|welter|maiden|selling|nursery|trial|produce|subscription|race)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex ContinuationPrefixRegex = new(
            @"^(?:saved|save|second|third|fourth|winner|owner|also|and|or|of|by|out|receive|received|paid|pay|back|beaten|horse|same|other|for|in|to|all|never|neyer|not\b|lid|ld|mr|mrs|sir|capt|col|major|lord|duke|earl|who\b|named\b|stakes\b|subscription\b|handicap\s+race|chase\s+course|leger\s+course|first\s+class\s+of\s+the\s+stakes|the\s+second|the\s+third|the\s+owner|the\s+winner|one\s+mile|two\s+miles|three\s+miles|four\s+miles|plate\b[.,])",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex InvalidTitlePhraseRegex = new(
            @"\b(?:never\s+won|won\s+a|saved\s+his|saved\s+her|received|entitled\s+to|to\s+receive|owner\s+of\s+the|second\s+horse|third\s+horse|back\s+his|handicap\s+race|subscribers?|snhs?|subs\.?)\b|(?:^|\s)course\s*[.)]*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex NonHorseNameCharsRegex = new(@"[^A-Za-z' \-]", RegexOptions.Compiled);
        private static readonly Regex NonOwnerNameCharsRegex = new(@"[^A-Za-z.'& \-]", RegexOptions.Compiled);
        private static readonly Regex NonJockeyNameCharsRegex = new(@"[^A-Za-z.'\- ]", RegexOptions.Compiled);
        private static readonly Regex DigitsRegex = new(@"\d", RegexOptions.Compiled);

        private static readonly HashSet<string> NonHorseNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "The", "By", "Mr", "Mrs", "Sir", "Lord", "Ld", "Duke", "Earl", "Major", "Col", "Capt",
            "Dead", "Walked", "Also", "Even", "First", "Second", "Third", "Fourth", "Sister",
            "Brother", "Dam", "Sire", "Out", "Own", "Plate", "Stakes", "Sweepstakes", "Match",
            "Handicap", "Cup", "Purse", "Trial", "Maiden", "Selling", "Nursery", "Produce",
            "A", "An", "Of", "And", "Or", "To", "In", "On", "At"
        };

        private static readonly HashSet<string> DescriptorTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "Br", "Ch", "Bl", "Cb", "Gr", "Bay", "Horfe", "Horse", "Colt", "Filly", "Mare",
            "Gelding", "Chestnut", "Brown", "Black", "Grey", "Gray", "Roan", "Che", "Chef",
            "Eh", "Hi", "Oh", "Hr", "St"
        };

        private static readonly HashSet<string> GibberishTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "Br", "Ch", "Bl", "Cb", "Gr", "Che", "Chef", "Eh", "Hi", "Oh", "Hr", "St", "Horfe"
        };

        public Pre1988CleanResult Clean(
            IReadOnlyList<Pre1988StagedSource> sources,
            IReadOnlyList<Pre1988StagedRace> races,
            IReadOnlyDictionary<long, List<Pre1988StagedRunner>> runnersByRace)
        {
            var result = new Pre1988CleanResult
            {
                SourcesLoaded = sources?.Count ?? 0,
                RaceCandidatesLoaded = races?.Count ?? 0,
                RunnerCandidatesLoaded = runnersByRace?.Values.Sum(list => list.Count) ?? 0
            };
            if (sources is null || races is null)
            {
                return result;
            }

            var sourceMap = sources.ToDictionary(source => source.OcrSourceId);
            var eligibleSources = new HashSet<long>();
            foreach (var source in sources)
            {
                if (IsEligibleSource(source, out string reason))
                {
                    eligibleSources.Add(source.OcrSourceId);
                }
                else
                {
                    result.SourcesExcluded++;
                    result.ExcludedSourceNotes.Add($"{source.Identifier}: {reason}");
                }
            }

            result.SourcesEligible = eligibleSources.Count;
            var candidates = new List<RaceCandidateInternal>();

            foreach (var race in races)
            {
                if (!eligibleSources.Contains(race.OcrSourceId) ||
                    !sourceMap.TryGetValue(race.OcrSourceId, out var source))
                {
                    result.RacesDroppedSource++;
                    continue;
                }

                var titleResult = CleanRaceTitle(race.RaceTitle);
                if (!titleResult.IsUsable)
                {
                    result.RacesDroppedTitle++;
                    continue;
                }

                var runners = new Dictionary<string, Pre1988CleanRunnerRecord>(StringComparer.OrdinalIgnoreCase);
                List<Pre1988StagedRunner> stagedRunners = runnersByRace is not null &&
                    runnersByRace.TryGetValue(race.OcrRaceCandidateId, out var foundRunners)
                    ? foundRunners
                    : new List<Pre1988StagedRunner>();
                foreach (var staged in stagedRunners)
                {
                        string? cleanHorse = CleanHorseName(staged.HorseName);
                        if (cleanHorse is null)
                        {
                            result.RunnersDropped++;
                            continue;
                        }

                        string normalizedHorse = RunnerMatcher.NormalizeHorseName(cleanHorse);
                        if (normalizedHorse.Length < 2)
                        {
                            result.RunnersDropped++;
                            continue;
                        }

                        var record = new Pre1988CleanRunnerRecord
                        {
                            OcrRunnerCandidateId = staged.OcrRunnerCandidateId,
                            SequenceNo = staged.SequenceNo,
                            HorseName = cleanHorse,
                            NormalizedHorseName = normalizedHorse,
                            OwnerName = CleanOwnerName(staged.OwnerName),
                            JockeyName = CleanJockeyName(staged.JockeyName),
                            AgeYears = ParseAgeYears(staged.AgeText),
                            WeightText = CleanWeightText(staged.WeightText),
                            OriginalFinishPosition = staged.FinishPosition,
                            RawLine = CleanShortText(staged.RawLine, 1024),
                            LineNumber = staged.LineNumber,
                            SourceConfidence = staged.Confidence
                        };

                        if (staged.FinishPosition.HasValue)
                        {
                            if (staged.FinishPosition.Value is >= 1 and <= 20)
                            {
                                record.FinishPosition = staged.FinishPosition.Value;
                                record.IsFinishPositionTrusted = true;
                                record.FinishPositionStatus = "OK";
                            }
                            else
                            {
                                record.FinishPositionStatus = "InvalidRange";
                                result.InvalidFinishPositions++;
                            }
                        }

                    if (runners.TryGetValue(normalizedHorse, out var existing))
                    {
                        result.RunnersDuplicateNameRemoved++;
                        if (RunnerScore(record) > RunnerScore(existing))
                        {
                            runners[normalizedHorse] = record;
                        }
                    }
                    else
                    {
                        runners[normalizedHorse] = record;
                    }
                }

                if (runners.Count < 2)
                {
                    result.RacesDroppedTooFewNamedRunners++;
                    continue;
                }

                var duplicatePositions = runners.Values
                    .Where(runner => runner.FinishPosition.HasValue)
                    .GroupBy(runner => runner.FinishPosition!.Value)
                    .Where(group => group.Count() > 1)
                    .ToList();
                bool hasPositionConflict = duplicatePositions.Count > 0;
                if (hasPositionConflict)
                {
                    result.PositionConflicts++;
                    foreach (var group in duplicatePositions)
                    {
                        foreach (var runner in group)
                        {
                            runner.FinishPosition = null;
                            runner.IsFinishPositionTrusted = false;
                            runner.FinishPositionStatus = "DuplicatePosition";
                        }
                    }
                }

                int positionedCount = runners.Values.Count(runner => runner.IsFinishPositionTrusted);
                if (positionedCount < 1)
                {
                    result.RacesDroppedNoPosition++;
                    continue;
                }

                DateTime? acceptedDate = null;
                bool dateAccepted = false;
                if (race.MeetingDate.HasValue)
                {
                    DateTime candidateDate = race.MeetingDate.Value.Date;
                    bool plausibleYear = candidateDate.Year is >= 1753 and <= 1987 &&
                        (!source.SourceYear.HasValue || Math.Abs(source.SourceYear.Value - candidateDate.Year) <= 1);
                    if (plausibleYear)
                    {
                        acceptedDate = candidateDate;
                        dateAccepted = true;
                    }
                    else
                    {
                        result.DatesRejected++;
                    }
                }

                string meetingName = CanonicalMeeting(race.MeetingName);
                if (string.IsNullOrWhiteSpace(meetingName))
                {
                    result.RacesDroppedTitle++;
                    continue;
                }

                var orderedRunners = runners.Values
                    .OrderBy(runner => runner.SequenceNo)
                    .ThenBy(runner => runner.LineNumber)
                    .ToList();
                for (int index = 0; index < orderedRunners.Count; index++)
                {
                    orderedRunners[index].SequenceNo = index + 1;
                }

                int namedCount = orderedRunners.Count;
                bool hasWinner = orderedRunners.Any(runner => runner.FinishPosition == 1);
                int qualityScore = 40;
                if (dateAccepted) qualityScore += 15;
                if (namedCount >= 3) qualityScore += 5;
                if (positionedCount >= 2) qualityScore += 10;
                if (!hasPositionConflict) qualityScore += 10;
                if (hasWinner) qualityScore += 10;
                if (titleResult.HasKeyword) qualityScore += 5;
                qualityScore = Math.Clamp(qualityScore, 0, 100);

                string qualityTier;
                if (dateAccepted && !hasPositionConflict && positionedCount >= 2)
                {
                    qualityTier = "A";
                }
                else if (dateAccepted || (!hasPositionConflict && positionedCount >= 2))
                {
                    qualityTier = "B";
                }
                else
                {
                    qualityTier = "C";
                }

                var cleanRace = new Pre1988CleanRaceRecord
                {
                    OcrRaceCandidateId = race.OcrRaceCandidateId,
                    OcrSourceId = race.OcrSourceId,
                    SourceIdentifier = source.Identifier,
                    SourceYear = source.SourceYear,
                    MeetingName = meetingName,
                    OriginalMeetingName = CleanShortText(race.MeetingName, 128),
                    MeetingDate = acceptedDate,
                    DateAccepted = dateAccepted,
                    RaceTitle = titleResult.Title!,
                    OriginalRaceTitle = CleanShortText(race.RaceTitle, 512),
                    DistanceText = CleanShortText(race.DistanceText, 64),
                    StartLine = race.StartLine,
                    EndLine = race.EndLine,
                    RunnerCount = stagedRunners.Count,
                    NamedRunnerCount = namedCount,
                    PositionedRunnerCount = positionedCount,
                    HasPositionConflict = hasPositionConflict,
                    QualityTier = qualityTier,
                    QualityScore = qualityScore,
                    SourceConfidence = race.Confidence,
                    Runners = orderedRunners
                };

                var horseSet = orderedRunners
                    .Select(runner => runner.NormalizedHorseName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                string dateKey = dateAccepted
                    ? acceptedDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : "Y" + (source.SourceYear?.ToString(CultureInfo.InvariantCulture) ?? "UNKNOWN");
                string dedupeKey = NormalizeKeyPart(meetingName) + "|" + dateKey + "|" + NormalizeRaceTitleKey(titleResult.Title!);
                candidates.Add(new RaceCandidateInternal(cleanRace, horseSet, dedupeKey));
            }

            result.RacesCleanBeforeDedup = candidates.Count;

            var keptInternal = new List<RaceCandidateInternal>();
            foreach (var group in candidates.GroupBy(candidate => candidate.DedupeKey, StringComparer.Ordinal))
            {
                var ordered = group
                    .OrderByDescending(candidate => candidate.Race.QualityScore)
                    .ThenByDescending(candidate => candidate.Race.NamedRunnerCount)
                    .ThenByDescending(candidate => candidate.Race.PositionedRunnerCount)
                    .ThenByDescending(candidate => candidate.Race.SourceConfidence)
                    .ThenBy(candidate => candidate.Race.OcrRaceCandidateId)
                    .ToList();
                var keptInGroup = new List<RaceCandidateInternal>();
                foreach (var candidate in ordered)
                {
                    bool duplicate = keptInGroup.Any(existing => IsLikelyDuplicate(existing.HorseSet, candidate.HorseSet));
                    if (duplicate)
                    {
                        result.RacesDuplicateRemoved++;
                    }
                    else
                    {
                        keptInGroup.Add(candidate);
                    }
                }

                keptInternal.AddRange(keptInGroup);
            }

            result.Races = keptInternal
                .Select(candidate => candidate.Race)
                .OrderBy(race => race.SourceYear)
                .ThenBy(race => race.MeetingDate)
                .ThenBy(race => race.MeetingName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(race => race.RaceTitle, StringComparer.OrdinalIgnoreCase)
                .ThenBy(race => race.OcrRaceCandidateId)
                .ToList();
            result.HistoricalHorses = Pre1988HorseIdentityResolver.Resolve(result.Races);
            result.RunnersClean = result.Races.Sum(race => race.Runners.Count);
            return result;
        }

        private static bool IsEligibleSource(Pre1988StagedSource source, out string reason)
        {
            string id = (source.Identifier ?? string.Empty).ToLowerInvariant();
            string title = (source.Title ?? string.Empty).ToLowerInvariant();

            if (id.StartsWith("calendrierdesco", StringComparison.Ordinal) ||
                title.Contains("calendrier des courses", StringComparison.Ordinal))
            {
                reason = "French racing calendar (outside UK/Ireland target)";
                return false;
            }

            if (id.Contains("american-racing-calendar", StringComparison.Ordinal) ||
                title.Contains("american racing calendar", StringComparison.Ordinal))
            {
                reason = "US racing calendar (outside UK/Ireland target)";
                return false;
            }

            if (id.Contains("history-of-the-racing-calendar-and-stud-book", StringComparison.Ordinal) ||
                id.StartsWith("bwb_", StringComparison.Ordinal) ||
                title.Contains("history of the racing calendar and stud-book", StringComparison.Ordinal))
            {
                reason = "history/stud book, not a race-results calendar";
                return false;
            }

            reason = string.Empty;
            return true;
        }

        public static TitleCleanResult CleanRaceTitle(string? rawTitle)
        {
            if (string.IsNullOrWhiteSpace(rawTitle))
            {
                return new TitleCleanResult(null, false, false);
            }

            string original = NormalizeSpaces(rawTitle);
            string title = original.Trim(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~', '"', '\'');
            for (int pass = 0; pass < 4; pass++)
            {
                string before = title;
                title = title.Trim(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~', '"', '\'');
                title = LeadingWeekdayRegex.Replace(title, string.Empty).TrimStart(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~');
                title = LeadingOrdinalDateRegex.Replace(title, string.Empty).TrimStart(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~');
                title = LeadingMonthDateRegex.Replace(title, string.Empty).TrimStart(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~');
                title = LeadingDayRegex.Replace(title, string.Empty).TrimStart(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~');
                if (string.Equals(before, title, StringComparison.Ordinal))
                {
                    break;
                }
            }

            title = Regex.Replace(title, @"^(?:on\s+)", string.Empty, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            title = Regex.Replace(title, @"[\^~|_]+", " ");
            title = Regex.Replace(title, @"\s*\*\s*(?=s\b)", "'", RegexOptions.CultureInvariant);
            title = Regex.Replace(title, @"\*+", " ");
            title = Regex.Replace(title, @"\bHnrdle\b|\bHordle\b|\bHardle\b", "Hurdle", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            title = Regex.Replace(title, @"\bBace\b|\bBaoe\b", "Race", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            title = Regex.Replace(title, @"\bPlat\b", "Plate", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            title = Regex.Replace(title, @"\bTlic\b", "The", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            title = Regex.Replace(title, @"\bHii\b", "His", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            title = Regex.Replace(title, @"\s*-\s*(?=(?:of|for|value|with)\b)", " ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            int firstClose = title.IndexOf(')');
            int firstOpen = title.IndexOf('(');
            if (firstClose >= 0 && (firstOpen < 0 || firstOpen > firstClose))
            {
                title = title[(firstClose + 1)..].TrimStart(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~');
            }

            var boundary = TitleBoundaryRegex.Match(title);
            if (boundary.Success && boundary.Index > 0)
            {
                title = title[..boundary.Index];
            }

            title = NormalizeSpaces(title).Trim(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~', '"', '\'');
            title = Regex.Replace(title, @"(?<=[A-Za-z])\.(?=[A-Za-z])", ". ", RegexOptions.CultureInvariant);
            title = WhitespaceRegex.Replace(title, " ").Trim();
            title = Regex.Replace(
                title,
                @"(?:\s+(?:of|for|or|and|the|with|value))+$",
                string.Empty,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Trim(' ', '.', ',', ';', ':', '-', '_', '*', '|', '^', '~', '"', '\'');
            if (title.Length > 200)
            {
                title = title[..200].Trim();
            }

            if (title.Length < 3 || !title.Any(char.IsLetter))
            {
                return new TitleCleanResult(null, false, false);
            }

            if (char.IsLower(title[0]))
            {
                title = char.ToUpperInvariant(title[0]) + title[1..];
            }

            if (char.IsDigit(title[0]) ||
                ContinuationPrefixRegex.IsMatch(title) ||
                InvalidTitlePhraseRegex.IsMatch(title) ||
                Regex.IsMatch(title, @"^(?:plate|stakes?|cup)\s+(?:or|and)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return new TitleCleanResult(title, false, false);
            }

            bool hasKeyword = RaceKeywordRegex.IsMatch(title);
            if (!hasKeyword)
            {
                return new TitleCleanResult(title, false, false);
            }

            return new TitleCleanResult(title, true, true);
        }

        public static string? CleanHorseName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string raw = NormalizeSpaces(value);
            if (DigitsRegex.IsMatch(raw))
            {
                return null;
            }

            string cleaned = NonHorseNameCharsRegex.Replace(raw, " ");
            cleaned = WhitespaceRegex.Replace(cleaned, " ").Trim(' ', '-', '\'');
            if (cleaned.Length < 2 || cleaned.Length > 60)
            {
                return null;
            }

            string[] words = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length is < 1 or > 6)
            {
                return null;
            }

            if (NonHorseNames.Contains(words[0]) ||
                words.Any(GibberishTokens.Contains) ||
                words.All(word => DescriptorTokens.Contains(word) || NonHorseNames.Contains(word)))
            {
                return null;
            }

            return cleaned;
        }

        private static string? CleanOwnerName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string raw = NormalizeSpaces(value);
            if (DigitsRegex.IsMatch(raw) ||
                Regex.IsMatch(raw, @"^(?:who|named|late|owner|trainer)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return null;
            }

            string cleaned = NonOwnerNameCharsRegex.Replace(raw, " ");
            cleaned = WhitespaceRegex.Replace(cleaned, " ").Trim(' ', '.', ',', ';', ':', '-', '\'');
            if (cleaned.Length is < 2 or > 120 || !cleaned.Any(char.IsLetter))
            {
                return null;
            }

            return cleaned;
        }

        private static string? CleanJockeyName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string raw = NormalizeSpaces(value);
            if (DigitsRegex.IsMatch(raw) ||
                Regex.IsMatch(raw, @"^(?:late|owner|trainer|who|named|amateur)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                return null;
            }

            string cleaned = NonJockeyNameCharsRegex.Replace(raw, " ");
            cleaned = WhitespaceRegex.Replace(cleaned, " ").Trim(' ', '.', ',', ';', ':', '-', '\'');
            if (cleaned.Length is < 2 or > 80 || !cleaned.Any(char.IsLetter))
            {
                return null;
            }

            return cleaned;
        }

        private static int? ParseAgeYears(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var match = Regex.Match(value, @"\d{1,2}", RegexOptions.CultureInvariant);
            return match.Success &&
                   int.TryParse(match.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int age) &&
                   age is >= 1 and <= 30
                ? age
                : null;
        }

        private static string? CleanWeightText(string? value)
        {
            string? cleaned = CleanShortText(value, 32);
            if (cleaned is null)
            {
                return null;
            }

            cleaned = Regex.Replace(cleaned, @"\bS(?=st\b)", "8", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            cleaned = Regex.Replace(cleaned, @"\s+", " ", RegexOptions.CultureInvariant).Trim();
            return cleaned.Length <= 32 ? cleaned : cleaned[..32].Trim();
        }

        private static string? CleanShortText(string? value, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string cleaned = NormalizeSpaces(value);
            if (cleaned.Length == 0)
            {
                return null;
            }

            return cleaned.Length <= maxLength ? cleaned : cleaned[..maxLength].Trim();
        }

        private static string NormalizeSpaces(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var builder = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                char normalized = c switch
                {
                    '\u00a0' => ' ',
                    '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u2015' or '\u2212' => '-',
                    '\u2018' or '\u2019' => '\'',
                    '\u201c' or '\u201d' => '"',
                    _ => char.IsControl(c) ? ' ' : c
                };
                builder.Append(normalized);
            }

            return WhitespaceRegex.Replace(builder.ToString(), " ").Trim();
        }

        private static string CanonicalMeeting(string? value)
        {
            string meeting = NormalizeSpaces(value).Trim(' ', '.', ',', ';', ':', '-', '*', '|');
            if (meeting.Equals("Ascot Heath", StringComparison.OrdinalIgnoreCase) ||
                meeting.Equals("Royal Ascot", StringComparison.OrdinalIgnoreCase))
            {
                return "Ascot";
            }

            return meeting;
        }

        private static string NormalizeRaceTitleKey(string title)
        {
            string normalized = NormalizeKeyPart(title);
            if (normalized.StartsWith("the ", StringComparison.Ordinal))
            {
                normalized = normalized[4..];
            }

            return normalized;
        }

        private static string NormalizeKeyPart(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string lower = value.ToLowerInvariant();
            var builder = new StringBuilder(lower.Length);
            bool lastSpace = true;
            foreach (char c in lower)
            {
                if (char.IsLetterOrDigit(c))
                {
                    builder.Append(c);
                    lastSpace = false;
                }
                else if (!lastSpace)
                {
                    builder.Append(' ');
                    lastSpace = true;
                }
            }

            return builder.ToString().Trim();
        }

        private static bool IsLikelyDuplicate(HashSet<string> left, HashSet<string> right)
        {
            if (left.Count == 0 || right.Count == 0)
            {
                return false;
            }

            int shared = left.Count(right.Contains);
            if (shared == 0)
            {
                return false;
            }

            int union = left.Count + right.Count - shared;
            int smaller = Math.Min(left.Count, right.Count);
            double jaccard = (double)shared / union;
            double overlap = (double)shared / smaller;
            return jaccard >= 0.5 || (shared >= 2 && overlap >= 0.7);
        }

        private static int RunnerScore(Pre1988CleanRunnerRecord runner)
            => runner.SourceConfidence +
               (runner.FinishPosition.HasValue ? 20 : 0) +
               (string.IsNullOrWhiteSpace(runner.JockeyName) ? 0 : 3) +
               (string.IsNullOrWhiteSpace(runner.OwnerName) ? 0 : 2);

        public sealed record TitleCleanResult(string? Title, bool IsUsable, bool HasKeyword);

        private sealed record RaceCandidateInternal(
            Pre1988CleanRaceRecord Race,
            HashSet<string> HorseSet,
            string DedupeKey);
    }
}
