using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Client for the public BHA racecard feed used by britishhorseracing.com.
    /// The website's Angular app supplies a public read-only bearer token in its
    /// JavaScript bundle; the client discovers it from the site when no
    /// Bha:ApiToken configuration value is supplied. Requests are serialised
    /// and rate-limited because this is an unofficial public web feed, not a
    /// licensed bulk-data contract.
    /// </summary>
    public sealed class BhaRacecardClient : IDisposable
    {
        private readonly HttpClient _http;
        private readonly Uri _baseUri;
        private readonly string _websiteUrl;
        private readonly string _fallbackAppJsUrl;
        private readonly string? _configuredToken;
        private readonly int _requestDelayMs;
        private readonly SemaphoreSlim _requestGate;
        private readonly SemaphoreSlim _scheduleGate = new(1, 1);
        private readonly SemaphoreSlim _tokenGate = new(1, 1);
        private DateTime _nextRequestSlotUtc = DateTime.MinValue;
        private DateTime _cooldownUntilUtc = DateTime.MinValue;
        private int _effectiveDelayMs;
        private string? _discoveredToken;

        public BhaRacecardClient(IConfiguration configuration)
        {
            string baseUrl = configuration.GetValue<string>("Bha:BaseUrl")
                ?? "https://api09.horseracing.software/bha/v1/";
            _baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
            _websiteUrl = configuration.GetValue<string>("Bha:WebsiteUrl")
                ?? "https://www.britishhorseracing.com/racing/fixtures/upcoming/";
            _fallbackAppJsUrl = configuration.GetValue<string>("Bha:AppJsUrl")
                ?? "https://www.britishhorseracing.com/wp-content/themes/bha/library/js/angular/app.js?ver=1.19";
            _configuredToken = configuration.GetValue<string>("Bha:ApiToken")?.Trim();
            _requestDelayMs = Math.Clamp(
                configuration.GetValue<int?>("Bha:RequestDelayMs") ?? 250,
                0,
                10_000);
            _effectiveDelayMs = _requestDelayMs;
            int maxConcurrency = Math.Clamp(
                configuration.GetValue<int?>("Bha:MaxConcurrency") ?? 2,
                1,
                8);
            _requestGate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
            int timeoutSeconds = Math.Clamp(
                configuration.GetValue<int?>("Bha:TimeoutSeconds") ?? 30,
                5,
                120);

            _http = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(timeoutSeconds)
            };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                "(KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36");
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "Accept",
                "application/json, text/plain, */*");
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "Origin",
                "https://www.britishhorseracing.com");
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "Referer",
                "https://www.britishhorseracing.com/");
        }

        public async Task<IReadOnlyList<BhaFixtureInfo>> GetFixturesAsync(
            DateTime fromDate,
            DateTime toDate,
            CancellationToken cancellationToken = default)
        {
            var results = new List<BhaFixtureInfo>();
            const int maxPages = 50;
            for (int page = 1; page <= maxPages; page++)
            {
                string path = $"fixtures?fromdate={fromDate:yyyy-MM-dd}&todate={toDate:yyyy-MM-dd}" +
                              $"&page={page}&per_page=100";
                var root = await GetJsonAsync(path, cancellationToken).ConfigureAwait(false);
                if (!root.HasValue)
                {
                    break;
                }

                var pageFixtures = BhaRacecardParser.ParseFixtures(root.Value);
                results.AddRange(pageFixtures);

                int lastPage = ReadLastPage(root.Value);
                if (page >= lastPage || pageFixtures.Count == 0)
                {
                    break;
                }
            }

            return results;
        }

        public async Task<BhaGoingInfo?> GetFixtureGoingAsync(
            int fixtureYear,
            int fixtureId,
            CancellationToken cancellationToken = default)
        {
            var root = await GetJsonAsync(
                $"fixtures/{fixtureYear}/{fixtureId}/going",
                cancellationToken).ConfigureAwait(false);
            return root.HasValue
                ? BhaRacecardParser.ParseGoing(root.Value, fixtureYear, fixtureId)
                : null;
        }

        public async Task<IReadOnlyList<BhaRaceInfo>> GetRacesAsync(
            int fixtureYear,
            int fixtureId,
            CancellationToken cancellationToken = default)
        {
            var root = await GetJsonAsync(
                $"fixtures/{fixtureYear}/{fixtureId}/races",
                cancellationToken).ConfigureAwait(false);
            return root.HasValue
                ? BhaRacecardParser.ParseRaces(root.Value)
                : Array.Empty<BhaRaceInfo>();
        }

        public async Task<IReadOnlyList<BhaEntryInfo>> GetEntriesAsync(
            int fixtureYear,
            int raceId,
            int divisionSequence,
            CancellationToken cancellationToken = default)
        {
            var root = await GetJsonAsync(
                $"races/{fixtureYear}/{raceId}/{divisionSequence}/entries",
                cancellationToken).ConfigureAwait(false);
            return root.HasValue
                ? BhaRacecardParser.ParseEntries(root.Value)
                : Array.Empty<BhaEntryInfo>();
        }

        public async Task<IReadOnlyList<BhaEntryInfo>> GetHistoricalResultsAsEntriesAsync(
            int fixtureYear,
            int raceId,
            int divisionSequence,
            CancellationToken cancellationToken = default)
        {
            var root = await GetJsonAsync(
                $"races/{fixtureYear}/{raceId}/{divisionSequence}/results",
                cancellationToken).ConfigureAwait(false);
            return root.HasValue
                ? BhaRacecardParser.ParseResultsAsEntries(root.Value)
                : Array.Empty<BhaEntryInfo>();
        }

        public async Task<IReadOnlyList<BhaNonRunnerRaceInfo>> GetNonRunnersAsync(
            int fixtureYear,
            int fixtureId,
            CancellationToken cancellationToken = default)
        {
            var root = await GetJsonAsync(
                $"fixtures/{fixtureYear}/{fixtureId}/nonrunners",
                cancellationToken).ConfigureAwait(false);
            return root.HasValue
                ? BhaRacecardParser.ParseNonRunners(root.Value)
                : Array.Empty<BhaNonRunnerRaceInfo>();
        }

        public async Task<IReadOnlyList<BhaStewardReportInfo>> GetStewardReportsAsync(
            DateTime date,
            CancellationToken cancellationToken = default)
        {
            var reports = new List<BhaStewardReportInfo>();
            for (int page = 1; page <= 20; page++)
            {
                var root = await GetJsonAsync(
                    $"stewards-room/reports?ondate={date:yyyy-MM-dd}&archive=1&page={page}",
                    cancellationToken).ConfigureAwait(false);
                if (!root.HasValue)
                {
                    break;
                }

                var batch = BhaStewardReportParser.Parse(root.Value);
                reports.AddRange(batch);

                int lastPage = 1;
                if (root.Value.TryGetProperty("last_page", out var lastPageValue) &&
                    lastPageValue.ValueKind == JsonValueKind.Number &&
                    lastPageValue.TryGetInt32(out int parsedLastPage))
                {
                    lastPage = Math.Max(page, parsedLastPage);
                }

                if (page >= lastPage || batch.Count == 0)
                {
                    break;
                }
            }

            return reports;
        }

        private async Task<JsonElement?> GetJsonAsync(
            string path,
            CancellationToken cancellationToken)
        {
            await _requestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string token = await ResolveAccessTokenAsync(
                        forceRefresh: attempt > 0,
                        cancellationToken).ConfigureAwait(false);
                    await WaitForRequestSlotAsync(cancellationToken).ConfigureAwait(false);
                    Uri requestUri = new(_baseUri, path);
                    using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    request.Headers.Accept.ParseAdd("application/json");

                    HttpResponseMessage response;
                    try
                    {
                        response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                    }
                    catch (HttpRequestException) when (attempt < 2)
                    {
                        await DelayBeforeRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested && attempt < 2)
                    {
                        await DelayBeforeRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    using (response)
                    {
                        if ((response.StatusCode == HttpStatusCode.Unauthorized ||
                             response.StatusCode == HttpStatusCode.Forbidden ||
                             (int)response.StatusCode == 418) &&
                            string.IsNullOrWhiteSpace(_configuredToken) &&
                            attempt < 4)
                        {
                            InvalidateToken();
                            await DelayBeforeRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        if (response.StatusCode == HttpStatusCode.TooManyRequests)
                        {
                            if (attempt >= 4)
                            {
                                response.EnsureSuccessStatusCode();
                            }

                            TimeSpan wait = ReadRetryAfter(response)
                                ?? TimeSpan.FromSeconds(5 * (attempt + 1));
                            await RegisterRateLimitAsync(wait, cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        if ((int)response.StatusCode >= 500 && attempt < 4)
                        {
                            await DelayBeforeRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                            continue;
                        }

                        if (response.StatusCode == HttpStatusCode.NotFound ||
                            response.StatusCode == HttpStatusCode.UnprocessableEntity)
                        {
                            return null;
                        }

                        response.EnsureSuccessStatusCode();
                        await using var stream = await response.Content
                            .ReadAsStreamAsync(cancellationToken)
                            .ConfigureAwait(false);
                        using var document = await JsonDocument
                            .ParseAsync(stream, cancellationToken: cancellationToken)
                            .ConfigureAwait(false);
                        return document.RootElement.Clone();
                    }
                }

                return null;
            }
            finally
            {
                _requestGate.Release();
            }
        }

        private async Task WaitForRequestSlotAsync(CancellationToken cancellationToken)
        {
            DateTime scheduledSlot;
            await _scheduleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                DateTime now = DateTime.UtcNow;
                DateTime floor = _cooldownUntilUtc > now ? _cooldownUntilUtc : now;
                scheduledSlot = _nextRequestSlotUtc > floor ? _nextRequestSlotUtc : floor;
                _nextRequestSlotUtc = scheduledSlot.AddMilliseconds(Math.Max(0, _effectiveDelayMs));
            }
            finally
            {
                _scheduleGate.Release();
            }

            TimeSpan wait = scheduledSlot - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            }
        }

        private async Task RegisterRateLimitAsync(TimeSpan wait, CancellationToken cancellationToken)
        {
            TimeSpan effectiveWait = wait > TimeSpan.Zero ? wait : TimeSpan.FromSeconds(5);
            await _scheduleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                DateTime until = DateTime.UtcNow.Add(effectiveWait);
                if (until > _cooldownUntilUtc)
                {
                    _cooldownUntilUtc = until;
                }

                _effectiveDelayMs = Math.Min(
                    2000,
                    Math.Max(100, _effectiveDelayMs * 2));
            }
            finally
            {
                _scheduleGate.Release();
            }
        }

        private static TimeSpan? ReadRetryAfter(HttpResponseMessage response)
        {
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter?.Delta is { } delta)
            {
                return delta;
            }

            if (retryAfter?.Date is { } date)
            {
                var wait = date - DateTimeOffset.UtcNow;
                return wait > TimeSpan.Zero ? wait : null;
            }

            return null;
        }

        private async Task<string> ResolveAccessTokenAsync(
            bool forceRefresh,
            CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(_configuredToken))
            {
                return _configuredToken!;
            }

            if (!forceRefresh && !string.IsNullOrWhiteSpace(_discoveredToken))
            {
                return _discoveredToken!;
            }

            await _tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!forceRefresh && !string.IsNullOrWhiteSpace(_discoveredToken))
                {
                    return _discoveredToken!;
                }

                _discoveredToken = null;
                string? appJsUrl = null;
                string? pageHtml = await TryGetStringAsync(_websiteUrl, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(pageHtml))
                {
                    appJsUrl = BhaRacecardParser.ExtractAppJsUrlFromPage(pageHtml, _websiteUrl);
                }

                appJsUrl ??= _fallbackAppJsUrl;
                string? appJs = await TryGetStringAsync(appJsUrl, cancellationToken).ConfigureAwait(false);
                string? token = BhaRacecardParser.ExtractBearerTokenFromAppJs(appJs);
                if (string.IsNullOrWhiteSpace(token))
                {
                    throw new InvalidOperationException(
                        "Could not discover the public BHA API token from the website. " +
                        "Set Bha:ApiToken (or the Bha__ApiToken environment variable) explicitly.");
                }

                _discoveredToken = token;
                return token;
            }
            finally
            {
                _tokenGate.Release();
            }
        }

        private void InvalidateToken()
        {
            if (string.IsNullOrWhiteSpace(_configuredToken))
            {
                _discoveredToken = null;
            }
        }

        private async Task<string?> TryGetStringAsync(
            string url,
            CancellationToken cancellationToken)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
                request.Headers.Accept.ParseAdd("text/html,application/javascript,*/*;q=0.8");
                using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                return null;
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }

        private static async Task DelayBeforeRetryAsync(
            int attempt,
            CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(600 * (attempt + 1)), cancellationToken)
                .ConfigureAwait(false);
        }

        private static int ReadLastPage(JsonElement root)
        {
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in root.EnumerateObject())
                {
                    if (string.Equals(property.Name, "last_page", StringComparison.OrdinalIgnoreCase))
                    {
                        if (property.Value.ValueKind == JsonValueKind.Number &&
                            property.Value.TryGetInt32(out int number) &&
                            number > 0)
                        {
                            return number;
                        }

                        if (property.Value.ValueKind == JsonValueKind.String &&
                            int.TryParse(
                                property.Value.GetString(),
                                NumberStyles.Integer,
                                CultureInfo.InvariantCulture,
                                out number) &&
                            number > 0)
                        {
                            return number;
                        }
                    }
                }
            }

            return 1;
        }

        public void Dispose()
        {
            _http.Dispose();
            _requestGate.Dispose();
            _scheduleGate.Dispose();
            _tokenGate.Dispose();
        }
    }
}
