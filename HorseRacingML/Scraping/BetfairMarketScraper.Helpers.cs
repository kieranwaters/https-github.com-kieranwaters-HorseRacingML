using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Services;
using OpenQA.Selenium;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Tensorflow.Keras.Engine;

namespace HorseRacingML.Scraping
{
    public partial class BetfairMarketScraper
    {
        private static readonly Regex DistanceComponentRegex = new("(?<value>[0-9]+(?:\\.[0-9]+)?)\\s*(?<unit>[mfy])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex ClassRegex = new("class\\s*(?<value>[0-9])", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex AgeRestrictionRegex = new("(?<value>[0-9]{1,2}\\s*(?:yo\\+?|yo|yrs?\\+?|years?\\+?))", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MarketTitleExchangeSuffixRegex = new(@"\s*(?:[»|,-]\s*)?BetfairT?\s*Exchange.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MarketTitleSiteSuffixRegex = new(@"\s*(?:[-–—]|\|)\s*Betfair.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly string[] RaceTypeKeywords =
        {
            "handicap",
            "maiden",
            "novice",
            "stakes",
            "selling",
            "claiming",
            "listed",
            "group",
            "g1",
            "g2",
            "g3",
            "nursery",
            "hurdle",
            "chase",
            "bumper",
            "nh flat",
            "condition",
            "fillies",
            "mares",
            "apprentice",
            "amateur"
        };
        private static string NormalizeMarketTitle(string? rawTitle)
        {
            if (string.IsNullOrWhiteSpace(rawTitle))
            {
                return string.Empty;
            }

            var normalized = rawTitle.Replace('\u00A0', ' ').Trim();

            var bettingIndex = normalized.IndexOf(" Betting Odds", StringComparison.OrdinalIgnoreCase);
            if (bettingIndex >= 0)
            {
                normalized = normalized.Substring(0, bettingIndex).Trim();
            }

            normalized = MarketTitleExchangeSuffixRegex.Replace(normalized, string.Empty);
            normalized = MarketTitleSiteSuffixRegex.Replace(normalized, string.Empty);

            while (normalized.Contains("  "))
            {
                normalized = normalized.Replace("  ", " ");
            }

            return normalized.Trim();
        }
        private static string ResolveAiWeightPath()
        {
            static IEnumerable<string> EnumerateCandidates()
            {
                static IEnumerable<string> ExpandDirectory(string? directory)
                {
                    if (string.IsNullOrWhiteSpace(directory))
                    {
                        yield break;
                    }

                    yield return Path.Combine(directory, "weights", "aiweights.json");
                    yield return Path.Combine(directory, "aiweights.json");
                }

                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var path in ExpandDirectory(AppContext.BaseDirectory))
                {
                    if (seen.Add(path))
                    {
                        yield return path;
                    }
                }

                foreach (var path in ExpandDirectory(Directory.GetCurrentDirectory()))
                {
                    if (seen.Add(path))
                    {
                        yield return path;
                    }
                }

                var current = AppContext.BaseDirectory;
                for (var i = 0; i < 5 && !string.IsNullOrEmpty(current); i++)
                {
                    current = Path.GetDirectoryName(current?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.IsNullOrEmpty(current))
                    {
                        break;
                    }

                    foreach (var path in ExpandDirectory(current))
                    {
                        if (seen.Add(path))
                        {
                            yield return path;
                        }
                    }
                }
            }

            foreach (var candidate in EnumerateCandidates())
            {
                if (File.Exists(candidate))
                {
                    Console.WriteLine($"\tUsing AI weight file at {candidate}");
                    return candidate;
                }
            }

            var fallback = Path.Combine(AppContext.BaseDirectory, "weights", "aiweights.json");
            Console.Error.WriteLine($"\tAI weight file not found; expected locations include {fallback}");
            return fallback;
        }

        internal static ParsedRaceMetadata ParseRaceMetadata(RaceDayReport race)
        {
            var tokens = EnumerateDetailTokens(race.RaceDetails)
                .Concat(EnumerateDetailTokens(race.RaceTitle))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            string? distanceToken = tokens.FirstOrDefault(HasDistanceToken);
            if (distanceToken == null && !string.IsNullOrWhiteSpace(race.RaceDetails))
            {
                distanceToken = race.RaceDetails;
            }

            var distanceYards = ParseDistanceToYards(distanceToken);

            byte? classValue = null;
            foreach (var token in tokens)
            {
                var match = ClassRegex.Match(token);
                if (match.Success && byte.TryParse(match.Groups["value"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    classValue = parsed;
                    break;
                }
            }

            string? going = tokens.FirstOrDefault(IsGoingToken);

            string? ageRestriction = null;
            foreach (var token in tokens)
            {
                var match = AgeRestrictionRegex.Match(token);
                if (match.Success)
                {
                    ageRestriction = FeatureText.NormalizeAgeRestriction(match.Groups["value"].Value);
                    break;
                }
            }

            var raceType = TryDetectRaceType(tokens, race.RaceTitle);
            var surface = DetermineSurface(going, tokens);

            return new ParsedRaceMetadata(
                string.IsNullOrWhiteSpace(distanceToken) ? null : distanceToken.Trim(),
                distanceYards,
                classValue,
                string.IsNullOrWhiteSpace(ageRestriction) ? null : ageRestriction,
                string.IsNullOrWhiteSpace(going) ? null : going.Trim(),
                surface,
                raceType);
        }

        private static IEnumerable<string> EnumerateDetailTokens(string? source)
        {
            if (string.IsNullOrWhiteSpace(source))
            {
                yield break;
            }

            var normalized = source.Replace('\u00A0', ' ').Trim();
            if (!string.IsNullOrEmpty(normalized))
            {
                yield return normalized;
            }

            var separators = new[] { '|', '/', '\\', ',', ';', '–', '—', '·' };
            foreach (var segment in normalized.Split(separators, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = segment.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    yield return trimmed;
                }

                foreach (var token in trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var inner = token.Trim();
                    if (!string.IsNullOrEmpty(inner))
                    {
                        yield return inner;
                    }
                }
            }
        }

        private static bool HasDistanceToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            return DistanceComponentRegex.IsMatch(token);
        }

        private static int ParseDistanceToYards(string? token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return 0;
            }

            var text = token.ToLowerInvariant();
            var total = 0;
            foreach (Match match in DistanceComponentRegex.Matches(text))
            {
                if (!double.TryParse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                {
                    continue;
                }

                var unit = match.Groups["unit"].Value;
                switch (unit)
                {
                    case "m":
                        total += (int)Math.Round(value * 1760);
                        break;
                    case "f":
                        total += (int)Math.Round(value * 220);
                        break;
                    case "y":
                        total += (int)Math.Round(value);
                        break;
                }
            }

            return total;
        }

        private static string? TryDetectRaceType(IEnumerable<string> tokens, string? title)
        {
            foreach (var token in tokens)
            {
                var normalized = token.Trim().ToLowerInvariant();
                foreach (var keyword in RaceTypeKeywords)
                {
                    if (normalized.Contains(keyword))
                    {
                        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(keyword);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(title))
            {
                var normalized = title.ToLowerInvariant();
                foreach (var keyword in RaceTypeKeywords)
                {
                    if (normalized.Contains(keyword))
                    {
                        return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(keyword);
                    }
                }
            }

            return null;
        }

        private static bool IsGoingToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return false;
            }

            var normalized = token.ToLowerInvariant();
            if (normalized.Contains("going"))
            {
                return true;
            }

            var keywords = new[] { "heavy", "soft", "yielding", "good", "firm", "standard", "slow", "fast" };
            return keywords.Any(k => Regex.IsMatch(normalized, $"\\b{k}\\b"));
        }

        private static string? DetermineSurface(string? going, IEnumerable<string> tokens)
        {
            static bool ContainsAwIndicator(string value)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return false;
                }

                var normalized = value.ToLowerInvariant();
                return normalized.Contains("all weather")
                    || normalized.Contains("all-weather")
                    || normalized.Contains("a/w")
                    || normalized.Equals("aw", StringComparison.OrdinalIgnoreCase)
                    || normalized.Contains("polytrack")
                    || normalized.Contains("tapeta")
                    || normalized.Contains("fibresand");
            }

            if (!string.IsNullOrEmpty(going) && going.IndexOf("standard", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return "All Weather";
            }

            if (tokens.Any(ContainsAwIndicator))
            {
                return "All Weather";
            }

            return "Turf";
        }

        internal readonly record struct ParsedRaceMetadata(
            string? DistanceText,
            int DistanceYards,
            byte? Class,
            string? AgeRestriction,
            string? Going,
            string? Surface,
            string? RaceType);

        private static readonly Regex BracketedNameContentRegex =
            new Regex(@"\s*[\(\[][^\)\]]*[\)\]]\s*", RegexOptions.Compiled);

        private static string NormalizeName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var withoutBracketed = BracketedNameContentRegex.Replace(value, " ");
            var normalized = Regex.Replace(withoutBracketed.Trim().ToLowerInvariant(), "[^a-z0-9]+", " ");
            normalized = Regex.Replace(normalized, "\\s+", " ").Trim();
            return normalized;
        }

        private static IReadOnlyList<IWebElement> FindBetSlipStakeInputs(IWebDriver driver)
        {
            var selectors = new[]
            {
                "input.betslip-size-input",
                "input[data-testid='betslip-stake-input']",
                "input[data-testid='bet-slip-input']",
                "input[data-testid='size-input']",
                "div.betslip-selection input[type='text']"
            };

            foreach (var selector in selectors)
            {
                try
                {
                    var found = driver
                        .FindElements(By.CssSelector(selector))
                        .Where(e => e.Displayed)
                        .ToList();

                    if (found.Count > 0)
                    {
                        return found;
                    }
                }
                catch (NoSuchElementException)
                {
                }
            }

            return Array.Empty<IWebElement>();
        }

        private static void SetStakeInputValue(IJavaScriptExecutor js, IWebElement input, decimal stake)
        {
            var text = stake > 0m
                ? stake.ToString("0.##", CultureInfo.InvariantCulture)
                : "0";

            js.ExecuteScript(@"const el = arguments[0];
                const value = arguments[1];
                if (!el) { return; }
                el.focus();
                el.value = value;
                el.dispatchEvent(new Event('input', { bubbles: true }));
                el.dispatchEvent(new Event('change', { bubbles: true }));
            ", input, text);
        }

        private static bool TryClickBackAllViaScript(IJavaScriptExecutor js, IWebElement row)
        {
            try
            {
                var result = js.ExecuteScript(@"
            const runnerRow = arguments[0];
            if (!runnerRow) { return false; }

            const toLower = el => (el.textContent || '').trim().toLowerCase();
            const buttons = Array.from(runnerRow.querySelectorAll('button, [role=""button""], .bet-button'));

            for (const btn of buttons) {
                if (toLower(btn).includes('back all')) {
                    btn.scrollIntoView({ block: 'center' });
                    btn.click();
                    return true;
                }
            }

            const fallback = Array.from(runnerRow.querySelectorAll('*'))
                .find(el => toLower(el).includes('back all'));

            if (fallback) {
                fallback.scrollIntoView({ block: 'center' });
                fallback.click();
                return true;
            }

            return false;
        ", row);

                return result is bool success && success;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static IWebElement? TryFindElement(ISearchContext context, By by)
        {
            try
            {
                return context.FindElement(by);
            }
            catch (NoSuchElementException)
            {
                return null;
            }
            catch (StaleElementReferenceException)
            {
                return null;
            }
        }

        // Delegates to BettingMath: these were byte-identical copies that
        // could drift from the simulator's staking maths.
        private static decimal CalculateSequentialStake(decimal bankroll, decimal kellyFraction)
            => BettingMath.CalculateSequentialStake(bankroll, kellyFraction);

        private static decimal CalculateAiDecimalOdds(double aiProbability)
            => BettingMath.CalculateAiDecimalOdds(aiProbability);

        internal static bool NormalizeAiOdds(ICollection<RunnerFlow> flows)
        {
            if (flows is null || flows.Count == 0)
            {
                return false;
            }

            // Degenerate/near-uniform model output abstains rather than
            // fabricating a distribution from the market.
            var valid = flows
                .Where(f => f.AiOdds.HasValue &&
                            double.IsFinite(f.AiOdds.Value) &&
                            f.AiOdds.Value > 0 &&
                            f.AiOdds.Value <= 1)
                .ToList();
            var totalRunners = flows.Count;
            var missingCount = totalRunners - valid.Count;

            if (valid.Count == 0)
            {
                Console.WriteLine($"\tNormalizeAiOdds: no valid AI probabilities across {totalRunners} runner(s); skipping race.");
                return false;
            }

            if (missingCount > 0)
            {
                Console.WriteLine($"\tNormalizeAiOdds: {missingCount} runner(s) have no AI probability; refusing to renormalise a partial field.");
                return false;
            }

            const double degeneracyTolerance = 1e-8;
            const double minimumSpread = 0.01;
            double minValue = valid.Min(f => f.AiOdds!.Value);
            double maxValue = valid.Max(f => f.AiOdds!.Value);

            if (maxValue - minValue <= degeneracyTolerance)
            {
                Console.WriteLine("\t\tDetected degenerate AI probability distribution; raw outputs are identical across runners.");
                if (!TryApplyLegacyFallback(flows))
                {
                    Console.WriteLine("\t\tAbstaining: the trained model produced no usable ranking and no legacy model is available.");
                    return false;
                }

                valid = flows
                    .Where(f => f.AiOdds.HasValue &&
                                double.IsFinite(f.AiOdds.Value) &&
                                f.AiOdds.Value > 0 &&
                                f.AiOdds.Value <= 1)
                    .ToList();
                missingCount = flows.Count - valid.Count;
                if (valid.Count == 0 || missingCount > 0)
                {
                    Console.WriteLine("\t\tAbstaining: legacy fallback did not produce a complete field.");
                    return false;
                }
            }

            var sum = valid.Sum(f => f.AiOdds!.Value);
            Console.WriteLine($"\tNormalizeAiOdds: normalizing {valid.Count} runner(s) (missing={missingCount}, raw sum={sum.ToString("0.####", CultureInfo.InvariantCulture)}).");

            if (sum <= double.Epsilon || !double.IsFinite(sum))
            {
                Console.WriteLine("\t\tRaw probabilities summed to ~0; abstaining.");
                return false;
            }

            // Near-uniform detection must use normalized probabilities: raw
            // legacy sigmoid scale would otherwise reject confident vectors
            // that normalize sharply and accept flat vectors whose raw values
            // happened to be large.
            var normalized = new double[valid.Count];
            var normalizedMin = double.PositiveInfinity;
            var normalizedMax = double.NegativeInfinity;
            for (int i = 0; i < valid.Count; i++)
            {
                var value = Math.Max(valid[i].AiOdds!.Value / sum, 0);
                normalized[i] = value;
                if (value < normalizedMin) normalizedMin = value;
                if (value > normalizedMax) normalizedMax = value;
            }

            var normalizedSpread = normalizedMax - normalizedMin;
            if (normalizedSpread < minimumSpread)
            {
                Console.WriteLine($"\t\tNormalized AI probability spread {normalizedSpread:0.####} is too small to rank runners; abstaining rather than turning a near-uniform vector into longshot bets.");
                return false;
            }

            for (int i = 0; i < valid.Count; i++)
            {
                valid[i].AiOdds = normalized[i];
            }

            var normalizedSum = valid.Sum(f => f.AiOdds!.Value);
            Console.WriteLine($"\t\tNormalized probability sum: {normalizedSum.ToString("0.####", CultureInfo.InvariantCulture)}.");
            return true;
        }
        private static bool TryApplyLegacyFallback(ICollection<RunnerFlow> flows)
        {
            if (flows is null || flows.Count == 0)
            {
                return false;
            }

            const double tolerance = 1e-8;
            var legacyProbabilities = flows
                .Where(f => f.LegacyProbability.HasValue &&
                            double.IsFinite(f.LegacyProbability.Value) &&
                            f.LegacyProbability.Value > 0 &&
                            f.LegacyProbability.Value <= 1)
                .Select(f => f.LegacyProbability!.Value)
                .ToList();

            if (legacyProbabilities.Count == 0)
            {
                return false;
            }

            var minLegacy = legacyProbabilities.Min();
            var maxLegacy = legacyProbabilities.Max();
            if (maxLegacy - minLegacy <= tolerance)
            {
                return false;
            }

            foreach (var flow in flows)
            {
                if (flow.LegacyProbability.HasValue &&
                    double.IsFinite(flow.LegacyProbability.Value) &&
                    flow.LegacyProbability.Value > 0 &&
                    flow.LegacyProbability.Value <= 1)
                {
                    flow.AiOdds = flow.LegacyProbability.Value;
                }
                else
                {
                    flow.AiOdds = null;
                }
            }

            Console.WriteLine("\t\tApplied legacy probability fallback due to degenerate trained model outputs.");
            return true;
        }
        private static string ReadFirstNonEmptyText(IWebDriver driver, params string[] selectors)
        {
            if (driver == null || selectors == null || selectors.Length == 0)
            {
                return string.Empty;
            }

            foreach (var selector in selectors)
            {
                if (string.IsNullOrWhiteSpace(selector))
                {
                    continue;
                }

                var text = TextOrEmpty(driver, By.CssSelector(selector));
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text.Trim();
                }
            }

            return string.Empty;
        }

        private static string ExtractDocumentTitle(IWebDriver driver)
        {
            if (driver == null)
            {
                return string.Empty;
            }

            try
            {
                var documentTitle = driver.Title;
                if (string.IsNullOrWhiteSpace(documentTitle))
                {
                    return string.Empty;
                }

                var normalized = documentTitle.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault()?.Trim() ?? documentTitle.Trim();

                if (string.IsNullOrWhiteSpace(normalized))
                {
                    return string.Empty;
                }

                normalized = Regex.Replace(normalized, @"\s+-\s+betfair.*$", string.Empty, RegexOptions.IgnoreCase);
                return normalized.Trim();
            }
            catch
            {
                return string.Empty;
            }
        }
        private static decimal? ParsePercentage(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var cleaned = text.Trim();
            if (cleaned.EndsWith("%", StringComparison.Ordinal))
            {
                cleaned = cleaned[..^1];
            }

            cleaned = cleaned.Replace("%", string.Empty);

            return ParseDecimal(cleaned);
        }

        private static (TimeSpan? Time, string? Venue, string? Country) ParseVenueDetails(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return (null, null, null);
            }

            var trimmed = text.Trim();
            var match = Regex.Match(trimmed, @"^(?<time>\d{1,2}:\d{2})\s+(?<venue>.*?)(?:\s+\((?<country>[A-Z]{2,})\))?$");

            if (match.Success)
            {
                TimeSpan? parsedTime = null;
                if (TimeSpan.TryParse(match.Groups["time"].Value, out var ts))
                {
                    parsedTime = ts;
                }

                var venueName = match.Groups["venue"].Value.Trim();
                var country = match.Groups["country"].Success ? match.Groups["country"].Value.Trim() : null;

                return (parsedTime, string.IsNullOrWhiteSpace(venueName) ? null : venueName, country);
            }

            return (null, trimmed, null);
        }

        private static DateTime? ParseEventDate(string text, DateTime today)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var trimmed = text.Trim();
            var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string? dayToken = null;
            string? monthToken = null;
            string? yearToken = null;

            foreach (var token in tokens)
            {
                var clean = token.Trim();
                if (dayToken == null && int.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    dayToken = clean;
                    continue;
                }

                if (dayToken != null && monthToken == null)
                {
                    monthToken = clean.TrimEnd(',', '.');
                    continue;
                }

                if (dayToken != null && monthToken != null && yearToken == null && int.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    yearToken = clean;
                    break;
                }
            }

            if (dayToken != null && monthToken != null)
            {
                var hasExplicitYear = int.TryParse(yearToken, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedYear);
                var candidateYear = hasExplicitYear ? parsedYear : today.Year;
                var formats = new[] { "d MMM yyyy", "dd MMM yyyy", "d MMMM yyyy", "dd MMMM yyyy" };

                foreach (var format in formats)
                {
                    if (DateTime.TryParseExact($"{dayToken} {monthToken} {candidateYear}", format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var candidate))
                    {
                        candidate = candidate.Date;
                        if (!hasExplicitYear)
                        {
                            if (candidate < today.AddDays(-7))
                            {
                                candidate = candidate.AddYears(1);
                            }
                            else if (candidate > today.AddDays(200))
                            {
                                candidate = candidate.AddYears(-1);
                            }
                        }
                        return candidate;
                    }
                }
            }

            if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var fallback))
            {
                return fallback.Date;
            }

            return null;
        }

        private static string TextOrEmpty(IWebDriver d, By by)
        {
            try { return d.FindElement(by).Text.Trim(); }
            catch { return string.Empty; }
        }

        private static decimal? ParseDecimal(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // Single shared parser: fractions ("5/2" -> 3.5), Evens and plain
            // decimals. The previous local implementation matched the "5" in
            // "5/2" first, so its fractional branch was unreachable.
            var parsed = MarketOddsParser.Parse(text);
            if (parsed.HasValue)
            {
                return parsed;
            }

            // Betfair button text can carry surrounding labels, which
            // MarketOddsParser rejects as a whole token. Fall back to the
            // first plain decimal token -- but never for fractional text,
            // which the branch above has already had its chance to parse.
            if (text.Contains('/'))
            {
                return null;
            }

            var normalized = text.Replace('\u00a0', ' ').Replace(",", string.Empty).Trim();
            var priceMatch = Regex.Match(normalized, @"(?<![\d.])(\d+(?:\.\d+)?)(?![\d/])");
            return priceMatch.Success
                && decimal.TryParse(priceMatch.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var decimalOdds)
                ? decimalOdds
                : null;
        }

        private static byte? TryParseByte(string text)
        {
            return byte.TryParse(text, out var v) ? v : (byte?)null;
        }

        private static string? ExtractMarketId(string url)
        {
            // Betfair have changed their URL structure over time.  In some cases the
            // market id appears in a traditional "market/1.234" or "marketId="
            // format, but newer "plus" pages render it as "...-betting-123456".
            // Support both patterns so scraping works regardless of the style of URL
            // that is loaded.
            var m = Regex.Match(url,
                @"(?:/market/|marketId=)(?<id1>[0-9.]+)|(?:betting-)(?<id2>\d+)");

            if (m.Groups["id1"].Success)
            {
                return m.Groups["id1"].Value;
            }

            if (m.Groups["id2"].Success)
            {
                return m.Groups["id2"].Value;
            }

            return null;
        }
    }
}