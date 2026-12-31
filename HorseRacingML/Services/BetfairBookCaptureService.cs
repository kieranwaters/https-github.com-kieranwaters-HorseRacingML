using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Data;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Extensions.Configuration;
using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;

namespace HorseRacingML.Services
{
    public sealed class BetfairBookCaptureSummary
    {
        public int MarketsRead { get; set; }
        public int MarketsCaptured { get; set; }
        public int RunnerSnapshots { get; set; }
        public int MarketBookSnapshotsInserted { get; set; }
        public int Warnings { get; set; }
    }

    /// <summary>
    /// Captures live Betfair Exchange order-book snapshots: best three back/lay
    /// prices and sizes, total matched, book percentages and (when exposed)
    /// projected SP, plus the full extracted ladder JSON. Runs through the
    /// shared navigation gate and never clicks a bet button.
    /// </summary>
    public sealed class BetfairBookCaptureService
    {
        private readonly BetfairNavigationService _navigation;
        private readonly IConfiguration _configuration;

        public BetfairBookCaptureService(
            BetfairNavigationService navigation,
            IConfiguration configuration)
        {
            _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        }

        public async Task<BetfairBookCaptureSummary> CaptureAsync(
            IReadOnlyCollection<int>? windowMinutes = null,
            int toleranceMinutes = 3,
            bool includeAllUpcoming = true,
            Action<string>? log = null,
            CancellationToken cancellationToken = default)
        {
            var summary = new BetfairBookCaptureSummary();
            void Log(string message)
            {
                try { log?.Invoke(message); } catch { }
            }

            if (_navigation.HasActiveManualBetSlipLease)
            {
                Log("Betfair book capture skipped while a manual bet slip is open.");
                return summary;
            }

            string connectionString = _configuration.GetConnectionString("HorseRacingDb")
                ?? throw new InvalidOperationException("Connection string 'HorseRacingDb' is not configured.");
            var racingRepository = new RacingRepository(connectionString);
            var marketRepository = new MarketDataRepository(connectionString);
            DateTime nowUtc = DateTime.UtcNow;

            await _navigation.LoginOpenRaceTabsAndRunAsync(driver =>
            {
                var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(12));
                var handledMarkets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var handle in driver.WindowHandles.ToList())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        driver.SwitchTo().Window(handle);
                    }
                    catch
                    {
                        continue;
                    }

                    string url = driver.Url;
                    if (!url.Contains("/horse-racing/", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string? marketId = BetfairBookExtraction.ExtractMarketId(url);
                    if (string.IsNullOrWhiteSpace(marketId) || !handledMarkets.Add(marketId))
                    {
                        continue;
                    }

                    try
                    {
                        wait.Until(d => d.FindElements(By.CssSelector(".runner-line")).Count > 0);
                    }
                    catch (WebDriverTimeoutException)
                    {
                        continue;
                    }

                    try
                    {
                        summary.MarketsRead++;
                        var header = ReadHeader(driver);
                        string offTimeText = header.GetValueOrDefault("offTimeText", string.Empty);
                        string venueText = header.GetValueOrDefault("venueText", string.Empty);
                        string eventDateText = header.GetValueOrDefault("eventDateText", string.Empty);
                        string raceDetailsText = header.GetValueOrDefault("raceDetailsText", string.Empty);
                        string documentTitle = header.GetValueOrDefault("documentTitle", string.Empty);
                        string title = header.GetValueOrDefault("title", string.Empty);
                        string totalMatchedText = header.GetValueOrDefault("totalMatchedText", string.Empty);
                        string projectedSpText = header.GetValueOrDefault("projectedSpText", string.Empty);

                        TimeSpan? offTime = TryParseTime(offTimeText);
                        var (venueTime, venueName, venueCountry) = ParseVenueDetails(venueText);
                        offTime ??= venueTime;
                        DateTime? parsedRaceDate = ParseEventDate(eventDateText, DateTime.Today);
                        if (!parsedRaceDate.HasValue)
                        {
                            parsedRaceDate = ParseEventDateFromTitle(documentTitle, DateTime.Today);
                        }
                        if (!parsedRaceDate.HasValue)
                        {
                            parsedRaceDate = DateTime.Today;
                        }

                        UpcomingRace? upcoming = null;
                        try
                        {
                            upcoming = racingRepository.GetUpcomingRaceByMarketId(marketId);
                        }
                        catch
                        {
                            // Upcoming table is optional.
                        }

                        DateTime raceDate = upcoming?.RaceDate.Date ?? parsedRaceDate.Value.Date;
                        TimeSpan? scheduledOff = upcoming?.ScheduledOff ?? offTime;
                        string? effectiveTitle = !string.IsNullOrWhiteSpace(upcoming?.Title)
                            ? upcoming!.Title
                            : NormalizeTitle(!string.IsNullOrWhiteSpace(title)
                                ? title
                                : (!string.IsNullOrWhiteSpace(documentTitle)
                                    ? documentTitle
                                    : $"{venueName ?? "Unknown"} {raceDetailsText}".Trim()));
                        string? effectiveVenue = !string.IsNullOrWhiteSpace(upcoming?.VenueName) ? upcoming!.VenueName : venueName;
                        string? effectiveCountry = !string.IsNullOrWhiteSpace(upcoming?.VenueCountry) ? upcoming!.VenueCountry : venueCountry;

                        DateTime? offUtc = scheduledOff.HasValue
                            ? ToUkUtc(raceDate + scheduledOff.Value)
                            : (DateTime?)null;
                        double? minutesToOff = offUtc.HasValue ? (offUtc.Value - nowUtc).TotalMinutes : null;
                        if (minutesToOff.HasValue && minutesToOff.Value < -1)
                        {
                            // Race is already off/in-play; not a pre-off book.
                            continue;
                        }

                        short? window = null;
                        if (!includeAllUpcoming && windowMinutes is { Count: > 0 })
                        {
                            if (!minutesToOff.HasValue)
                            {
                                continue;
                            }
                            int? matchedWindow = null;
                            double bestDistance = double.MaxValue;
                            foreach (int candidate in windowMinutes)
                            {
                                double distance = Math.Abs(minutesToOff.Value - candidate);
                                if (distance <= toleranceMinutes && distance < bestDistance)
                                {
                                    bestDistance = distance;
                                    matchedWindow = candidate;
                                }
                            }
                            if (!matchedWindow.HasValue)
                            {
                                continue;
                            }
                            window = (short)matchedWindow.Value;
                            if (marketRepository.HasMarketBookSnapshotNear(
                                marketId, raceDate, scheduledOff, raceTitle: effectiveTitle,
                                nowUtc, Math.Max(1, toleranceMinutes)))
                            {
                                continue;
                            }
                        }
                        else if (minutesToOff.HasValue)
                        {
                            window = (short)Math.Round(minutesToOff.Value);
                        }

                        decimal? totalMatched = BetfairBookExtraction.ParseAmount(totalMatchedText);
                        decimal? projectedSp = ParsePrice(projectedSpText);
                        var backBookPercentage = ParsePercentage(header.GetValueOrDefault("backBookText", string.Empty));
                        var layBookPercentage = ParsePercentage(header.GetValueOrDefault("layBookText", string.Empty));
                        int? raceId = marketRepository.TryResolveRaceId(raceDate, effectiveVenue, scheduledOff, effectiveTitle);

                        var rows = driver.FindElements(By.CssSelector(".runner-line"));
                        var snapshots = new List<MarketBookSnapshot>();
                        var js = (IJavaScriptExecutor)driver;
                        foreach (var row in rows)
                        {
                            try
                            {
                                var elementData = js.ExecuteScript(BetfairBookExtraction.RunnerScript, row) as IDictionary<string, object>;
                                if (elementData is null)
                                {
                                    continue;
                                }
                                string Get(string key) => elementData.TryGetValue(key, out var value)
                                    ? value?.ToString() ?? string.Empty
                                    : string.Empty;

                                string horseName = Get("horse").Trim();
                                if (string.IsNullOrWhiteSpace(horseName) &&
                                    string.IsNullOrWhiteSpace(Get("selectionId")))
                                {
                                    continue;
                                }
                                string selectionId = Get("selectionId").Trim();
                                string normalizedHorse = RunnerMatcher.NormalizeHorseName(horseName);
                                if (string.IsNullOrWhiteSpace(normalizedHorse))
                                {
                                    normalizedHorse = horseName.ToLowerInvariant();
                                }

                                var flow = new RunnerFlow
                                {
                                    MarketId = marketId,
                                    SelectionId = string.IsNullOrWhiteSpace(selectionId) ? null : selectionId,
                                    ClothNumber = TryParseByte(Get("cloth")),
                                    Draw = TryParseByte(Get("draw")),
                                    HorseName = string.IsNullOrWhiteSpace(horseName) ? null : horseName,
                                    JockeyName = string.IsNullOrWhiteSpace(Get("jockey")) ? null : Get("jockey"),
                                    BackPrice1 = ParsePrice(Get("back1")),
                                    BackPrice2 = ParsePrice(Get("back2")),
                                    BackPrice3 = ParsePrice(Get("back3")),
                                    BackSize1 = BetfairBookExtraction.ParseAmount(Get("backSize1")),
                                    BackSize2 = BetfairBookExtraction.ParseAmount(Get("backSize2")),
                                    BackSize3 = BetfairBookExtraction.ParseAmount(Get("backSize3")),
                                    LayPrice1 = ParsePrice(Get("lay1")),
                                    LayPrice2 = ParsePrice(Get("lay2")),
                                    LayPrice3 = ParsePrice(Get("lay3")),
                                    LaySize1 = BetfairBookExtraction.ParseAmount(Get("laySize1")),
                                    LaySize2 = BetfairBookExtraction.ParseAmount(Get("laySize2")),
                                    LaySize3 = BetfairBookExtraction.ParseAmount(Get("laySize3")),
                                    TotalMatched = totalMatched,
                                    ProjectedSP = projectedSp,
                                    BackBookPercentage = backBookPercentage,
                                    LayBookPercentage = layBookPercentage,
                                    CapturedUtc = nowUtc
                                };
                                try
                                {
                                    racingRepository.InsertRunnerFlow(flow);
                                }
                                catch (Exception ex)
                                {
                                    summary.Warnings++;
                                    Log($"[betfair-book] RunnerFlow insert failed for {marketId}/{horseName}: {ex.Message}");
                                }

                                string ladderJson = JsonSerializer.Serialize(new
                                {
                                    back = new[]
                                    {
                                        new { price = flow.BackPrice1, size = flow.BackSize1 },
                                        new { price = flow.BackPrice2, size = flow.BackSize2 },
                                        new { price = flow.BackPrice3, size = flow.BackSize3 }
                                    },
                                    lay = new[]
                                    {
                                        new { price = flow.LayPrice1, size = flow.LaySize1 },
                                        new { price = flow.LayPrice2, size = flow.LaySize2 },
                                        new { price = flow.LayPrice3, size = flow.LaySize3 }
                                    }
                                });
                                var snapshot = new MarketBookSnapshot
                                {
                                    Source = "BetfairLive",
                                    MarketId = marketId,
                                    RaceId = raceId,
                                    UpcomingRaceId = upcoming?.UpcomingRaceId,
                                    FixtureDate = raceDate,
                                    CourseName = effectiveVenue,
                                    ScheduledOff = scheduledOff,
                                    RaceTitle = effectiveTitle,
                                    SelectionId = flow.SelectionId,
                                    HorseName = flow.HorseName,
                                    NormalizedHorseName = normalizedHorse,
                                    ClothNumber = flow.ClothNumber,
                                    CapturedUtc = nowUtc,
                                    ScheduledOffUtc = offUtc,
                                    MinutesToOff = minutesToOff,
                                    SnapshotWindowMinutes = window,
                                    BackPrice1 = flow.BackPrice1,
                                    BackPrice2 = flow.BackPrice2,
                                    BackPrice3 = flow.BackPrice3,
                                    BackSize1 = flow.BackSize1,
                                    BackSize2 = flow.BackSize2,
                                    BackSize3 = flow.BackSize3,
                                    LayPrice1 = flow.LayPrice1,
                                    LayPrice2 = flow.LayPrice2,
                                    LayPrice3 = flow.LayPrice3,
                                    LaySize1 = flow.LaySize1,
                                    LaySize2 = flow.LaySize2,
                                    LaySize3 = flow.LaySize3,
                                    LastTradedPrice = null,
                                    TradedVolume = null,
                                    MarketTotalMatched = totalMatched,
                                    ProjectedSP = projectedSp,
                                    BackBookPercentage = backBookPercentage,
                                    LayBookPercentage = layBookPercentage,
                                    PriceLadderJson = ladderJson,
                                    ContentHash = MarketDataRepository.ComputeHash(
                                        "BetfairLive",
                                        marketId,
                                        flow.SelectionId ?? normalizedHorse,
                                        nowUtc.ToString("O", CultureInfo.InvariantCulture),
                                        flow.BackPrice1,
                                        flow.LayPrice1)
                                };
                                snapshots.Add(snapshot);
                            }
                            catch (Exception ex)
                            {
                                summary.Warnings++;
                                Log($"[betfair-book] runner extraction failed in {marketId}: {ex.Message}");
                            }
                        }

                        if (snapshots.Count > 0)
                        {
                            int inserted = marketRepository.InsertMarketBookSnapshots(snapshots);
                            summary.MarketsCaptured++;
                            summary.RunnerSnapshots += snapshots.Count;
                            summary.MarketBookSnapshotsInserted += inserted;
                            Log($"[betfair-book] {marketId} {effectiveTitle} ({snapshots.Count} runners, window {window?.ToString() ?? "n/a"}m, matched {totalMatched?.ToString("0", CultureInfo.InvariantCulture) ?? "?"}).");
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        summary.Warnings++;
                        Log($"[betfair-book] market {marketId} failed: {ex.Message}");
                    }
                }

                return true;
            }, cancellationToken, skipWhenManualBetSlipActive: true).ConfigureAwait(false);

            Log($"[betfair-book] captured {summary.MarketsCaptured}/{summary.MarketsRead} markets, " +
                $"{summary.MarketBookSnapshotsInserted} snapshots, {summary.Warnings} warnings.");
            return summary;
        }

        private static Dictionary<string, string> ReadHeader(IWebDriver driver)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string json = ((IJavaScriptExecutor)driver)
                    .ExecuteScript(BetfairBookExtraction.HeaderScript)?.ToString() ?? "{}";
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            result[property.Name] = property.Value.GetString() ?? string.Empty;
                        }
                    }
                }
            }
            catch
            {
                // fall back to selector reads below
            }

            if (!result.ContainsKey("venueText") || string.IsNullOrWhiteSpace(result["venueText"]))
            {
                result["venueText"] = ReadText(driver, ".venue-name");
            }
            if (!result.ContainsKey("eventDateText") || string.IsNullOrWhiteSpace(result["eventDateText"]))
            {
                result["eventDateText"] = ReadText(driver, ".event-date");
            }
            if (!result.ContainsKey("raceDetailsText") || string.IsNullOrWhiteSpace(result["raceDetailsText"]))
            {
                result["raceDetailsText"] = ReadText(driver, ".market-name");
            }
            if (!result.ContainsKey("totalMatchedText") || string.IsNullOrWhiteSpace(result["totalMatchedText"]))
            {
                result["totalMatchedText"] = ReadText(driver, ".total-matched");
            }
            return result;
        }

        private static string ReadText(IWebDriver driver, string selector)
        {
            try
            {
                return driver.FindElement(By.CssSelector(selector)).Text.Trim();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static decimal? ParsePrice(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            var cleaned = text.Trim();
            if (cleaned.Contains('/'))
            {
                var parts = cleaned.Split('/');
                if (parts.Length == 2 &&
                    decimal.TryParse(parts[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var num) &&
                    decimal.TryParse(parts[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var den) &&
                    den != 0)
                {
                    return num / den + 1m;
                }
            }
            var match = Regex.Match(cleaned.Replace(",", string.Empty), @"\d+(?:\.\d+)?");
            return match.Success &&
                   decimal.TryParse(match.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) &&
                   value > 1m
                ? value
                : null;
        }

        private static decimal? ParsePercentage(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            var match = Regex.Match(text.Replace(",", string.Empty), @"\d+(?:\.\d+)?");
            return match.Success &&
                   decimal.TryParse(match.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
        }

        private static TimeSpan? TryParseTime(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            if (TimeSpan.TryParseExact(text.Trim(), new[] { @"h\:mm", @"hh\:mm", @"h\:mm\:ss", @"hh\:mm\:ss" }, CultureInfo.InvariantCulture, out var time))
            {
                return time;
            }
            var match = Regex.Match(text, @"(\d{1,2}):(\d{2})");
            if (match.Success &&
                int.TryParse(match.Groups[1].Value, out var hours) &&
                int.TryParse(match.Groups[2].Value, out var minutes) &&
                hours <= 23 && minutes <= 59)
            {
                return new TimeSpan(hours, minutes, 0);
            }
            return null;
        }

        private static (TimeSpan? Time, string? Venue, string? Country) ParseVenueDetails(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return (null, null, null);
            }
            string trimmed = text.Trim();
            var match = Regex.Match(trimmed, @"^(?<time>\d{1,2}:\d{2})\s+(?<venue>.*?)(?:\s+\((?<country>[A-Z]{2,})\))?$");
            if (match.Success)
            {
                return (
                    TimeSpan.TryParse(match.Groups["time"].Value, out var time) ? time : (TimeSpan?)null,
                    string.IsNullOrWhiteSpace(match.Groups["venue"].Value) ? null : match.Groups["venue"].Value.Trim(),
                    match.Groups["country"].Success ? match.Groups["country"].Value.Trim() : null);
            }
            return (null, trimmed, null);
        }

        private static DateTime? ParseEventDate(string text, DateTime today)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            string normalized = Regex.Replace(text.Trim(), @"(?<=\d)(st|nd|rd|th)\b", string.Empty, RegexOptions.IgnoreCase);
            var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // Find day + month tokens (e.g. "Sun 20 Dec").
            for (int i = 0; i < tokens.Length - 1; i++)
            {
                if (int.TryParse(tokens[i], out var day) && day is >= 1 and <= 31)
                {
                    string monthToken = tokens[i + 1].TrimEnd(',', '.');
                    if (DateTime.TryParseExact(
                        $"{day} {monthToken} {today.Year}",
                        new[] { "d MMM yyyy", "d MMMM yyyy" },
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var candidate))
                    {
                        if (candidate.Date < today.Date.AddDays(-7))
                        {
                            candidate = candidate.AddYears(1);
                        }
                        else if (candidate.Date > today.Date.AddDays(200))
                        {
                            candidate = candidate.AddYears(-1);
                        }
                        return candidate.Date;
                    }
                }
            }
            return DateTime.TryParse(normalized, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var fallback)
                ? fallback.Date
                : null;
        }

        private static DateTime? ParseEventDateFromTitle(string? title, DateTime today)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }
            var match = Regex.Match(title, @"(\d{1,2})\s+([A-Za-z]{3,9})");
            if (match.Success)
            {
                return ParseEventDate($"{match.Groups[1].Value} {match.Groups[2].Value}", today);
            }
            return null;
        }

        private static DateTime ToUkUtc(DateTime local)
        {
            TimeZoneInfo zone;
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
            }
            catch
            {
                zone = TimeZoneInfo.Local;
            }
            return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone);
        }

        private static string NormalizeTitle(string title)
        {
            string result = title.Trim();
            int bettingIndex = result.IndexOf(" Betting Odds", StringComparison.OrdinalIgnoreCase);
            if (bettingIndex >= 0)
            {
                result = result[..bettingIndex].Trim();
            }
            result = Regex.Replace(result, @"\s*[-|]\s*Betfair.*$", string.Empty, RegexOptions.IgnoreCase);
            return Regex.Replace(result, @"\s+", " ").Trim();
        }

        private static byte? TryParseByte(string text)
            => byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : (byte?)null;
    }
}
