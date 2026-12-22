using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using HorseRacingML.Models;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Parses Horse Racing Ireland racecards and IHRB ground reports. The
    /// parsers are pure (HTML in, models out) so they can be tested against
    /// captured pages without network or database access.
    /// </summary>
    public static class HriRacecardParser
    {
        private static readonly Regex MeetingHref = new(
            @"meeting=(?<meeting>[^&""'\s>]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RaceHref = new(
            @"race=(?<race>[^&""'\s>]+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex HorseIdHref = new(
            @"hid=(?<id>\d+)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex OrdinalSuffix = new(
            @"(\d{1,2})(?:st|nd|rd|th)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex WeightPattern = new(
            @"^(?<st>\d{1,2})\s*[- ]\s*(?<lb>\d{1,2})$",
            RegexOptions.Compiled);
        private static readonly Regex AgePattern = new(
            @"^(?<age>\d{1,2})\s*(?:YO|Y\.O\.?|yo)$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex RatingPattern = new(
            @"Rating\s*:?\s*(?<rating>\d{2,3})",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DrawPattern = new(
            @"(?:Drawn?|Draw)\s*:?\s*(?<draw>\d{1,2})\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TimePattern = new(
            @"(?<h>\d{1,2}):(?<m>\d{2})",
            RegexOptions.Compiled);
        private static readonly Regex MoneyPattern = new(
            @"€\s*(?<amount>[\d,]+(?:\.\d+)?)|EUR\s*(?<amount2>[\d,]+(?:\.\d+)?)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex GoingWordPattern = new(
            @"\b(heavy|soft to heavy|soft|yielding to soft|yielding|good to yielding|good to soft|good to firm|good|firm|standard(?:\s*/\s*slow)?)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex GroundUpdateTimestamp = new(
            @"^(?<day>\d{1,2})(?:st|nd|rd|th)?\s+(?<mon>[A-Za-z]{3,9})(?:\s*[-–]\s*(?<time>\d{1,2}[.:]\d{2}\s*(?:am|pm)?))?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex UpdateTimePart = new(
            @"^(?<day>\d{1,2})(?:st|nd|rd|th)?\s+(?<mon>[A-Za-z]{3,9})\s*(?:[-–]\s*)?(?<time>\d{1,2}[.:]\d{2}\s*(?:am|pm)?)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static IReadOnlyList<HriRaceLink> ParseMeetingLinks(string html)
        {
            var results = new List<HriRaceLink>();
            if (string.IsNullOrWhiteSpace(html))
            {
                return results;
            }

            var document = new HtmlDocument();
            document.LoadHtml(html);
            foreach (var item in document.DocumentNode.SelectNodes("//div[contains(@class,'race-result-item')]") ??
                                Enumerable.Empty<HtmlNode>())
            {
                string course = CleanText(item.SelectSingleNode(".//div[contains(@class,'race-result-item-header')]//h2//a")?.InnerText)
                                ?? string.Empty;
                foreach (var anchor in item.SelectNodes(".//a[contains(@href,'/racecards/details')]") ??
                                         Enumerable.Empty<HtmlNode>())
                {
                    string href = WebUtility.HtmlDecode(anchor.GetAttributeValue("href", string.Empty));
                    var meetingMatch = MeetingHref.Match(href);
                    var raceMatch = RaceHref.Match(href);
                    if (!meetingMatch.Success || !raceMatch.Success)
                    {
                        continue;
                    }

                    string? timeText = null;
                    var row = anchor.Ancestors("tr").FirstOrDefault();
                    if (row is not null)
                    {
                        timeText = CleanText(row.SelectSingleNode("./td[1]")?.InnerText);
                    }

                    string? title = CleanText(anchor.InnerText);
                    results.Add(new HriRaceLink
                    {
                        MeetingKey = WebUtility.UrlDecode(meetingMatch.Groups["meeting"].Value).Trim(),
                        RaceKey = WebUtility.UrlDecode(raceMatch.Groups["race"].Value).Trim(),
                        CourseName = course,
                        RaceTimeText = timeText,
                        RaceTitle = title,
                        Url = href.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                            ? href
                            : "https://www.hri.ie" + (href.StartsWith('/') ? href : "/" + href)
                    });
                }
            }

            return results;
        }

        public static HriRacecardDetails ParseRacecard(
            string html,
            string meetingKey,
            string raceKey)
        {
            var details = new HriRacecardDetails
            {
                MeetingKey = meetingKey,
                RaceKey = raceKey
            };
            if (string.IsNullOrWhiteSpace(html))
            {
                return details;
            }

            var document = new HtmlDocument();
            document.LoadHtml(html);

            details.CourseName = CleanText(
                document.DocumentNode.SelectSingleNode("//p[contains(@class,'race-course')]")?.InnerText)
                ?? CleanText(document.DocumentNode.SelectSingleNode("//p[contains(@class,'race-course')]/a")?.InnerText)
                ?? string.Empty;
            string? dateText = CleanText(
                document.DocumentNode.SelectSingleNode("//p[contains(@class,'date')]")?.InnerText);
            details.FixtureDate = ParseFixtureDate(dateText) ?? DateTime.MinValue;

            var goingNode = document.DocumentNode.SelectNodes("//div[contains(@class,'race-card-header')]//p[strong[contains(.,'GOING')]]")?.FirstOrDefault();
            if (goingNode is not null)
            {
                string goingText = CleanText(goingNode.InnerText) ?? string.Empty;
                int colon = goingText.IndexOf(':');
                if (colon >= 0)
                {
                    goingText = goingText[(colon + 1)..];
                }
                details.GoingText = CleanText(goingText);
            }

            details.RaceName = CleanText(
                document.DocumentNode.SelectSingleNode("//div[contains(@class,'race-details')]/h2")?.InnerText);
            var raceDetailsNode = document.DocumentNode.SelectSingleNode("//div[contains(@class,'race-details')]");
            if (raceDetailsNode is not null)
            {
                string raceDetailsText = CleanText(raceDetailsNode.InnerText) ?? string.Empty;
                var stageMatch = Regex.Match(raceDetailsText, @"Stage\s*:?\s*(?<stage>.*?)(?:\s*€|\s*EUR|$)", RegexOptions.IgnoreCase);
                details.StageText = stageMatch.Success ? CleanText(stageMatch.Groups["stage"].Value) : null;

                var money = MoneyPattern.Match(raceDetailsText);
                if (money.Success)
                {
                    string amountText = (money.Groups["amount"].Success ? money.Groups["amount"].Value : money.Groups["amount2"].Value)
                        .Replace(",", string.Empty);
                    if (decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var prize))
                    {
                        details.PrizeAmount = prize;
                    }
                }

                foreach (var li in raceDetailsNode.SelectNodes(".//ul[contains(@class,'list-inline')]/li") ??
                                   Enumerable.Empty<HtmlNode>())
                {
                    string text = CleanText(li.InnerText) ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(details.DistanceText) &&
                        Regex.IsMatch(text, @"^\d+(?:\.\d+)?\s*(?:m|f|y)\b", RegexOptions.IgnoreCase))
                    {
                        details.DistanceText = text;
                        details.DistanceYards = TryParseDistanceYards(text);
                    }
                    if (Regex.IsMatch(text, @"^(?:Hurdle|Chase|Flat|NH Flat|Bumper|Maiden|Handicap|Stakes|Novice)", RegexOptions.IgnoreCase) &&
                        string.IsNullOrWhiteSpace(details.RaceType))
                    {
                        // Racecard type is refined from the race title below.
                    }
                }
            }

            details.RaceType = DeriveRaceType(details.RaceName);
            details.Surface = details.RaceType is "hurdle" or "chase" or "nh flat" ? "Turf" : null;
            details.RaceTime = ParseTime(raceKey)
                ?? ParseCompactRaceKeyTime(raceKey)
                ?? ParseFirstTimeFromTabs(document);

            var panels = document.DocumentNode.SelectNodes("//div[@id='divRaceCard']/div[contains(@class,'panel')]");
            if (panels is not null)
            {
                int panelIndex = 0;
                foreach (var panel in panels)
                {
                    panelIndex++;
                    var runner = ParseRunner(panel, panelIndex);
                    if (runner is not null && !string.IsNullOrWhiteSpace(runner.HorseName))
                    {
                        details.Runners.Add(runner);
                    }
                }
            }

            return details;
        }

        private static HriRunnerEntry? ParseRunner(HtmlNode panel, int panelIndex)
        {
            string panelText = CleanText(panel.InnerText) ?? string.Empty;
            var bodyHorseAnchor = panel.SelectSingleNode(".//div[contains(@class,'panel-body')]//a[contains(@href,'statistics/horse/data')]");
            string? horseName = CleanText(bodyHorseAnchor?.InnerText);
            string? href = bodyHorseAnchor?.GetAttributeValue("href", string.Empty);
            if (string.IsNullOrWhiteSpace(horseName))
            {
                horseName = CleanText(panel.SelectSingleNode(".//div[contains(@class,'panel-heading')]//li[1]//span")?.InnerText);
            }
            if (string.IsNullOrWhiteSpace(horseName))
            {
                horseName = CleanText(panel.SelectSingleNode(".//div[contains(@class,'panel-heading')]//h5")?.InnerText);
            }
            if (string.IsNullOrWhiteSpace(horseName))
            {
                return null;
            }

            var runner = new HriRunnerEntry
            {
                HorseName = horseName!,
                ClothNumber = panelIndex <= byte.MaxValue ? (byte)panelIndex : null
            };

            if (!string.IsNullOrWhiteSpace(href))
            {
                var idMatch = HorseIdHref.Match(href);
                if (idMatch.Success && long.TryParse(idMatch.Groups["id"].Value, out var hid) && hid > 0)
                {
                    runner.SourceHorseId = hid;
                }
            }

            var heading = panel.SelectSingleNode(".//div[contains(@class,'panel-heading')]");
            if (heading is not null)
            {
                var strongItems = heading.SelectNodes(".//li[contains(@class,'')]/strong") ??
                                  heading.SelectNodes(".//strong") ??
                                  Enumerable.Empty<HtmlNode>();
                foreach (var strong in strongItems)
                {
                    string text = CleanText(strong.InnerText) ?? string.Empty;
                    var weightMatch = WeightPattern.Match(text);
                    if (weightMatch.Success &&
                        byte.TryParse(weightMatch.Groups["st"].Value, out var stones) &&
                        byte.TryParse(weightMatch.Groups["lb"].Value, out var pounds))
                    {
                        runner.WeightText = $"{stones}-{pounds}";
                        runner.WeightLbs = (short)(stones * 14 + pounds);
                    }
                }

                var headingListItems = heading.SelectNodes(".//ul/li") ?? Enumerable.Empty<HtmlNode>();
                foreach (var li in headingListItems)
                {
                    string liText = CleanText(li.InnerText) ?? string.Empty;
                    if (liText.Length == 1 && "BCTVHLS".Contains(liText, StringComparison.OrdinalIgnoreCase))
                    {
                        runner.HeadgearCode = liText.ToUpperInvariant();
                        runner.HeadgearDescription = HeadgearName(liText);
                    }
                }
            }

            var body = panel.SelectSingleNode(".//div[contains(@class,'panel-body')]");
            if (body is not null)
            {
                var firstList = body.SelectSingleNode(".//ul[contains(@class,'list-inline')]");
                var items = firstList?.SelectNodes("./li")?
                    .Select(li => CleanText(li.InnerText) ?? string.Empty)
                    .Where(text => !string.IsNullOrWhiteSpace(text))
                    .ToList();
                if (items is not null && items.Count > 0)
                {
                    var ageMatch = AgePattern.Match(items[0].Replace(" ", string.Empty));
                    if (ageMatch.Success && byte.TryParse(ageMatch.Groups["age"].Value, out var age))
                    {
                        runner.Age = age;
                    }
                    if (items.Count > 1 && items[1].Length <= 4)
                    {
                        runner.Colour = items[1];
                    }
                    if (items.Count > 2 && items[2].Length <= 2)
                    {
                        runner.Sex = MapSex(items[2]);
                    }
                }

                string bodyText = CleanText(body.InnerText) ?? string.Empty;
                var ratingMatch = RatingPattern.Match(bodyText);
                if (ratingMatch.Success && short.TryParse(ratingMatch.Groups["rating"].Value, out var rating))
                {
                    runner.OfficialRating = rating;
                }
                var drawMatch = DrawPattern.Match(bodyText);
                if (drawMatch.Success && byte.TryParse(drawMatch.Groups["draw"].Value, out var draw))
                {
                    runner.Draw = draw;
                }

                var formAnchor = body.SelectNodes(".//li[contains(.,'Form')]//a")?.FirstOrDefault();
                if (formAnchor is not null)
                {
                    runner.Form = CleanText(formAnchor.InnerText);
                }
            }

            runner.TrainerName = CleanText(panel.SelectSingleNode(".//a[contains(@href,'statistics/trainer/data')]")?.InnerText)
                                 ?? CleanText(panel.SelectSingleNode(".//li[contains(.,'Trainer')]//a")?.InnerText);
            runner.JockeyName = CleanText(panel.SelectSingleNode(".//a[contains(@href,'statistics/jockey/data')]")?.InnerText);
            runner.OwnerName = CleanText(panel.SelectSingleNode(".//a[contains(@href,'statistics/owners/data')]")?.InnerText);

            bool isNonRunner = Regex.IsMatch(panelText, @"\bNON[\s-]?RUNNER\b|\bN/R\b", RegexOptions.IgnoreCase) ||
                               (panel.GetAttributeValue("class", string.Empty).Contains("non-runner", StringComparison.OrdinalIgnoreCase));
            if (isNonRunner)
            {
                runner.IsNonRunner = true;
                var reasonMatch = Regex.Match(panelText, @"(?:Non[\s-]?runner|N/R)\s*[:\-]?\s*(?<reason>[^.]{3,120})", RegexOptions.IgnoreCase);
                if (reasonMatch.Success)
                {
                    runner.NonRunnerReason = CleanText(reasonMatch.Groups["reason"].Value);
                }
            }

            // If the heading carries an explicit non-runner marker, remove the
            // horse name from the heading weight parse path.
            return runner;
        }

        /// <summary>
        /// Parses the IHRB Ground Reports page into one or more dated updates per
        /// course. The page contains a current block and a "previous ground
        /// updates" block, each laid out as a course card + rich-text update list.
        /// </summary>
        public static IReadOnlyList<IhrbGroundUpdate> ParseGroundReports(string html, DateTime? referenceDate = null)
        {
            var results = new List<IhrbGroundUpdate>();
            if (string.IsNullOrWhiteSpace(html))
            {
                return results;
            }

            var document = new HtmlDocument();
            document.LoadHtml(html);
            var reference = referenceDate ?? DateTime.Today;

            var blocks = document.DocumentNode.SelectNodes("//div[contains(@class,'people-widget')]");
            if (blocks is null)
            {
                return results;
            }

            foreach (var block in blocks)
            {
                string courseName = CleanText(block.SelectSingleNode(".//div[contains(@class,'people-card')]//h2")?.InnerText)
                                    ?? CleanText(block.SelectSingleNode(".//h2")?.InnerText)
                                    ?? string.Empty;
                if (string.IsNullOrWhiteSpace(courseName))
                {
                    continue;
                }

                string? fixtureDateText = CleanText(block.SelectSingleNode(".//div[contains(@class,'people-card')]//p")?.InnerText);
                DateTime? fixtureDate = ParseFlexibleFixtureDate(fixtureDateText, reference);

                var paragraphs = block.SelectNodes(".//div[contains(@class,'rich-text')]//p") ??
                                 block.SelectNodes(".//p");
                if (paragraphs is null)
                {
                    continue;
                }

                var blockUpdates = new List<IhrbGroundUpdate>();
                foreach (var paragraph in paragraphs)
                {
                    string text = CleanText(paragraph.InnerText) ?? string.Empty;
                    if (text.Length < 12)
                    {
                        continue;
                    }

                    // The update usually starts with a bold timestamp, e.g.
                    // "17 December 8.26am -". Split it from the report body.
                    var strong = paragraph.SelectSingleNode("./strong|./b");
                    string? timestampText = CleanText(strong?.InnerText);
                    string bodyText = text;
                    if (!string.IsNullOrWhiteSpace(timestampText))
                    {
                        bodyText = CleanText(text.StartsWith(timestampText!, StringComparison.OrdinalIgnoreCase)
                            ? text[timestampText!.Length..].TrimStart(' ', '-', '\u2013', '\u2014', ':', '\u00a0')
                            : text) ?? string.Empty;
                    }
                    else
                    {
                        var match = Regex.Match(text, @"^(?<ts>\d{1,2}(?:st|nd|rd|th)?\s+[A-Za-z]{3,9}(?:\s*[-–]\s*\d{1,2}[.:]\d{2}\s*(?:am|pm)?)?)\s*[-–:]?\s*(?<body>.*)$", RegexOptions.IgnoreCase);
                        if (match.Success)
                        {
                            timestampText = match.Groups["ts"].Value;
                            bodyText = match.Groups["body"].Value.Trim();
                        }
                    }

                    if (string.IsNullOrWhiteSpace(bodyText) || bodyText.Length < 8)
                    {
                        continue;
                    }

                    // Skip fixture-only headings that leaked into a paragraph
                    // (for example "Racing on the inside track" snippets are
                    // still useful track-condition context, so only skip pure
                    // signage).
                    var update = new IhrbGroundUpdate
                    {
                        CourseName = courseName!.Trim(),
                        FixtureDateText = fixtureDateText,
                        FixtureDate = fixtureDate,
                        SourceTimestamp = ParseGroundUpdateTimestamp(timestampText, reference),
                        Text = bodyText
                    };
                    ExtractConditionFields(update);
                    blockUpdates.Add(update);
                }

                // Anchor every fixture date in the block to the latest update
                // timestamp. Ground-report sections list past fixtures whose
                // "20 June" heading belongs to the update year even when that
                // date is six months before today's reference date.
                DateTime? latestUpdate = blockUpdates
                    .Where(item => item.SourceTimestamp.HasValue)
                    .Select(item => item.SourceTimestamp)
                    .OrderByDescending(value => value)
                    .FirstOrDefault();
                if (fixtureDate.HasValue && latestUpdate.HasValue)
                {
                    fixtureDate = InferNearestYear(
                        fixtureDate.Value.Month,
                        fixtureDate.Value.Day,
                        latestUpdate.Value);
                }
                foreach (var update in blockUpdates)
                {
                    update.FixtureDate = fixtureDate;
                    results.Add(update);
                }
            }

            return results;
        }

        private static void ExtractConditionFields(IhrbGroundUpdate update)
        {
            string text = update.Text;
            var goingMatch = GoingWordPattern.Match(text);
            if (goingMatch.Success)
            {
                // Keep the full first sentence containing the going phrase so
                // track-specific qualifiers such as "(Hurdle)" survive.
                int start = Math.Max(0, goingMatch.Index - 60);
                int end = Math.Min(text.Length, goingMatch.Index + goingMatch.Length + 80);
                string snippet = text[start..end];
                int sentenceEnd = snippet.IndexOf('.');
                if (sentenceEnd > goingMatch.Length)
                {
                    snippet = snippet[..sentenceEnd];
                }
                update.GoingText = Truncate(ExtractGoingPhrase(snippet, update.CourseName) ?? goingMatch.Value.Trim(), 128);
            }

            update.Rails = Truncate(ExtractSentence(text, @"\brail\b|\bfresh ground\b|\bracing (?:on|line)\b|\bstalls?\b|\bfences?\b|\bhurdles?\b|\bwidth\b|\bwide\b|\bstand side\b|\bstands side\b", excludeStalls: true), 2000);
            update.Stalls = Truncate(ExtractSentence(text, @"\bstalls?\b", excludeStalls: false), 1000);
            update.Watering = Truncate(ExtractSentence(text, @"\bwater(?:ed|ing)?\b", excludeStalls: false), 2000);
            update.Weather = Truncate(ExtractSentence(text, @"\bforecast\b|\brain\b|\bshowers?\b|\bdrizzle\b|\bdry\b|\bovercast\b|\bsunny\b|\bwind\b|\bfog\b|\bfrost\b|\btemperature", excludeStalls: false), 2000);
            if (Regex.IsMatch(text, @"\binspect(?:ion|ions|ed)?\b", RegexOptions.IgnoreCase))
            {
                update.InspectionText = Truncate(ExtractSentence(text, @"\binspect(?:ion|ions|ed)?\b", excludeStalls: false), 1000);
            }

            bool abandoned = Regex.IsMatch(text, @"\b(?:cancelled|canceled|abandoned|unfit for racing|not fit for racing|meeting (?:is )?off)\b", RegexOptions.IgnoreCase) &&
                             !Regex.IsMatch(text, @"\bfixture goes ahead\b", RegexOptions.IgnoreCase);
            update.Abandoned = abandoned;
            if (abandoned)
            {
                update.AbandonmentText = Truncate(ExtractSentence(text, @"\b(?:cancelled|canceled|abandoned|unfit for racing|not fit for racing)\b", excludeStalls: false) ?? text, 1000);
            }
        }

        private static string? ExtractSentence(string text, string pattern, bool excludeStalls)
        {
            // Split on sentence-ish delimiters but keep decimal points inside.
            var parts = Regex.Split(text, @"(?<=[.!?])\s+|\s+[—–]\s+|\s+-\s+");
            foreach (var raw in parts)
            {
                string part = raw.Trim();
                if (part.Length < 3)
                {
                    continue;
                }
                if (excludeStalls && Regex.IsMatch(part, @"^\s*Stalls\b", RegexOptions.IgnoreCase))
                {
                    continue;
                }
                if (Regex.IsMatch(part, pattern, RegexOptions.IgnoreCase))
                {
                    return part;
                }
            }
            return null;
        }

        private static string? ExtractGoingPhrase(string snippet, string courseName)
        {
            string text = snippet.Trim();
            // Drop phrases like "The ground at Leopardstown is" / "Leopardstown remains".
            text = Regex.Replace(text, @"^.*?\bat\s+" + Regex.Escape(courseName) + @"\s+(?:is|was|remains|remained|now)\s+", string.Empty, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"^.*?\b" + Regex.Escape(courseName) + @"\s+(?:is|was|remains|remained|now)\s+", string.Empty, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"^(?:Following|After|With)[^,]*,?\s*", string.Empty, RegexOptions.IgnoreCase);
            return text.Trim(' ', '-', '–', ',');
        }

        private static DateTime? ParseFixtureDate(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            string normalized = OrdinalSuffix.Replace(text, "$1");
            normalized = Whitespace.Replace(normalized, " ").Trim();
            string[] formats =
            {
                "dddd, d MMM yyyy", "dddd d MMM yyyy", "d MMM yyyy", "dd MMM yyyy",
                "dddd, d MMMM yyyy", "d MMMM yyyy"
            };
            if (DateTime.TryParseExact(normalized, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                return parsed.Date;
            }
            if (DateTime.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                return parsed.Date;
            }
            return null;
        }

        private static DateTime? ParseFlexibleFixtureDate(string? text, DateTime reference)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // Examples: "Saturday, 26 December", "Saturday-Tuesday, 26-29 December".
            var monthMatch = Regex.Match(text, @"(?<day>\d{1,2})(?:\s*[-–]\s*\d{1,2})?\s+(?<month>[A-Za-z]+)");
            if (!monthMatch.Success)
            {
                return null;
            }

            if (!DateTime.TryParseExact(
                $"{monthMatch.Groups["day"].Value} {monthMatch.Groups["month"].Value} {reference.Year}",
                new[] { "d MMMM yyyy", "d MMM yyyy" },
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
            {
                return null;
            }

            // Infer the year from proximity to the reference date rather than
            // blindly rolling old fixtures forward. A 5 December fixture seen
            // on 20 December belongs to the current year, while a 5 January
            // fixture belongs to the next year.
            parsed = InferNearestYear(parsed.Month, parsed.Day, reference);
            return parsed.Date;
        }

        private static DateTime InferNearestYear(int month, int day, DateTime anchor)
        {
            DateTime best = new DateTime(anchor.Year, month, day);
            DateTime? closest = null;
            double bestDistance = double.MaxValue;
            foreach (int year in new[] { anchor.Year - 1, anchor.Year, anchor.Year + 1 })
            {
                DateTime candidate;
                try
                {
                    candidate = new DateTime(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));
                }
                catch
                {
                    continue;
                }
                double distance = Math.Abs((candidate.Date - anchor.Date).TotalDays);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    closest = candidate;
                }
            }
            return closest ?? best;
        }

        private static DateTime? ParseGroundUpdateTimestamp(string? text, DateTime reference)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var match = UpdateTimePart.Match(text.Trim());
            if (!match.Success)
            {
                return null;
            }

            string normalized = $"{match.Groups["day"].Value} {match.Groups["mon"].Value} {reference.Year}";
            if (!DateTime.TryParseExact(
                normalized,
                new[] { "d MMMM yyyy", "d MMM yyyy", "d MMM. yyyy" },
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
            {
                return null;
            }

            date = InferNearestYear(date.Month, date.Day, reference);
            if (date.Date > reference.Date.AddDays(1))
            {
                date = date.AddYears(-1);
            }

            if (match.Groups["time"].Success)
            {
                string timeText = match.Groups["time"].Value.Replace('.', ':').Replace(" ", string.Empty);
                if (DateTime.TryParseExact(
                    timeText,
                    new[] { "H:mm", "HH:mm", "h:mmtt", "hh:mmtt" },
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var time))
                {
                    return date.Date + time.TimeOfDay;
                }
            }

            return date.Date;
        }

        private static TimeSpan? ParseTime(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            var match = TimePattern.Match(text);
            if (!match.Success)
            {
                return null;
            }
            if (int.TryParse(match.Groups["h"].Value, out var hour) &&
                int.TryParse(match.Groups["m"].Value, out var minute) &&
                hour is >= 0 and <= 23 && minute is >= 0 and <= 59)
            {
                return new TimeSpan(hour, minute, 0);
            }
            return null;
        }

        private static TimeSpan? ParseCompactRaceKeyTime(string? raceKey)
        {
            if (string.IsNullOrWhiteSpace(raceKey))
            {
                return null;
            }
            string digits = new string(raceKey.Where(char.IsDigit).ToArray());
            if (digits.Length is 3 or 4 &&
                int.TryParse(digits, out var value))
            {
                int hour = value / 100;
                int minute = value % 100;
                if (hour is >= 0 and <= 23 && minute is >= 0 and <= 59)
                {
                    return new TimeSpan(hour, minute, 0);
                }
            }
            return null;
        }

        private static TimeSpan? ParseFirstTimeFromTabs(HtmlDocument document)
        {
            var anchor = document.DocumentNode.SelectSingleNode("//ul[contains(@class,'race-tabs')]/li[contains(@class,'active')]/a");
            return ParseTime(anchor?.InnerText);
        }

        private static int? TryParseDistanceYards(string text)
        {
            int yards = 0;
            bool found = false;
            foreach (Match match in Regex.Matches(text, @"(?<value>\d+(?:\.\d+)?)\s*(?<unit>m|f|y)", RegexOptions.IgnoreCase))
            {
                if (!double.TryParse(match.Groups["value"].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                {
                    continue;
                }
                switch (match.Groups["unit"].Value.ToLowerInvariant())
                {
                    case "m": yards += (int)Math.Round(value * 1760); break;
                    case "f": yards += (int)Math.Round(value * 220); break;
                    case "y": yards += (int)Math.Round(value); break;
                }
                found = true;
            }
            return found && yards > 0 ? yards : null;
        }

        private static string? DeriveRaceType(string? raceName)
        {
            string name = raceName ?? string.Empty;
            if (Regex.IsMatch(name, @"\b(?:flat race|bumper|nh flat)\b", RegexOptions.IgnoreCase)) return "nh flat";
            if (Regex.IsMatch(name, @"\bhurdle\b", RegexOptions.IgnoreCase)) return "hurdle";
            if (Regex.IsMatch(name, @"\b(?:chase|steeplechase)\b", RegexOptions.IgnoreCase)) return "chase";
            return "flat";
        }

        private static string? MapSex(string value)
        {
            return value.Trim().ToUpperInvariant() switch
            {
                "G" => "Gelding",
                "M" => "Mare",
                "F" => "Filly",
                "C" => "Colt",
                "H" => "Horse",
                "R" => "Rig",
                _ => value.Trim()
            };
        }

        private static string? HeadgearName(string code)
        {
            return code.Trim().ToUpperInvariant() switch
            {
                "B" => "Blinkers",
                "C" => "Cheek Pieces",
                "T" => "Tongue Strap",
                "V" => "Visor",
                "H" => "Hood",
                "S" => "Sheepskin Cheek Pieces",
                "L" => "Sheepskin Noseband",
                _ => code.Trim()
            };
        }

        private static string? CleanText(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            string decoded = WebUtility.HtmlDecode(value).Replace('\u00a0', ' ');
            string normalized = Whitespace.Replace(decoded, " ").Trim();
            return normalized.Length == 0 ? null : normalized;
        }

        private static string? Truncate(string? value, int maxLength)
            => string.IsNullOrEmpty(value) || value.Length <= maxLength ? value : value[..maxLength];
    }
}
