using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using Dapper;
using HtmlAgilityPack;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Data.SqlClient;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Imports Irish race results from the official Horse Racing Ireland results
    /// archive. HRI exposes a date lookup at /Ajax/RaceResultsByDate and one
    /// server-rendered race page per race. This importer fills the 2000-2002
    /// Irish gap and can be resumed by date.
    /// </summary>
    public sealed class HriResultsImporter : IDisposable
    {
        private const string BaseUrl = "https://www.hri.ie";
        private static readonly Regex CountrySuffix = new(
            @"\s*\((IRE|GB|USA|FR|GER|NZ|AUS|JPN|CAN|ITY|SPA|SWE|DEN|NOR|POL|ARG|BRZ|CHI|URU|SAF|ZIM|IND|HK|SIN|KOR|TUR|UAE|QAT|BAH|CZE|HUN|ROM|RUS|SVK|SLO|CRO|BEL|HOL|SWI|AUT)\)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HeadgearSuffix = new(
            @"\s*\((T/S\.?|Blinkers\.?|Visor\.?|Hood\.?|Tongue Strap\.?|Cheek Pieces\.?|Sheepskin C/P\.?|Eye Shield\.?|Net Muzzle\.?|Noseband\.?|Crossed Noseband\.?|Australian Noseband\.?|Cornell Collar\.?|Compression Hood\.?)\)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex OrdinalPlace = new(@"^(\d+)(?:st|nd|rd|th)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RaceTimePattern = new(@"^(\d+):(\d+(?:\.\d+)?)$", RegexOptions.Compiled);

        private readonly RacingRepository _repository;
        private readonly string _connectionString;
        private readonly HttpClient _http;
        private readonly Action<string> _log;
        private readonly int _delayMs;

        public HriResultsImporter(
            string connectionString,
            Action<string>? log = null,
            int delayMs = 300)
        {
            _connectionString = connectionString;
            _repository = new RacingRepository(connectionString);
            _log = log ?? Console.WriteLine;
            _delayMs = Math.Max(0, delayMs);
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                MaxConnectionsPerServer = 4
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
            _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        }

        public void ImportRange(DateTime fromInclusive, DateTime toInclusive, int? maxDays = null, bool force = false)
        {            if (toInclusive < fromInclusive)
            {
                return;
            }

            var days = new List<DateTime>();
            for (var date = fromInclusive.Date; date <= toInclusive.Date; date = date.AddDays(1))
            {
                if (maxDays.HasValue && days.Count >= maxDays.Value)
                {
                    break;
                }

                if (!force && HasHriRaces(date))
                {
                    continue;
                }

                days.Add(date);
            }

            _log($"[hri] {days.Count} dates queued ({fromInclusive:yyyy-MM-dd}..{toInclusive:yyyy-MM-dd})");
            var importedRaces = 0;
            var importedRunners = 0;
            var failures = 0;

            foreach (var date in days)
            {
                try
                {
                    var (races, runners) = ImportDate(date);
                    importedRaces += races;
                    importedRunners += runners;
                    _log($"[hri] {date:yyyy-MM-dd}: {races} races, {runners} runners");
                }
                catch (Exception ex)
                {
                    failures++;
                    _log($"[hri] {date:yyyy-MM-dd}: FAILED: {ex.Message}");
                }
            }

            _log($"[hri] finished: {importedRaces} races, {importedRunners} runners, {failures} failed dates");
        }

        /// <summary>
        /// Re-reads the HRI race pages for already imported races and fills
        /// HorsePedigree.SireName/DamName/Sex/Colour. Existing Racing TV
        /// pedigree values are preserved with COALESCE.
        /// </summary>
        public void BackfillPedigrees(int? maxRaces = null)
        {
            using var connection = new SqlConnection(_connectionString);
            var races = connection.Query<HriRaceRow>(
                "SELECT RaceId, SourceRaceId FROM dbo.Race WHERE Source = 'HRI' AND SourceRaceId IS NOT NULL ORDER BY RaceDate, RaceId")
                .ToList();
            if (maxRaces.HasValue)
            {
                races = races.Take(Math.Max(0, maxRaces.Value)).ToList();
            }

            _log($"[hri-pedigree] {races.Count} HRI races queued");
            const string mergeSql = @"
MERGE dbo.HorsePedigree WITH (HOLDLOCK) AS target
USING (SELECT @HorseId AS HorseId) AS source
ON target.HorseId = source.HorseId
WHEN MATCHED THEN
    UPDATE SET SireName = COALESCE(target.SireName, @SireName),
               DamName = COALESCE(target.DamName, @DamName),
               Sex = COALESCE(target.Sex, @Sex),
               Colour = COALESCE(target.Colour, @Colour),
               FetchedUtc = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (HorseId, SireName, DamName, Sex, Colour, Source)
    VALUES (@HorseId, @SireName, @DamName, @Sex, @Colour, 'HRI');";
            var pedigrees = 0;
            var processed = 0;

            foreach (var race in races)
            {
                processed++;
                try
                {
                    var html = GetHtml(race.SourceRaceId);
                    var document = new HtmlDocument();
                    document.LoadHtml(html);
                    var horses = connection.Query<HorseRow>(
                        "SELECT rr.HorseId, h.Name FROM dbo.RunnerResult rr " +
                        "JOIN dbo.Horse h ON h.HorseId = rr.HorseId WHERE rr.RaceId = @RaceId",
                        new { race.RaceId }).ToList();
                    var byName = horses
                        .GroupBy(row => CleanHorseName(row.Name), StringComparer.OrdinalIgnoreCase)
                        .Where(group => !string.IsNullOrWhiteSpace(group.Key))
                        .ToDictionary(group => group.Key, group => group.First().HorseId, StringComparer.OrdinalIgnoreCase);

                    var panels = document.DocumentNode.SelectNodes("//div[@id='divRaceCard']/div[contains(@class,'panel')]");
                    if (panels is null)
                    {
                        continue;
                    }

                    foreach (var panel in panels)
                    {
                        var horse = CleanHorseName(panel.SelectSingleNode(".//a[contains(@href,'/statistics/horse/data')]")?.InnerText);
                        if (string.IsNullOrWhiteSpace(horse) || !byName.TryGetValue(horse, out var horseId))
                        {
                            continue;
                        }

                        var firstList = panel.SelectSingleNode(".//div[contains(@class,'panel-body')]//ul[contains(@class,'list-inline')]");
                        var bodyItems = firstList?.SelectNodes("./li")?
                            .Select(item => CleanText(item.InnerText))
                            .Where(text => !string.IsNullOrWhiteSpace(text))
                            .ToList();
                        if (bodyItems is null || bodyItems.Count == 0)
                        {
                            continue;
                        }

                        var pedigreeText = bodyItems.FirstOrDefault(text =>
                            text.Contains(" - ", StringComparison.Ordinal) &&
                            !text.Contains("Rating", StringComparison.OrdinalIgnoreCase) &&
                            !text.Contains("Horse", StringComparison.OrdinalIgnoreCase) &&
                            !text.Contains("Jockey", StringComparison.OrdinalIgnoreCase) &&
                            !text.Contains("Trainer", StringComparison.OrdinalIgnoreCase) &&
                            !text.Contains("Owner", StringComparison.OrdinalIgnoreCase));
                        if (string.IsNullOrWhiteSpace(pedigreeText))
                        {
                            continue;
                        }

                        var separator = pedigreeText.IndexOf(" - ", StringComparison.Ordinal);
                        var sire = separator > 0 ? pedigreeText[..separator].Trim() : pedigreeText.Trim();
                        var dam = separator > 0 ? pedigreeText[(separator + 3)..].Trim() : null;
                        if (string.IsNullOrWhiteSpace(sire) && string.IsNullOrWhiteSpace(dam))
                        {
                            continue;
                        }

                        var colour = bodyItems.Count > 1 && bodyItems[1].Length <= 6 && bodyItems[1].All(char.IsLetter)
                            ? bodyItems[1]
                            : null;
                        var sex = bodyItems.Count > 2 && bodyItems[2].Length <= 2 && bodyItems[2].All(char.IsLetter)
                            ? bodyItems[2]
                            : null;

                        connection.Execute(mergeSql, new
                        {
                            HorseId = horseId,
                            SireName = string.IsNullOrWhiteSpace(sire) ? null : sire,
                            DamName = string.IsNullOrWhiteSpace(dam) ? null : dam,
                            Sex = sex,
                            Colour = colour
                        });
                        pedigrees++;
                    }
                }
                catch (Exception ex)
                {
                    _log($"[hri-pedigree] {race.SourceRaceId}: FAILED: {ex.Message}");
                }

                if (processed % 100 == 0 || processed == races.Count)
                {
                    _log($"[hri-pedigree] {processed}/{races.Count} races, {pedigrees} pedigrees upserted");
                }
            }

            _log($"[hri-pedigree] finished: {pedigrees} pedigree rows upserted");
        }

        /// <summary>
        /// Update-only backfill for years already present in the database. It
        /// matches HRI race pages to existing races by date/course/off time and
        /// fills NULL OfficialRating, WeightLbs and Draw values. It can also
        /// upsert pedigree rows, which fills 2003-2008 horses that have no
        /// Racing TV pedigree.
        /// </summary>
        public void BackfillMetadata(
            DateTime fromInclusive,
            DateTime toInclusive,
            bool includePedigrees = true,
            int? maxDays = null,
            int delayMs = 200)
        {
            if (toInclusive < fromInclusive)
            {
                return;
            }

            using var connection = new SqlConnection(_connectionString);
            var dates = new List<DateTime>();
            for (var date = fromInclusive.Date; date <= toInclusive.Date; date = date.AddDays(1))
            {
                if (maxDays.HasValue && dates.Count >= maxDays.Value)
                {
                    break;
                }

                dates.Add(date);
            }

            const string raceSql = @"
SELECT TOP 1 r.RaceId
FROM dbo.Race r
JOIN dbo.Course c ON c.CourseId = r.CourseId
WHERE r.RaceDate = @RaceDate
  AND c.Name = @CourseName
  AND r.ScheduledOff IS NOT NULL
  AND ABS(DATEDIFF(MINUTE, r.ScheduledOff, @ScheduledOff)) <= 15
ORDER BY ABS(DATEDIFF(MINUTE, r.ScheduledOff, @ScheduledOff)), r.RaceId;";
            const string runnerSql = @"
SELECT rr.RunnerResultId, rr.HorseId, h.Name
FROM dbo.RunnerResult rr
JOIN dbo.Horse h ON h.HorseId = rr.HorseId
WHERE rr.RaceId = @RaceId;";
            const string updateSql = @"
UPDATE dbo.RunnerResult
SET OfficialRating = COALESCE(OfficialRating, @OfficialRating),
    WeightLbs = COALESCE(WeightLbs, @WeightLbs),
    Draw = COALESCE(Draw, @Draw)
WHERE RunnerResultId = @RunnerResultId;";
            const string pedigreeSql = @"
MERGE dbo.HorsePedigree WITH (HOLDLOCK) AS target
USING (SELECT @HorseId AS HorseId) AS source
ON target.HorseId = source.HorseId
WHEN MATCHED THEN
    UPDATE SET SireName = COALESCE(target.SireName, @SireName),
               DamName = COALESCE(target.DamName, @DamName),
               Sex = COALESCE(target.Sex, @Sex),
               Colour = COALESCE(target.Colour, @Colour),
               FetchedUtc = SYSUTCDATETIME()
WHEN NOT MATCHED THEN
    INSERT (HorseId, SireName, DamName, Sex, Colour, Source)
    VALUES (@HorseId, @SireName, @DamName, @Sex, @Colour, 'HRI');";

            var racesProcessed = 0;
            var runnersUpdated = 0;
            var pedigreesUpdated = 0;

            foreach (var date in dates)
            {
                try
                {
                    foreach (var meetingUrl in GetMeetingUrls(date))
                    {
                        foreach (var raceUrl in GetRaceUrls(meetingUrl))
                        {
                            try
                            {
                                var html = GetHtml(raceUrl);
                                var document = new HtmlDocument();
                                document.LoadHtml(html);
                                var courseName = CleanText(document.DocumentNode
                                    .SelectSingleNode("//p[contains(@class,'race-course')]/a")?.InnerText);
                                var raceDate = ParseHriDate(CleanText(document.DocumentNode
                                    .SelectSingleNode("//p[contains(@class,'date')]")?.InnerText)) ?? date;
                                var details = document.DocumentNode.SelectSingleNode("//div[contains(@class,'race-details')]");
                                if (details is null || string.IsNullOrWhiteSpace(courseName))
                                {
                                    continue;
                                }

                                var detailItems = details.SelectNodes(".//li")?
                                    .Select(item => CleanText(item.InnerText))
                                    .Where(text => !string.IsNullOrWhiteSpace(text))
                                    .ToList() ?? new List<string>();
                                var offTime = ParseClock(FindAfterColon(detailItems, "Off Time"))
                                    ?? ParseClock(document.DocumentNode
                                        .SelectSingleNode("//select[@id='selected-page']/option[@selected]")?
                                        .GetAttributeValue("value", ""));
                                if (!offTime.HasValue)
                                {
                                    continue;
                                }

                                var raceId = connection.QuerySingleOrDefault<int?>(raceSql, new
                                {
                                    RaceDate = raceDate.Date,
                                    CourseName = courseName,
                                    ScheduledOff = offTime.Value
                                });
                                if (!raceId.HasValue)
                                {
                                    continue;
                                }

                                racesProcessed++;
                                var existing = connection.Query<ExistingRunner>(runnerSql, new { RaceId = raceId.Value })
                                    .GroupBy(row => CleanHorseName(row.Name), StringComparer.OrdinalIgnoreCase)
                                    .Where(group => !string.IsNullOrWhiteSpace(group.Key))
                                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

                                var panels = document.DocumentNode.SelectNodes("//div[@id='divRaceCard']/div[contains(@class,'panel')]");
                                if (panels is null)
                                {
                                    continue;
                                }

                                foreach (var panel in panels)
                                {
                                    var horse = CleanHorseName(panel.SelectSingleNode(".//a[contains(@href,'/statistics/horse/data')]")?.InnerText);
                                    if (string.IsNullOrWhiteSpace(horse) || !existing.TryGetValue(horse, out var runner))
                                    {
                                        continue;
                                    }

                                    var headerText = CleanText(panel.SelectSingleNode(".//div[contains(@class,'panel-heading')]")?.InnerText);
                                    var bodyText = CleanText(panel.SelectSingleNode(".//div[contains(@class,'panel-body')]")?.InnerText);
                                    var ratingText = Regex.Match(bodyText, @"(?:Rating:|Rated)\s*(\d+)", RegexOptions.IgnoreCase).Groups[1].Value;
                                    short? rating = short.TryParse(ratingText, out var parsedRating) ? parsedRating : null;
                                    var draw = TryByte(Regex.Match(headerText, @"Drawn:\s*(\d+)", RegexOptions.IgnoreCase).Groups[1].Value);
                                    var weightText = Regex.Match(headerText, @"\b(\d{1,2})\s*-\s*(\d{1,2})\b").Value;
                                    byte? weightLbs = null;
                                    var weightMatch = Regex.Match(weightText, @"^(\d{1,2})\s*-\s*(\d{1,2})$");
                                    if (weightMatch.Success)
                                    {
                                        var total = int.Parse(weightMatch.Groups[1].Value) * 14 + int.Parse(weightMatch.Groups[2].Value);
                                        if (total is >= byte.MinValue and <= byte.MaxValue)
                                        {
                                            weightLbs = (byte)total;
                                        }
                                    }

                                    if (rating.HasValue || weightLbs.HasValue || draw.HasValue)
                                    {
                                        runnersUpdated += connection.Execute(updateSql, new
                                        {
                                            RunnerResultId = runner.RunnerResultId,
                                            OfficialRating = rating,
                                            WeightLbs = weightLbs,
                                            Draw = draw
                                        });
                                    }

                                    if (!includePedigrees)
                                    {
                                        continue;
                                    }

                                    var firstList = panel.SelectSingleNode(".//div[contains(@class,'panel-body')]//ul[contains(@class,'list-inline')]");
                                    var bodyItems = firstList?.SelectNodes("./li")?
                                        .Select(item => CleanText(item.InnerText))
                                        .Where(text => !string.IsNullOrWhiteSpace(text))
                                        .ToList();
                                    var pedigreeText = bodyItems?.FirstOrDefault(text =>
                                        text.Contains(" - ", StringComparison.Ordinal) &&
                                        !text.Contains("Rating", StringComparison.OrdinalIgnoreCase) &&
                                        !text.Contains("Horse", StringComparison.OrdinalIgnoreCase) &&
                                        !text.Contains("Jockey", StringComparison.OrdinalIgnoreCase) &&
                                        !text.Contains("Trainer", StringComparison.OrdinalIgnoreCase) &&
                                        !text.Contains("Owner", StringComparison.OrdinalIgnoreCase));
                                    if (string.IsNullOrWhiteSpace(pedigreeText) || bodyItems is null)
                                    {
                                        continue;
                                    }

                                    var separator = pedigreeText.IndexOf(" - ", StringComparison.Ordinal);
                                    var sire = separator > 0 ? pedigreeText[..separator].Trim() : pedigreeText.Trim();
                                    var dam = separator > 0 ? pedigreeText[(separator + 3)..].Trim() : null;
                                    var colour = bodyItems.Count > 1 && bodyItems[1].Length <= 6 && bodyItems[1].All(char.IsLetter)
                                        ? bodyItems[1]
                                        : null;
                                    var sex = bodyItems.Count > 2 && bodyItems[2].Length <= 2 && bodyItems[2].All(char.IsLetter)
                                        ? bodyItems[2]
                                        : null;
                                    connection.Execute(pedigreeSql, new
                                    {
                                        HorseId = runner.HorseId,
                                        SireName = string.IsNullOrWhiteSpace(sire) ? null : sire,
                                        DamName = string.IsNullOrWhiteSpace(dam) ? null : dam,
                                        Sex = sex,
                                        Colour = colour
                                    });
                                    pedigreesUpdated++;
                                }
                            }
                            catch (Exception ex)
                            {
                                _log($"[hri-metadata] {raceUrl}: FAILED: {ex.Message}");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log($"[hri-metadata] {date:yyyy-MM-dd}: FAILED: {ex.Message}");
                }

                if (date.Day == 1 || date == dates[^1])
                {
                    _log($"[hri-metadata] through {date:yyyy-MM-dd}: {racesProcessed} races, {runnersUpdated} runner fields, {pedigreesUpdated} pedigrees");
                }
            }

            _log($"[hri-metadata] finished: {racesProcessed} races, {runnersUpdated} runner fields, {pedigreesUpdated} pedigrees");
        }

        private (int races, int runners) ImportDate(DateTime date)
        {
            var meetings = GetMeetingUrls(date);
            var races = 0;
            var runners = 0;
            foreach (var meetingUrl in meetings)
            {
                foreach (var raceUrl in GetRaceUrls(meetingUrl))
                {
                    try
                    {
                        var inserted = ImportRace(raceUrl, date);
                        if (inserted > 0)
                        {
                            races++;
                            runners += inserted;
                        }
                    }
                    catch (Exception ex)
                    {
                        _log($"[hri] {raceUrl}: FAILED: {ex.Message}");
                    }
                }
            }

            return (races, runners);
        }

        private List<string> GetMeetingUrls(DateTime date)
        {
            var url = $"{BaseUrl}/Ajax/RaceResultsByDate?day={date.Day}&month={date.Month}&yr={date.Year}";
            var html = GetHtml(url);
            var document = new HtmlDocument();
            document.LoadHtml(html);
            var links = document.DocumentNode.SelectNodes("//a[contains(@href,'race-result?meeting=')]");
            if (links is null)
            {
                return new List<string>();
            }

            return links
                .Select(link => link.GetAttributeValue("href", ""))
                .Where(href => !string.IsNullOrWhiteSpace(href))
                .Select(href => href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? href
                    : BaseUrl + (href.StartsWith('/') ? href : "/" + href))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private List<string> GetRaceUrls(string meetingUrl)
        {
            var html = GetHtml(meetingUrl);
            var document = new HtmlDocument();
            document.LoadHtml(html);
            var links = document.DocumentNode.SelectNodes("//a[contains(@href,'race=')]");
            if (links is null)
            {
                return new List<string>();
            }

            var meetingQuery = new Uri(meetingUrl).Query.TrimStart('?');
            var meetingId = Regex.Match(meetingQuery, @"meeting=([^&]+)").Groups[1].Value;
            return links
                .Select(link => link.GetAttributeValue("href", ""))
                .Where(href => href.Contains("race=", StringComparison.OrdinalIgnoreCase))
                .Where(href => string.IsNullOrWhiteSpace(meetingId) || href.Contains("meeting=" + meetingId, StringComparison.OrdinalIgnoreCase))
                .Select(href => href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                    ? href
                    : BaseUrl + "/results/race-result" + (href.StartsWith('?') ? href : "?" + href.TrimStart('/')))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private int ImportRace(string url, DateTime fallbackDate)
        {
            var html = GetHtml(url);
            var document = new HtmlDocument();
            document.LoadHtml(html);

            var courseName = CleanText(document.DocumentNode
                .SelectSingleNode("//p[contains(@class,'race-course')]/a")?.InnerText);
            if (string.IsNullOrWhiteSpace(courseName))
            {
                return 0;
            }

            var raceDate = ParseHriDate(CleanText(document.DocumentNode
                .SelectSingleNode("//p[contains(@class,'date')]")?.InnerText)) ?? fallbackDate.Date;
            var going = CleanText(document.DocumentNode
                .SelectSingleNode("//p[strong[contains(.,'GOING')]]//em")?.InnerText);
            var details = document.DocumentNode.SelectSingleNode("//div[contains(@class,'race-details')]");
            if (details is null)
            {
                return 0;
            }

            var title = CleanText(details.SelectSingleNode(".//h2")?.InnerText);
            if (string.IsNullOrWhiteSpace(title))
            {
                return 0;
            }

            var detailItems = details.SelectNodes(".//li")?
                .Select(item => CleanText(item.InnerText))
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .ToList() ?? new List<string>();
            var raceTimeText = FindAfterColon(detailItems, "Race Time");
            var offTimeText = FindAfterColon(detailItems, "Off Time");
            var distanceText = detailItems.FirstOrDefault(item =>
                !item.Contains("ran", StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(item, @"\d\s*(?:m|f|y)", RegexOptions.IgnoreCase));
            var runnerCountText = Regex.Match(
                string.Join(" ", detailItems),
                @"(\d+)\s*ran",
                RegexOptions.IgnoreCase).Groups[1].Value;
            var purseMatch = Regex.Match(
                details.InnerText,
                @"of\s*€\s*([\d,]+(?:\.\d+)?)",
                RegexOptions.IgnoreCase);

            var scheduledOff = ParseClock(offTimeText)
                ?? ParseClock(document.DocumentNode
                    .SelectSingleNode("//select[@id='selected-page']/option[@selected]")?
                    .GetAttributeValue("value", ""))
                ?? TimeSpan.Zero;
            var distanceYards = ParseDistanceToYards(distanceText);
            var winningTimeMs = ParseWinningTimeMs(raceTimeText);
            var runnerCount = byte.TryParse(runnerCountText, out var count) ? (byte?)Math.Min(count, byte.MaxValue) : null;
            decimal? purse = purseMatch.Success &&
                             decimal.TryParse(purseMatch.Groups[1].Value.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedPurse)
                ? parsedPurse
                : null;

            var courseId = _repository.InsertCourse(new Course
            {
                Name = courseName,
                Country = "IRE",
                TimeZoneId = "Europe/Dublin"
            });
            var raceId = _repository.InsertRace(new Race
            {
                CourseId = courseId,
                RaceDate = raceDate,
                ScheduledOff = scheduledOff,
                ActualOff = null,
                Title = title,
                RaceType = string.Empty,
                Class = null,
                AgeRestriction = null,
                Surface = "Turf",
                Going = going,
                DistanceYards = (short)Math.Clamp(distanceYards, short.MinValue, short.MaxValue),
                DistanceText = distanceText ?? string.Empty,
                RunnerCount = runnerCount,
                Status = "Result",
                WinningTimeMs = winningTimeMs,
                WinningTimeText = raceTimeText,
                Purse = purse,
                Source = "HRI",
                SourceRaceId = url.Length <= 128 ? url : url[..128]
            });

            var panels = document.DocumentNode.SelectNodes("//div[@id='divRaceCard']/div[contains(@class,'panel')]");
            if (panels is null)
            {
                return 0;
            }

            var parsed = new List<ParsedHriRunner>();
            foreach (var panel in panels)
            {
                var placeText = CleanText(panel.SelectSingleNode(".//span[contains(@class,'place')]")?.InnerText);
                if (string.IsNullOrWhiteSpace(placeText) ||
                    placeText.Contains("N.R.", StringComparison.OrdinalIgnoreCase) ||
                    placeText.Contains("NON-RUNNER", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var horse = CleanHorseName(panel.SelectSingleNode(".//a[contains(@href,'/statistics/horse/data')]")?.InnerText);
                if (string.IsNullOrWhiteSpace(horse))
                {
                    horse = CleanHorseName(panel.SelectSingleNode(".//div[contains(@class,'panel-heading')]//ul[contains(@class,'race-card-ext')]/li[1]//span")?.InnerText);
                }

                if (string.IsNullOrWhiteSpace(horse))
                {
                    continue;
                }

                var headerText = CleanText(panel.SelectSingleNode(".//div[contains(@class,'panel-heading')]")?.InnerText);
                var bodyText = CleanText(panel.SelectSingleNode(".//div[contains(@class,'panel-body')]")?.InnerText);
                var jockey = CleanPersonName(panel.SelectSingleNode(".//a[contains(@href,'/statistics/jockey/data')]")?.InnerText);
                var trainer = CleanPersonName(panel.SelectSingleNode(".//a[contains(@href,'/statistics/trainer/data')]")?.InnerText);
                if (string.IsNullOrWhiteSpace(jockey))
                {
                    jockey = CleanPersonName(Regex.Match(headerText, @"\bR:\s*([^ ].*?)(?:\s+T:|$)", RegexOptions.IgnoreCase).Groups[1].Value);
                }

                if (string.IsNullOrWhiteSpace(trainer))
                {
                    trainer = CleanPersonName(Regex.Match(headerText, @"\bT:\s*(.+?)(?:\s+\d{1,2}\s*-\s*\d{1,2}|$)", RegexOptions.IgnoreCase).Groups[1].Value);
                }

                var draw = TryByte(Regex.Match(headerText, @"Drawn:\s*(\d+)", RegexOptions.IgnoreCase).Groups[1].Value);
                var weightText = Regex.Match(headerText, @"\b(\d{1,2})\s*-\s*(\d{1,2})\b").Value;
                byte? weightLbs = null;
                var weightMatch = Regex.Match(weightText, @"^(\d{1,2})\s*-\s*(\d{1,2})$");
                if (weightMatch.Success)
                {
                    var total = int.Parse(weightMatch.Groups[1].Value) * 14 + int.Parse(weightMatch.Groups[2].Value);
                    if (total is >= byte.MinValue and <= byte.MaxValue)
                    {
                        weightLbs = (byte)total;
                    }
                }

                var cloth = TryByte(Regex.Match(
                    CleanText(panel.SelectSingleNode(".//div[contains(@class,'panel-heading')]//ul[contains(@class,'race-card-ext')]/li[1]")?.InnerText),
                    @"^\s*(\d+)\.").Groups[1].Value);
                var age = TryByte(Regex.Match(bodyText, @"\b(\d{1,2})\s*YO\b", RegexOptions.IgnoreCase).Groups[1].Value);
                var ratingText = Regex.Match(bodyText, @"(?:Rating:|Rated)\s*(\d+)", RegexOptions.IgnoreCase).Groups[1].Value;
                short? rating = short.TryParse(ratingText, out var parsedRating) ? parsedRating : null;
                var finishPos = ParseFinishPosition(placeText);
                var outcome = finishPos.HasValue
                    ? string.Empty
                    : ParseOutcome(placeText);
                var beatenText = ExtractBeatenText(placeText);
                var beatenLengths = string.IsNullOrWhiteSpace(beatenText)
                    ? null
                    : RaceResultsScraper.ParseBeatenLengths(
                        Regex.Replace(beatenText, @"\blengths?\b", "", RegexOptions.IgnoreCase).Trim());

                parsed.Add(new ParsedHriRunner
                {
                    Horse = horse,
                    Trainer = trainer,
                    Jockey = jockey,
                    Cloth = cloth,
                    Draw = draw,
                    Age = age,
                    WeightLbs = weightLbs,
                    WeightText = weightText,
                    OfficialRating = rating,
                    FinishPos = finishPos,
                    OutcomeCode = outcome,
                    DistanceBeatenText = beatenText,
                    DistanceBeatenLengths = beatenLengths
                });
            }

            if (parsed.Count == 0)
            {
                return 0;
            }

            var refs = _repository.EnsureReferenceData(
                parsed.Select(runner => runner.Horse),
                parsed.Select(runner => runner.Trainer),
                parsed.Select(runner => runner.Jockey));
            var results = new List<RunnerResult>();
            foreach (var runner in parsed)
            {
                if (!refs.Horses.TryGetValue(runner.Horse, out var horseId))
                {
                    continue;
                }

                refs.Trainers.TryGetValue(runner.Trainer, out var trainerId);
                refs.Jockeys.TryGetValue(runner.Jockey, out var jockeyId);
                results.Add(new RunnerResult
                {
                    RaceId = raceId,
                    HorseId = horseId,
                    TrainerId = trainerId == 0 ? null : (short)trainerId,
                    JockeyId = jockeyId == 0 ? null : (short)jockeyId,
                    SaddleclothNumber = runner.Cloth,
                    Draw = runner.Draw,
                    Age = runner.Age,
                    WeightLbs = runner.WeightLbs,
                    WeightText = runner.WeightText,
                    OfficialRating = runner.OfficialRating,
                    FinishPos = runner.FinishPos,
                    OutcomeCode = runner.OutcomeCode,
                    DistanceBeatenText = runner.DistanceBeatenText,
                    DistanceBeatenLengths = runner.DistanceBeatenLengths,
                    Comment = null,
                    Source = "HRI",
                    SourceRunnerId = $"{url}#{runner.Cloth?.ToString(CultureInfo.InvariantCulture) ?? runner.Horse}"
                });
            }

            if (results.Count == 0)
            {
                return 0;
            }

            _repository.BulkInsertRunnerResults(results);
            return results.Count;
        }

        private bool HasHriRaces(DateTime date)
        {
            using var connection = new SqlConnection(_connectionString);
            var count = connection.ExecuteScalar<int>(
                "SELECT COUNT(*) FROM dbo.Race WHERE RaceDate = @Date AND Source = 'HRI'",
                new { Date = date.Date });
            return count > 0;
        }

        private string GetHtml(string url)
        {
            Exception? lastError = null;
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    using var response = _http.Send(
                        request,
                        HttpCompletionOption.ResponseContentRead);
                    if ((int)response.StatusCode is 429 or >= 500)
                    {
                        Thread.Sleep(TimeSpan.FromSeconds(2 * (attempt + 1)));
                        continue;
                    }

                    response.EnsureSuccessStatusCode();
                    using var stream = response.Content.ReadAsStream();
                    using var reader = new StreamReader(stream);
                    var html = reader.ReadToEnd();
                    if (_delayMs > 0)
                    {
                        Thread.Sleep(_delayMs);
                    }

                    return html;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    Thread.Sleep(TimeSpan.FromSeconds(2 * (attempt + 1)));
                }
            }

            throw lastError ?? new InvalidOperationException($"Could not fetch {url}");
        }

        private static string FindAfterColon(IEnumerable<string> items, string label)
        {
            var item = items.FirstOrDefault(text =>
                text.StartsWith(label, StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(item))
            {
                return string.Empty;
            }

            var colon = item.IndexOf(':');
            return colon >= 0 ? item[(colon + 1)..].Trim() : string.Empty;
        }

        private static TimeSpan? ParseClock(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var match = Regex.Match(value, @"(\d{1,2}):(\d{2})");
            if (!match.Success)
            {
                return null;
            }

            return new TimeSpan(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), 0);
        }

        private static int? ParseWinningTimeMs(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            var match = RaceTimePattern.Match(value.Trim());
            if (match.Success &&
                int.TryParse(match.Groups[1].Value, out var minutes) &&
                double.TryParse(match.Groups[2].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var seconds))
            {
                return (int)Math.Round((minutes * 60 + seconds) * 1000);
            }

            return RaceResultsScraper.ParseWinningMs(value);
        }

        private static int ParseDistanceToYards(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return 0;
            }

            var yards = 0;
            var miles = Regex.Match(text, @"(\d+)\s*m(?!\w)", RegexOptions.IgnoreCase);
            if (miles.Success)
            {
                yards += int.Parse(miles.Groups[1].Value) * 1760;
            }

            var furlongs = Regex.Match(text, @"(\d+)\s*f", RegexOptions.IgnoreCase);
            if (furlongs.Success)
            {
                yards += int.Parse(furlongs.Groups[1].Value) * 220;
            }

            var remaining = Regex.Match(text, @"(\d+)\s*(?:y|yds?)", RegexOptions.IgnoreCase);
            if (remaining.Success)
            {
                yards += int.Parse(remaining.Groups[1].Value);
            }

            return yards;
        }

        private static DateTime? ParseHriDate(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var match = Regex.Match(text, @"(\d{1,2})(?:st|nd|rd|th)?\s+([A-Za-z]{3})[A-Za-z]*\s+(\d{4})");
            if (!match.Success)
            {
                return null;
            }

            var value = $"{match.Groups[1].Value} {match.Groups[2].Value} {match.Groups[3].Value}";
            return DateTime.TryParseExact(
                value,
                "d MMM yyyy",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date)
                ? date
                : null;
        }

        private static short? ParseFinishPosition(string placeText)
        {
            var match = OrdinalPlace.Match(placeText);
            return match.Success && short.TryParse(match.Groups[1].Value, out var position)
                ? position
                : null;
        }

        private static string ParseOutcome(string placeText)
        {
            var text = placeText.ToLowerInvariant();
            if (text.Contains("p.u") || text.Contains("pu")) return "PU";
            if (text.Contains("fell")) return "F";
            if (text.Contains("unseated")) return "UR";
            if (text.Contains("brought down")) return "BD";
            if (text.Contains("refused")) return "R";
            if (text.Contains("ran out")) return "RO";
            if (text.Contains("slipped up")) return "SU";
            if (text.Contains("disq")) return "DSQ";
            if (text.Contains("void")) return "VOID";
            var letters = new string(text.Where(char.IsLetter).ToArray()).ToUpperInvariant();
            return letters;
        }

        private static string ExtractBeatenText(string placeText)
        {
            var dash = placeText.IndexOf('-');
            return dash >= 0
                ? CleanText(placeText[(dash + 1)..])
                : string.Empty;
        }

        private static string CleanHorseName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            var cleaned = CleanText(name);
            cleaned = CountrySuffix.Replace(cleaned, "");
            cleaned = HeadgearSuffix.Replace(cleaned, "");
            return cleaned.Trim();
        }

        private static string CleanPersonName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return string.Empty;
            }

            var cleaned = CleanText(name);
            cleaned = Regex.Replace(cleaned, @"\s*\(\d+\)\s*$", "");
            return cleaned.Trim();
        }

        private static string CleanText(string? value)
            => string.IsNullOrWhiteSpace(value)
                ? string.Empty
                : Whitespace.Replace(WebUtility.HtmlDecode(value), " ").Trim();

        private static byte? TryByte(string value)
            => byte.TryParse(value, out var parsed) ? parsed : null;

        private sealed class HriRaceRow
        {
            public int RaceId { get; set; }
            public string SourceRaceId { get; set; } = string.Empty;
        }

        private sealed class HorseRow
        {
            public int HorseId { get; set; }
            public string Name { get; set; } = string.Empty;
        }

        private sealed class ExistingRunner
        {
            public int RunnerResultId { get; set; }
            public int HorseId { get; set; }
            public string Name { get; set; } = string.Empty;
        }

        private sealed class ParsedHriRunner
        {
            public string Horse { get; set; } = string.Empty;
            public string Trainer { get; set; } = string.Empty;
            public string Jockey { get; set; } = string.Empty;
            public byte? Cloth { get; set; }
            public byte? Draw { get; set; }
            public byte? Age { get; set; }
            public byte? WeightLbs { get; set; }
            public string WeightText { get; set; } = string.Empty;
            public short? OfficialRating { get; set; }
            public short? FinishPos { get; set; }
            public string OutcomeCode { get; set; } = string.Empty;
            public string DistanceBeatenText { get; set; } = string.Empty;
            public decimal? DistanceBeatenLengths { get; set; }
        }

        public void Dispose() => _http.Dispose();
    }
}
