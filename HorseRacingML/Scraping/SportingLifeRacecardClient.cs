using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Reads Sporting Life racecards (server-rendered __NEXT_DATA__ JSON) which
    /// include the multi-bookmaker odds panel, Timeform star/1-2-3 ratings,
    /// headgear/medication, official ratings and non-runners. Used only as a
    /// public, rate-limited data source; keep request volume conservative.
    /// </summary>
    public sealed class SportingLifeRacecardClient : IDisposable
    {
        private const string BaseUrl = "https://www.sportinglife.com";
        private static readonly Regex NextDataRegex = new(
            "<script id=\"__NEXT_DATA__\"[^>]*>(.*?)</script>",
            RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex NonAlphanumeric = new(@"[^a-z0-9]+", RegexOptions.Compiled);

        private readonly HttpClient _http;
        private readonly int _requestDelayMs;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private DateTime _nextRequestUtc = DateTime.MinValue;

        public SportingLifeRacecardClient(IConfiguration configuration)
        {
            _requestDelayMs = Math.Clamp(configuration.GetValue<int?>("OddsPanel:RequestDelayMs") ?? 300, 0, 5000);
            int timeoutSeconds = Math.Clamp(configuration.GetValue<int?>("OddsPanel:TimeoutSeconds") ?? 30, 5, 120);
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                MaxConnectionsPerServer = 4
            };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36");
            _http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/json,*/*;q=0.8");
        }

        public async Task<IReadOnlyList<SportingLifeRaceInfo>> GetRaceIndexAsync(
            CancellationToken cancellationToken = default)
        {
            string html = await GetStringAsync($"{BaseUrl}/racing/racecards", cancellationToken).ConfigureAwait(false);
            return ParseRaceIndex(html);
        }

        public async Task<SportingLifeRacecard?> GetRacecardAsync(
            SportingLifeRaceInfo info,
            CancellationToken cancellationToken = default)
        {
            string courseSlug = NonAlphanumeric.Replace(info.CourseName.ToLowerInvariant(), "-").Trim('-');
            string url = $"{BaseUrl}/racing/racecards/{info.RaceDate:yyyy-MM-dd}/{courseSlug}/racecard/{info.RaceId}/race";
            string html = await GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            return ParseRacecard(html, info);
        }

        private async Task<string> GetStringAsync(string url, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_nextRequestUtc > DateTime.UtcNow)
                {
                    await Task.Delay(_nextRequestUtc - DateTime.UtcNow, cancellationToken).ConfigureAwait(false);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                string html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _nextRequestUtc = DateTime.UtcNow.AddMilliseconds(_requestDelayMs);
                return html;
            }
            finally
            {
                _gate.Release();
            }
        }

        internal static IReadOnlyList<SportingLifeRaceInfo> ParseRaceIndex(string html)
        {
            var results = new List<SportingLifeRaceInfo>();
            using var document = ParseNextData(html);
            if (document is null)
            {
                return results;
            }

            var root = document.RootElement;
            if (!TryGetProperty(root, "props", out var props) ||
                !TryGetProperty(props, "pageProps", out var pageProps) ||
                !TryGetProperty(pageProps, "meetings", out var meetings) ||
                meetings.ValueKind != JsonValueKind.Array)
            {
                return results;
            }

            foreach (var meeting in meetings.EnumerateArray())
            {
                if (!TryGetProperty(meeting, "meeting_summary", out var meetingSummary) ||
                    !TryGetProperty(meetingSummary, "course", out var course))
                {
                    continue;
                }
                string? meetingDateText = GetString(meetingSummary, "date");
                if (!TryParseDate(meetingDateText, out var meetingDate))
                {
                    continue;
                }
                string courseName = GetString(course, "name") ?? string.Empty;
                string? country = null;
                if (TryGetProperty(course, "country", out var countryElement))
                {
                    country = GetString(countryElement, "short_name");
                }

                if (!TryGetProperty(meeting, "races", out var races) || races.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (var race in races.EnumerateArray())
                {
                    int? raceId = GetInt(race, "race_summary_reference", "id") ?? GetInt(race, "id");
                    if (!raceId.HasValue)
                    {
                        continue;
                    }
                    string? dateText = GetString(race, "date") ?? meetingDateText;
                    DateTime raceDate = TryParseDate(dateText, out var parsedDate) ? parsedDate : meetingDate;
                    results.Add(new SportingLifeRaceInfo
                    {
                        RaceId = raceId.Value,
                        CourseName = GetString(race, "course_name") ?? courseName,
                        CountryShortName = country,
                        RaceDate = raceDate,
                        RaceTime = ParseTime(GetString(race, "time")),
                        RaceName = GetString(race, "name"),
                        RaceStage = GetString(race, "race_stage"),
                        Going = GetString(race, "going"),
                        RaceClass = GetString(race, "race_class"),
                        Age = GetString(race, "age"),
                        Distance = GetString(race, "distance"),
                        RideCount = GetInt(race, "ride_count")
                    });
                }
            }

            return results;
        }

        internal static SportingLifeRacecard? ParseRacecard(string html, SportingLifeRaceInfo info)
        {
            using var document = ParseNextData(html);
            if (document is null)
            {
                return null;
            }
            var root = document.RootElement;
            if (!TryGetProperty(root, "props", out var props) ||
                !TryGetProperty(props, "pageProps", out var pageProps) ||
                !TryGetProperty(pageProps, "race", out var race) ||
                race.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            if (!TryGetProperty(race, "race_summary", out var summary))
            {
                return null;
            }

            var card = new SportingLifeRacecard
            {
                RaceId = GetInt(summary, "race_summary_reference", "id") ?? info.RaceId,
                CourseName = GetString(summary, "course_name") ?? info.CourseName,
                RaceDate = TryParseDate(GetString(summary, "date"), out var date) ? date : info.RaceDate,
                RaceTime = ParseTime(GetString(summary, "time")) ?? info.RaceTime,
                RaceName = GetString(summary, "name") ?? info.RaceName,
                RaceStage = GetString(summary, "race_stage"),
                Going = GetString(summary, "going"),
                RaceClass = GetString(summary, "race_class"),
                Age = GetString(summary, "age"),
                Distance = GetString(summary, "distance")
            };

            if (TryGetProperty(race, "rides", out var rides) && rides.ValueKind == JsonValueKind.Array)
            {
                foreach (var ride in rides.EnumerateArray())
                {
                    string? horseName = GetString(ride, "horse", "name");
                    if (string.IsNullOrWhiteSpace(horseName))
                    {
                        continue;
                    }

                    var parsedRide = new SportingLifeRide
                    {
                        ClothNumber = GetInt(ride, "cloth_number"),
                        RideStatus = GetString(ride, "ride_status"),
                        HorseName = horseName!.Trim(),
                        Age = GetInt(ride, "horse", "age"),
                        Sex = GetString(ride, "horse", "sex", "type"),
                        OfficialRating = GetInt(ride, "official_rating"),
                        TrainerName = GetString(ride, "trainer", "name"),
                        JockeyName = GetString(ride, "jockey", "name"),
                        WeightText = GetString(ride, "handicap"),
                        TimeformStars = GetInt(ride, "timeform_stars"),
                        TimeformRating123 = GetInt(ride, "rating123")
                    };
                    parsedRide.Headgear = ReadNameArray(ride, "headgear");
                    parsedRide.Medication = ReadNameArray(ride, "medication");
                    if (TryGetProperty(ride, "bookmakerOdds", out var oddsArray) && oddsArray.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var odd in oddsArray.EnumerateArray())
                        {
                            string? bookmaker = GetString(odd, "bookmakerName");
                            decimal? decimalOdds = GetDecimal(odd, "decimalOdds");
                            if (string.IsNullOrWhiteSpace(bookmaker) || !decimalOdds.HasValue || decimalOdds.Value <= 1m)
                            {
                                continue;
                            }
                            string? outcome = GetString(odd, "outcome");
                            string? marketName = GetString(odd, "marketName");
                            // Keep the win market only; each-way place quotes are
                            // not comparable to the exchange win price.
                            if (!string.IsNullOrWhiteSpace(outcome) &&
                                !outcome.Contains("Win", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }
                            parsedRide.BookmakerOdds.Add(new SportingLifeBookmakerOdd
                            {
                                BookmakerName = bookmaker!.Trim(),
                                DecimalOdds = decimalOdds.Value,
                                FractionalOdds = GetString(odd, "fractionalOdds"),
                                BestOdds = GetBool(odd, "bestOdds"),
                                MarketName = marketName,
                                Outcome = outcome
                            });
                        }
                    }
                    card.Rides.Add(parsedRide);
                }
            }

            return card;
        }

        private static JsonDocument? ParseNextData(string html)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }
            var match = NextDataRegex.Match(html);
            if (!match.Success)
            {
                return null;
            }
            try
            {
                return JsonDocument.Parse(match.Groups[1].Value);
            }
            catch
            {
                return null;
            }
        }

        private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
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

        private static string? GetString(JsonElement element, params string[] path)
        {
            var current = element;
            foreach (var segment in path)
            {
                if (!TryGetProperty(current, segment, out current))
                {
                    return null;
                }
            }
            return current.ValueKind switch
            {
                JsonValueKind.String => current.GetString(),
                JsonValueKind.Number => current.GetRawText(),
                _ => null
            };
        }

        private static int? GetInt(JsonElement element, params string[] path)
        {
            string? text = GetString(element, path);
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;
        }

        private static decimal? GetDecimal(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                return null;
            }
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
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

        private static bool GetBool(JsonElement element, string name)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                return false;
            }
            return value.ValueKind == JsonValueKind.True ||
                   (value.ValueKind == JsonValueKind.String &&
                    bool.TryParse(value.GetString(), out var parsed) && parsed);
        }

        private static string? ReadNameArray(JsonElement element, string propertyName)
        {
            if (!TryGetProperty(element, propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            var names = new List<string>();
            foreach (var item in array.EnumerateArray())
            {
                string? name = item.ValueKind == JsonValueKind.String
                    ? item.GetString()
                    : GetString(item, "name") ?? GetString(item, "description");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name!.Trim());
                }
            }
            return names.Count == 0 ? null : string.Join(", ", names);
        }

        private static bool TryParseDate(string? text, out DateTime date)
        {
            if (!string.IsNullOrWhiteSpace(text) &&
                DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            {
                return true;
            }
            date = default;
            return false;
        }

        private static TimeSpan? ParseTime(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text) &&
                TimeSpan.TryParseExact(text.Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out var time))
            {
                return time;
            }
            if (!string.IsNullOrWhiteSpace(text) &&
                TimeSpan.TryParse(text.Trim(), CultureInfo.InvariantCulture, out time))
            {
                return time;
            }
            return null;
        }

        public void Dispose() => _http.Dispose();
    }
}
