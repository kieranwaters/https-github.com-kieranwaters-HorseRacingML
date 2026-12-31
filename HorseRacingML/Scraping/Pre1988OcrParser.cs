using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HorseRacingML.Models;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Best-effort parser for public-domain OCR racing calendars and annuals.
    /// These texts have no stable IDs, no pre-off prices and frequent OCR
    /// corruption, so the parser deliberately produces reviewable staging
    /// candidates with raw line provenance and confidence scores. It never
    /// writes directly to the modern Race/RunnerResult tables.
    /// </summary>
    public static class Pre1988OcrParser
    {
        private const int MaxRaceRawTextLength = 16_000;
        private const int MaxRaceTitleLength = 512;

        private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

        private static readonly string[] KnownMeetings = new[]
        {
            "Newmarket", "York", "Doncaster", "Ascot", "Ascot Heath", "Royal Ascot", "Epsom",
            "Goodwood", "Chester", "Newbury", "Salisbury", "Bath", "Brighton", "Beverley",
            "Carlisle", "Catterick", "Chelmsford", "Cheltenham", "Exeter", "Folkestone",
            "Fontwell", "Haydock", "Hereford", "Hexham", "Huntingdon", "Kelso", "Kempton",
            "Leicester", "Lingfield", "Ludlow", "Market Rasen", "Musselburgh", "Newcastle",
            "Newton Abbot", "Nottingham", "Perth", "Plumpton", "Pontefract", "Redcar", "Ripon",
            "Sandown", "Sedgefield", "Southwell", "Stratford", "Taunton", "Thirsk", "Towcester",
            "Uttoxeter", "Warwick", "Wetherby", "Wincanton", "Windsor", "Wolverhampton",
            "Worcester", "Yarmouth", "Aintree", "Ayr", "Bangor", "Cartmel", "Fakenham",
            "Hamilton", "Down Royal", "Downpatrick", "Fairyhouse", "Galway", "Gowran Park",
            "Killarney", "Kilbeggan", "Laytown", "Leopardstown", "Limerick", "Listowel",
            "Naas", "Navan", "Punchestown", "Roscommon", "Sligo", "Tipperary", "Tramore",
            "Waterford", "Wexford", "Ballinrobe", "Bellewstown", "Clonmel", "Curragh",
            "Dundalk", "Thurles", "Cork", "Mallow", "Kinsale", "Loughrea", "Londonderry",
            "Cashel", "Kildare", "Durham", "Oxford", "Cambridge", "Abingdon", "Anson Hunt",
            "Blandford", "Bibury", "Bodmin", "Bridgnorth", "Bridgwater", "Bridlington",
            "Burton", "Buxton", "Canterbury", "Chatham", "Rochester", "Chesterfield", "Cupar",
            "Dumfries", "Edinburgh", "Enfield", "Egham", "Feversham", "Fife Hunt",
            "Glamorgan", "Cardiff", "Holywell", "Knutsford", "Lambton", "Lancaster",
            "Leeds", "Lewes", "Lichfield", "Lincoln", "Liverpool", "Malton", "Manchester",
            "Margate", "Middleham", "Montrose", "Morpeth", "Mostyn Hunt", "Nantwich",
            "Northallerton", "Northampton", "Oswestry", "Penrith", "Preston", "Richmond",
            "Rotherham", "Shrewsbury", "Southampton", "Stafford", "Stamford", "Stockbridge",
            "Stourbridge", "Swaffham", "Tenbury", "Tavistock", "Weymouth", "Winchester",
            "Woolwich", "Wrexham", "Yarm", "Aberdeen", "Inverness", "Irvine", "Wenlock",
            "Basingstoke", "Bedford", "Derby", "Tavistock", "Wells", "Windsor", "Egham",
            "Epsom", "Ascot"
        }.OrderByDescending(name => name.Length).ToArray();

        private static readonly Regex PageHeaderRegex = new(
            @"^\s*(?:RACING\s+CALENDAR|THE\s+RACING\s+CALENDAR|RACES\s+TO\s+COME|LIST\s+OF|CONTENTS|INDEX|PLACES\s+OF\s+SPORT|SUBSCRIBERS)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex SectionBreakRegex = new(
            @"^\s*(?:ADVERTISEMENTS?|LIST\s+OF\s+SUBSCRIBERS|SUBSCRIBERS|INDEX|STALLIONS?|RACES\s+TO\s+COME|PLACES\s+OF\s+SPORT|CONTENTS|RULES\s+(?:AND|CONCERNING)|EXPLANATION\s+OF\s+ABBREVIATIONS|ABBREVIATIONS)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex ExcludedHeadingRegex = new(
            @"\b(CALENDAR|CONTENTS|SUBSCRIBERS?|INDEX|ADVERTISEMENTS?|RACES\s+TO\s+COME|PLACES\s+OF\s+SPORT|STALLIONS?|WINNING|PLATES?|STAKES?|SWEEPSTAKES?|HANDICAP|MATCH|CUP|RULES|ARTICLES|JOCKEYS?|TRAINERS?|OWNERS?|WEIGHTS?|COLOURS?|CERTIFICATE|CASES?|DECISIONS?|LIST|PAGE|SPORT|RACING|PROGRAMME|PROGRAM|ENTRIES|RESULTS)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex PageMonthYearRegex = new(
            @"^\s*(?:(?:THE\s+)?RACING\s+CALENDAR[,\s]*)?(?<month>January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)\b[,\s.\-]*(?<year>1[789]\d{2})\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex PageYearOnlyRegex = new(
            @"^\s*(?<year>1[789]\d{2})\s*[.\s]\s*(?:\d{1,3})?\s*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex DayMonthYearRegex = new(
            @"\b(?<day>\d{1,2})(?:st|nd|rd|th)?\s+(?:of\s+)?(?<month>January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)\b(?:[,\s]+(?<year>1[789]\d{2}))?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex MonthDayYearRegex = new(
            @"\b(?<month>January|February|March|April|May|June|July|August|September|October|November|December|Jan|Feb|Mar|Apr|Jun|Jul|Aug|Sep|Sept|Oct|Nov|Dec)\s+(?:the\s+)?(?<day>\d{1,2})(?:st|nd|rd|th)?(?:\s*[,\s]\s*(?<year>1[789]\d{2}))?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex OcrOrdinalOneRegex = new(
            @"\b[Il](?=(?:st|nd|rd|th)\b)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex WeekdayOnlyRegex = new(
            @"^\s*(?:Monday|Tuesday|Wednesday|Thursday|Friday|Saturday|Sunday|MONDAY|TUESDAY|WEDNESDAY|THURSDAY|FRIDAY|SATURDAY|SUNDAY)?[\s,.\-]*$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex RaceTitleKeywordRegex = new(
            @"\b(stakes?|stake|plate|cup|sweepstakes?|handicap|purse|match|produce|breeders|derby|oaks|leger|guineas|champion|hurdle|chase|nursery|trial|maiden|selling|claimer|allowance|subscription)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex BettingLineRegex = new(
            @"\b(agst|against|betting|odds|even\s+money|starting\s+price)\b|\b\d+\s+to\s+\d+\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RaceConditionContinuationRegex = new(
            @"\b(subscribers?|each|colts?|fillies?|mares?|geldings?|aged|yrs?|years?|old|weights?|winner|second|third|sov|gs|guineas|miles?|furlongs?|st\.?|lb|lbs|handicap|plate|stakes?|purse|sweepstakes?)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex OwnerPrefixRegex = new(
            @"^\s*(?:Mr|Mrs|Miss|Messrs|Lord|Ld|Earl|Duke|D\.|Sir|Major|Col|Colonel|Capt|Captain|Hon|Lady|Baron|Count|H\.\s*R\.\s*H\.?)(?:[.\s]|$)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex PossessiveOwnerRegex = new(
            @"^(?<owner>[^'].{1,90}?)['’]s\s+(?<rest>.+)$",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex ColorTokenRegex = new(
            @"^(?:chestnut|brown|black|roan|grey|gray|bay|br|ch|gr|bl|ro|b)\.?(?=\s|$|[cfghm]\.)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex SexTokenRegex = new(
            @"^(?:colt|filly|gelding|mare|horse|c|f|g|h|m)\.?(?=\s|$)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex HorseNameRegex = new(
            @"^(?<name>[A-Z][A-Za-z'\-]+(?:\s+[A-Z][A-Za-z'\-]+){0,3})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex HorseNameSegmentRegex = new(
            @"^(?<name>[A-Za-z][A-Za-z'\-]+(?:\s+[A-Za-z][A-Za-z'\-]+){0,3})",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex JockeyRegex = new(
            @"\((?<jockey>[^()]{2,60})\)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex AgeRegex = new(
            @"\b(?<age>\d{1,2})\s*(?<unit>yrs?|years?|yn|yra)\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex WeightRegex = new(
            @"\b(?<stone>[0-9S]{1,2})\s*(?:st|stone)\.?\s*(?<pound>\d{1,2})?\s*(?:lb|lbs|1b|tb|Ib)?\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex DistanceRegex = new(
            @"\b\d+(?:\s+\d+/\d+)?\s*(?:miles?|m|furlongs?|fur|f|yards?|yds?)\b|\b(?:one|two|three|four|five|six|seven|eight|nine|ten)\s+miles?\b",
            RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static readonly Regex RaceDetailRegex = new(
            @"(\b\d{1,2}\s*(?:yrs?|years?|st|lb|lbs|sov|gs)\b|\([^)]{2,60}\)|,\s*by\s+[A-Z]|\bby\s+[A-Z])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly HashSet<string> NonHorseNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "The", "By", "Mr", "Mrs", "Sir", "Lord", "Ld", "Duke", "Earl", "Major", "Col", "Capt",
            "Dead", "Walked", "Also", "Even", "First", "Second", "Third", "Fourth", "Sister",
            "Brother", "Dam", "Sire", "Out", "Own", "Plate", "Stakes", "Sweepstakes", "Match",
            "Handicap", "Cup", "Purse", "Trial", "Maiden", "Selling", "Nursery", "Produce",
            "A", "An", "Of", "And", "Or", "To", "In", "On", "At"
        };

        private static readonly HashSet<string> OcrDescriptorTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "Br", "Ch", "Bl", "Cb", "Gr", "Bay", "Horfe", "Horse", "Colt", "Filly", "Mare",
            "Gelding", "Chestnut", "Brown", "Black", "Grey", "Gray", "Roan", "Che", "Chef",
            "Eh", "Hi", "Oh", "Hr", "St"
        };

        private static readonly HashSet<string> GibberishHorseTokens = new(StringComparer.OrdinalIgnoreCase)
        {
            "Br", "Ch", "Bl", "Cb", "Gr", "Che", "Chef", "Eh", "Hi", "Oh", "Hr", "St", "Horfe"
        };

        private static readonly Dictionary<string, int> MonthNumbers = new(StringComparer.OrdinalIgnoreCase)
        {
            ["January"] = 1, ["Jan"] = 1,
            ["February"] = 2, ["Feb"] = 2,
            ["March"] = 3, ["Mar"] = 3,
            ["April"] = 4, ["Apr"] = 4,
            ["May"] = 5,
            ["June"] = 6, ["Jun"] = 6,
            ["July"] = 7, ["Jul"] = 7,
            ["August"] = 8, ["Aug"] = 8,
            ["September"] = 9, ["Sep"] = 9, ["Sept"] = 9,
            ["October"] = 10, ["Oct"] = 10,
            ["November"] = 11, ["Nov"] = 11,
            ["December"] = 12, ["Dec"] = 12
        };

        public static Pre1988OcrParseResult Parse(string? ocrText, int? sourceYear = null)
        {
            var result = new Pre1988OcrParseResult();
            if (string.IsNullOrWhiteSpace(ocrText))
            {
                return result;
            }

            string normalizedText = ocrText.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] rawLines = normalizedText.Split('\n');
            var state = new ParserState(sourceYear);

            for (int index = 0; index < rawLines.Length; index++)
            {
                int lineNumber = index + 1;
                string line = NormalizeLine(rawLines[index]);
                if (line.Length == 0)
                {
                    continue;
                }

                MaybeUpdatePageYear(line, state);

                if (SectionBreakRegex.IsMatch(line))
                {
                    state.FlushRace(result);
                    state.MeetingName = null;
                    state.MeetingDate = null;
                    state.MeetingIntroLines = 0;
                    state.ResetRace();
                    continue;
                }

                if (TryParseMeetingHeading(line, out string? meetingName, out DateTime? headingDate))
                {
                    state.FlushRace(result);
                    state.MeetingName = meetingName;
                    state.MeetingDate = headingDate;
                    state.MeetingIntroLines = 0;
                    state.ResetRace();
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(state.MeetingName) &&
                    !state.MeetingDate.HasValue &&
                    state.CurrentRace is null &&
                    state.MeetingIntroLines < 4)
                {
                    state.MeetingIntroLines++;
                    if (TryParseDate(line, state.DefaultYear, out DateTime introDate))
                    {
                        state.MeetingDate = introDate;
                    }
                }

                if (state.MeetingName is not null && LooksLikeRaceTitle(line))
                {
                    state.FlushRace(result);
                    state.StartRace(line, lineNumber, state);
                    continue;
                }

                if (state.MeetingName is not null && LooksLikeRunnerLine(line))
                {
                    Pre1988OcrRunnerCandidate? runner = ParseRunner(line, lineNumber);
                    if (runner is not null)
                    {
                        if (state.CurrentRace is null)
                        {
                            state.StartRace(null, lineNumber, state);
                        }

                        state.AddRunner(runner, line, lineNumber);
                        continue;
                    }
                }

                if (state.CurrentRace is not null)
                {
                    state.AppendRaceLine(line, lineNumber);
                    state.TryAppendTitleContinuation(line);
                }
            }

            state.FlushRace(result);
            result.LinesScanned = rawLines.Length;

            for (int raceIndex = 0; raceIndex < result.Races.Count; raceIndex++)
            {
                var race = result.Races[raceIndex];
                race.Sequence = raceIndex + 1;
                for (int runnerIndex = 0; runnerIndex < race.Runners.Count; runnerIndex++)
                {
                    race.Runners[runnerIndex].Sequence = runnerIndex + 1;
                }
            }

            return result;
        }

        private static string NormalizeLine(string? line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return string.Empty;
            }

            string normalized = line
                .Replace('\u00a0', ' ')
                .Replace('’', '\'')
                .Replace('‘', '\'')
                .Replace('“', '"')
                .Replace('”', '"')
                .Trim();
            return WhitespaceRegex.Replace(normalized, " ").Trim();
        }

        private static void MaybeUpdatePageYear(string line, ParserState state)
        {
            if (line.Length > 80 || ExcludedHeadingRegex.IsMatch(line) || RaceTitleKeywordRegex.IsMatch(line))
            {
                return;
            }

            var match = PageMonthYearRegex.Match(line);
            if (match.Success &&
                int.TryParse(match.Groups["year"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int year) &&
                year is >= 1700 and <= 1987)
            {
                state.DefaultYear = year;
                return;
            }

            var yearOnly = PageYearOnlyRegex.Match(line);
            if (yearOnly.Success &&
                int.TryParse(yearOnly.Groups["year"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out year) &&
                year is >= 1700 and <= 1987)
            {
                state.DefaultYear = year;
            }
        }

        private static bool TryParseMeetingHeading(
            string line,
            out string? meetingName,
            out DateTime? meetingDate)
        {
            meetingName = null;
            meetingDate = null;

            if (line.Length > 100 || PageHeaderRegex.IsMatch(line) || ExcludedHeadingRegex.IsMatch(line))
            {
                return false;
            }

            foreach (string known in KnownMeetings)
            {
                if (line.StartsWith(known, StringComparison.OrdinalIgnoreCase))
                {
                    int after = known.Length;
                    if (after < line.Length &&
                        !char.IsWhiteSpace(line[after]) &&
                        line[after] != '.' && line[after] != ',' &&
                        line[after] != ':' && line[after] != ';' && line[after] != '-')
                    {
                        continue;
                    }

                    string remainder = line[after..].Trim(' ', '.', ',', ':', ';', '-', '*', '|');
                    if (IsMeetingRemainder(remainder, line))
                    {
                        meetingName = known;
                        if (TryParseDate(line, null, out DateTime parsedDate))
                        {
                            meetingDate = parsedDate;
                        }

                        return true;
                    }
                }
            }

            return false;
        }

        private static bool IsMeetingRemainder(string remainder, string originalLine)
        {
            if (string.IsNullOrWhiteSpace(remainder) || WeekdayOnlyRegex.IsMatch(remainder))
            {
                return true;
            }

            if (originalLine.Length <= 60 &&
                !originalLine.Any(char.IsDigit) &&
                originalLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 6)
            {
                return true;
            }

            bool hasMonth = PageMonthYearRegex.IsMatch(remainder) || DayMonthYearRegex.IsMatch(remainder) ||
                            MonthDayYearRegex.IsMatch(remainder) ||
                            Regex.IsMatch(remainder, @"\b(?:January|February|March|April|May|June|July|August|September|October|November|December)\b", RegexOptions.IgnoreCase);
            if (hasMonth)
            {
                if (TryParseDate(originalLine, null, out _))
                {
                    return true;
                }

                // Allow a date heading without a year; the volume's page year supplies it.
                if (Regex.IsMatch(remainder, @"\b\d{1,2}(?:st|nd|rd|th)?\s+(?:of\s+)?(?:January|February|March|April|May|June|July|August|September|October|November|December)\b", RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(remainder, @"\b(?:January|February|March|April|May|June|July|August|September|October|November|December)\s+\d{1,2}(?:st|nd|rd|th)?\b", RegexOptions.IgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryParseDate(string line, int? defaultYear, out DateTime date)
        {
            date = default;
            string normalizedLine = OcrOrdinalOneRegex.Replace(line, "1");

            var dayMonth = DayMonthYearRegex.Match(normalizedLine);
            if (dayMonth.Success)
            {
                int? year = defaultYear;
                if (dayMonth.Groups["year"].Success &&
                    int.TryParse(dayMonth.Groups["year"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitYear))
                {
                    year = explicitYear;
                }

                if (TryBuildDate(year, dayMonth.Groups["month"].Value, dayMonth.Groups["day"].Value, out date))
                {
                    return true;
                }
            }

            var monthDay = MonthDayYearRegex.Match(normalizedLine);
            if (monthDay.Success)
            {
                int? year = defaultYear;
                if (monthDay.Groups["year"].Success &&
                    int.TryParse(monthDay.Groups["year"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int explicitYear))
                {
                    year = explicitYear;
                }

                if (TryBuildDate(year, monthDay.Groups["month"].Value, monthDay.Groups["day"].Value, out date))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryBuildDate(int? year, string monthText, string dayText, out DateTime date)
        {
            date = default;
            if (!year.HasValue ||
                year.Value is < 1753 or > 1987 ||
                !MonthNumbers.TryGetValue(monthText.Trim(), out int month) ||
                !int.TryParse(dayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int day))
            {
                return false;
            }

            if (day < 1 || day > DateTime.DaysInMonth(year.Value, month))
            {
                return false;
            }

            date = new DateTime(year.Value, month, day);
            return true;
        }

        private static bool LooksLikeRaceTitle(string line)
        {
            if (line.Length < 8 || line.Length > 320 ||
                PageHeaderRegex.IsMatch(line) ||
                BettingLineRegex.IsMatch(line) ||
                !RaceTitleKeywordRegex.IsMatch(line))
            {
                return false;
            }

            if (OwnerPrefixRegex.IsMatch(line) && PossessiveOwnerRegex.IsMatch(line))
            {
                return false;
            }

            if (Regex.IsMatch(line, @"\b(The|A|An|Subscription|Sweepstakes|Handicap|King's|Queen's|His Majesty's|Her Majesty's|Gold|Great|Royal|Breeders'|Produce|Trial|Maiden|Selling|Nursery)\b", RegexOptions.IgnoreCase) ||
                line.Any(char.IsUpper))
            {
                return true;
            }

            return false;
        }

        private static bool LooksLikeRunnerLine(string line)
        {
            if (line.Length < 12 ||
                PageHeaderRegex.IsMatch(line) ||
                BettingLineRegex.IsMatch(line) ||
                (RaceTitleKeywordRegex.IsMatch(line) && !PossessiveOwnerRegex.IsMatch(line)))
            {
                return false;
            }

            bool hasOwner = PossessiveOwnerRegex.IsMatch(line);
            bool hasOwnerPrefix = OwnerPrefixRegex.IsMatch(line);
            if (!hasOwner && !hasOwnerPrefix)
            {
                return false;
            }

            bool hasPosition = TryExtractFinishPosition(line, out _);
            bool hasDetails = RaceDetailRegex.IsMatch(line) || line.Contains("walked over", StringComparison.OrdinalIgnoreCase);
            return hasPosition || (hasOwner && hasDetails);
        }

        private static Pre1988OcrRunnerCandidate? ParseRunner(string line, int lineNumber)
        {
            var possessive = PossessiveOwnerRegex.Match(line);
            string? ownerName = null;
            string remainder;
            if (possessive.Success)
            {
                ownerName = CleanOwnerName(possessive.Groups["owner"].Value);
                remainder = possessive.Groups["rest"].Value.Trim();
            }
            else
            {
                var prefix = OwnerPrefixRegex.Match(line);
                if (!prefix.Success)
                {
                    return null;
                }

                remainder = line[prefix.Length..].TrimStart(' ', '.', ',');
            }

            if (string.IsNullOrWhiteSpace(remainder))
            {
                return null;
            }

            string withoutColors = StripColorAndSexTokens(remainder);
            string? horseName = ExtractHorseName(withoutColors);
            string? jockeyName = ExtractJockey(line);
            string? ageText = null;
            var ageMatch = AgeRegex.Match(line);
            if (ageMatch.Success)
            {
                ageText = ageMatch.Groups["age"].Value + " yrs";
            }

            string? weightText = null;
            var weightMatch = WeightRegex.Match(line);
            if (weightMatch.Success)
            {
                string pounds = weightMatch.Groups["pound"].Success
                    ? " " + weightMatch.Groups["pound"].Value + "lb"
                    : string.Empty;
                weightText = weightMatch.Groups["stone"].Value + "st" + pounds;
            }

            int? finishPosition = TryExtractFinishPosition(line, out int position) ? position : null;
            int confidence = 25;
            if (!string.IsNullOrWhiteSpace(ownerName)) confidence += 15;
            if (!string.IsNullOrWhiteSpace(horseName)) confidence += 25;
            if (finishPosition.HasValue) confidence += 20;
            if (!string.IsNullOrWhiteSpace(jockeyName)) confidence += 5;
            if (!string.IsNullOrWhiteSpace(weightText)) confidence += 5;
            if (!string.IsNullOrWhiteSpace(ageText)) confidence += 5;
            confidence = Math.Clamp(confidence, 0, 100);

            if (string.IsNullOrWhiteSpace(ownerName) &&
                string.IsNullOrWhiteSpace(horseName) &&
                !finishPosition.HasValue)
            {
                return null;
            }

            return new Pre1988OcrRunnerCandidate
            {
                HorseName = horseName,
                OwnerName = ownerName,
                JockeyName = jockeyName,
                AgeText = ageText,
                WeightText = weightText,
                FinishPosition = finishPosition,
                RawLine = line.Length > 1000 ? line[..1000] : line,
                LineNumber = lineNumber,
                Confidence = confidence
            };
        }

        private static string? CleanOwnerName(string value)
        {
            string cleaned = NormalizeLine(value).Trim(' ', ',', '.', ';', ':', '-', '*', '|', '^', '~');
            if (cleaned.Length < 2 || cleaned.Length > 240 || !cleaned.Any(char.IsLetter))
            {
                return null;
            }

            return cleaned;
        }

        private static string StripColorAndSexTokens(string remainder)
        {
            string current = remainder.TrimStart();
            for (int pass = 0; pass < 3; pass++)
            {
                var color = ColorTokenRegex.Match(current);
                if (color.Success && color.Length > 0)
                {
                    string afterColor = current[color.Length..].TrimStart();
                    var sexAfterColor = SexTokenRegex.Match(afterColor);
                    if (sexAfterColor.Success && sexAfterColor.Length > 0)
                    {
                        current = afterColor[sexAfterColor.Length..].TrimStart();
                        continue;
                    }
                }

                var sex = SexTokenRegex.Match(current);
                if (sex.Success && sex.Length > 0)
                {
                    current = current[sex.Length..].TrimStart();
                }

                break;
            }

            return current;
        }

        private static string? ExtractHorseName(string remainder)
        {
            if (string.IsNullOrWhiteSpace(remainder))
            {
                return null;
            }

            var direct = HorseNameRegex.Match(remainder);
            if (direct.Success)
            {
                string candidate = direct.Groups["name"].Value.Trim();
                if (IsUsableHorseName(candidate))
                {
                    return candidate;
                }
            }

            int stop = remainder.Length;
            foreach (string marker in new[] { ",", " by ", " out of ", " dam ", " sister ", " brother ", "(" })
            {
                int markerIndex = remainder.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (markerIndex >= 0)
                {
                    stop = Math.Min(stop, markerIndex);
                }
            }

            if (stop <= 0)
            {
                return null;
            }

            string segment = remainder[..stop].Trim();
            var fallback = HorseNameSegmentRegex.Match(segment);
            if (fallback.Success)
            {
                string candidate = fallback.Groups["name"].Value.Trim();
                if (IsUsableHorseName(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static bool IsUsableHorseName(string candidate)
        {
            if (candidate.Length < 2 || candidate.Length > 80)
            {
                return false;
            }

            string[] words = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (NonHorseNames.Contains(candidate) ||
                NonHorseNames.Contains(words[0]) ||
                words.Any(GibberishHorseTokens.Contains) ||
                words.All(word => OcrDescriptorTokens.Contains(word) || NonHorseNames.Contains(word)))
            {
                return false;
            }

            if (candidate.Any(char.IsDigit))
            {
                return false;
            }

            return candidate.Any(char.IsLetter);
        }

        private static string? ExtractJockey(string line)
        {
            var matches = JockeyRegex.Matches(line);
            for (int index = matches.Count - 1; index >= 0; index--)
            {
                string jockey = NormalizeLine(matches[index].Groups["jockey"].Value)
                    .Trim(' ', '.', ',', ';', ':', '-', '*', '|');
                if (jockey.Length is < 2 or > 80 ||
                    !jockey.Any(char.IsLetter) ||
                    Regex.IsMatch(jockey, @"\b(subscribers?|winner|second|third|plate|stakes?|handicap|sov|gs|st|lb|yrs?|old)\b", RegexOptions.IgnoreCase) ||
                    Regex.IsMatch(jockey, @"^\d"))
                {
                    continue;
                }

                return jockey;
            }

            return null;
        }

        private static bool TryExtractFinishPosition(string line, out int position)
        {
            position = 0;
            string trimmed = line.Trim().TrimEnd('.', ',', ';', ':', '*', '|', '#');
            if (trimmed.Contains("walked over", StringComparison.OrdinalIgnoreCase))
            {
                position = 1;
                return true;
            }

            var match = Regex.Match(trimmed, @"(?:[.\s_*\-]{2,})(?<pos>\d{1,2})\s*$", RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                match = Regex.Match(trimmed, @"(?<=\s|\b)(?<pos>\d{1,2})\s*$", RegexOptions.CultureInvariant);
            }

            if (match.Success &&
                int.TryParse(match.Groups["pos"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                parsed is >= 1 and <= 50)
            {
                position = parsed;
                return true;
            }

            // OCR frequently reads the winning marker "1" as a standalone
            // capital I or lowercase l at the end of a result line.
            var ocrOne = Regex.Match(trimmed, @"(?:[.\s_*\-]{1,})(?<pos>[Il])\s*$", RegexOptions.CultureInvariant);
            if (ocrOne.Success)
            {
                position = 1;
                return true;
            }

            return false;
        }

        private sealed class ParserState
        {
            public ParserState(int? sourceYear)
            {
                DefaultYear = sourceYear;
            }

            public int? DefaultYear { get; set; }
            public string? MeetingName { get; set; }
            public DateTime? MeetingDate { get; set; }
            public int MeetingIntroLines { get; set; }
            public RaceBuilder? CurrentRace { get; private set; }

            public void ResetRace()
            {
                CurrentRace = null;
            }

            public void StartRace(string? title, int lineNumber, ParserState state)
            {
                var builder = new RaceBuilder
                {
                    MeetingName = state.MeetingName,
                    MeetingDate = state.MeetingDate,
                    Title = title is null ? null : Truncate(title, MaxRaceTitleLength),
                    StartLine = lineNumber,
                    EndLine = lineNumber
                };
                if (!string.IsNullOrWhiteSpace(title))
                {
                    builder.RawLines.Add(title);
                    builder.DistanceText = ExtractDistance(title);
                }

                CurrentRace = builder;
            }

            public void AddRunner(Pre1988OcrRunnerCandidate runner, string line, int lineNumber)
            {
                if (CurrentRace is null)
                {
                    return;
                }

                CurrentRace.Runners.Add(runner);
                CurrentRace.EndLine = Math.Max(CurrentRace.EndLine, lineNumber);
                CurrentRace.AddRawLine(line);
            }

            public void AppendRaceLine(string line, int lineNumber)
            {
                if (CurrentRace is null)
                {
                    return;
                }

                CurrentRace.EndLine = Math.Max(CurrentRace.EndLine, lineNumber);
                CurrentRace.AddRawLine(line);
                if (string.IsNullOrWhiteSpace(CurrentRace.DistanceText))
                {
                    CurrentRace.DistanceText = ExtractDistance(line);
                }
            }

            public void TryAppendTitleContinuation(string line)
            {
                if (CurrentRace is null ||
                    CurrentRace.Runners.Count > 0 ||
                    CurrentRace.Title is null ||
                    CurrentRace.Title.Length >= MaxRaceTitleLength ||
                    line.Length > 260 ||
                    BettingLineRegex.IsMatch(line) ||
                    !RaceConditionContinuationRegex.IsMatch(line) ||
                    ExcludedHeadingRegex.IsMatch(line))
                {
                    return;
                }

                string combined = CurrentRace.Title + " " + line;
                CurrentRace.Title = Truncate(NormalizeLine(combined), MaxRaceTitleLength);
                if (string.IsNullOrWhiteSpace(CurrentRace.DistanceText))
                {
                    CurrentRace.DistanceText = ExtractDistance(CurrentRace.Title);
                }
            }

            public void FlushRace(Pre1988OcrParseResult result)
            {
                if (CurrentRace is null)
                {
                    return;
                }

                if (CurrentRace.Runners.Count > 0)
                {
                    int runnerConfidence = CurrentRace.Runners.Count == 0
                        ? 0
                        : (int)Math.Round(CurrentRace.Runners.Average(runner => runner.Confidence));
                    int racesWithHorse = CurrentRace.Runners.Count(runner => !string.IsNullOrWhiteSpace(runner.HorseName));
                    int racesWithPosition = CurrentRace.Runners.Count(runner => runner.FinishPosition.HasValue);
                    int confidence = 25;
                    if (!string.IsNullOrWhiteSpace(CurrentRace.Title)) confidence += 15;
                    if (!string.IsNullOrWhiteSpace(CurrentRace.MeetingName)) confidence += 15;
                    if (CurrentRace.MeetingDate.HasValue) confidence += 15;
                    if (racesWithHorse > 0) confidence += 10;
                    if (racesWithPosition >= 2) confidence += 10;
                    if (runnerConfidence >= 65) confidence += 10;
                    confidence = Math.Clamp(confidence, 0, 100);

                    result.Races.Add(new Pre1988OcrRaceCandidate
                    {
                        MeetingName = CurrentRace.MeetingName,
                        MeetingDate = CurrentRace.MeetingDate,
                        RaceTitle = CurrentRace.Title,
                        DistanceText = CurrentRace.DistanceText,
                        StartLine = CurrentRace.StartLine,
                        EndLine = CurrentRace.EndLine,
                        Confidence = confidence,
                        RawText = CurrentRace.BuildRawText(),
                        Runners = CurrentRace.Runners
                    });
                }

                CurrentRace = null;
            }
        }

        private sealed class RaceBuilder
        {
            public string? MeetingName { get; set; }
            public DateTime? MeetingDate { get; set; }
            public string? Title { get; set; }
            public string? DistanceText { get; set; }
            public int StartLine { get; set; }
            public int EndLine { get; set; }
            public List<string> RawLines { get; } = new();
            public List<Pre1988OcrRunnerCandidate> Runners { get; } = new();

            private int _rawLength;

            public void AddRawLine(string line)
            {
                if (string.IsNullOrWhiteSpace(line) || _rawLength >= MaxRaceRawTextLength)
                {
                    return;
                }

                int remaining = MaxRaceRawTextLength - _rawLength;
                string clipped = line.Length > remaining ? line[..remaining] : line;
                RawLines.Add(clipped);
                _rawLength += clipped.Length + 1;
            }

            public string BuildRawText() => string.Join("\n", RawLines);
        }

        private static string? ExtractDistance(string text)
        {
            var match = DistanceRegex.Match(text);
            return match.Success ? NormalizeLine(match.Value) : null;
        }

        private static string Truncate(string value, int maxLength)
            => value.Length <= maxLength ? value : value[..maxLength];
    }
}
