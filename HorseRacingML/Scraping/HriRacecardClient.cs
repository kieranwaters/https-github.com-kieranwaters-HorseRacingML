using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// HTTP client for the public HRI racecard pages and IHRB ground reports.
    /// Requests are serialised and rate-limited because this is an unofficial
    /// public web feed rather than a licensed bulk-data contract.
    /// </summary>
    public sealed class HriRacecardClient : IDisposable
    {
        private readonly HttpClient _http;
        private readonly string _baseUrl;
        private readonly string _groundReportsUrl;
        private readonly int _requestDelayMs;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private DateTime _nextRequestUtc = DateTime.MinValue;

        public HriRacecardClient(IConfiguration configuration)
        {
            _baseUrl = (configuration.GetValue<string>("Hri:BaseUrl") ?? "https://www.hri.ie").TrimEnd('/');
            _groundReportsUrl = configuration.GetValue<string>("Hri:GroundReportsUrl")
                ?? "https://www.hri.ie/meeting-updates";
            _requestDelayMs = Math.Clamp(configuration.GetValue<int?>("Hri:RequestDelayMs") ?? 350, 0, 5000);
            int timeoutSeconds = Math.Clamp(configuration.GetValue<int?>("Hri:TimeoutSeconds") ?? 30, 5, 120);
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

        public async Task<string> GetMeetingLinksHtmlAsync(DateTime date, CancellationToken cancellationToken = default)
        {
            string fixtureDate = Uri.EscapeDataString(date.ToString("dd/MM/yyyy") + " 00:00:00");
            return await GetStringAsync(
                $"{_baseUrl}/Ajax/RaceMeetingByDate?FixtureDate={fixtureDate}",
                cancellationToken).ConfigureAwait(false);
        }

        public async Task<string> GetRacecardHtmlAsync(
            string meetingKey,
            string raceKey,
            CancellationToken cancellationToken = default)
        {
            string meeting = Uri.EscapeDataString(meetingKey);
            string race = Uri.EscapeDataString(raceKey);
            return await GetStringAsync(
                $"{_baseUrl}/racecards/details?meeting={meeting}&race={race}",
                cancellationToken).ConfigureAwait(false);
        }

        public async Task<string> GetGroundReportsHtmlAsync(CancellationToken cancellationToken = default)
        {
            return await GetStringAsync(_groundReportsUrl, cancellationToken).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<Models.HriRaceLink>> GetMeetingLinksAsync(
            DateTime date,
            CancellationToken cancellationToken = default)
        {
            string html = await GetMeetingLinksHtmlAsync(date, cancellationToken).ConfigureAwait(false);
            return HriRacecardParser.ParseMeetingLinks(html);
        }

        public async Task<Models.HriRacecardDetails> GetRacecardAsync(
            Models.HriRaceLink link,
            CancellationToken cancellationToken = default)
        {
            string html = await GetRacecardHtmlAsync(link.MeetingKey, link.RaceKey, cancellationToken).ConfigureAwait(false);
            var details = HriRacecardParser.ParseRacecard(html, link.MeetingKey, link.RaceKey);
            if (string.IsNullOrWhiteSpace(details.CourseName))
            {
                details.CourseName = link.CourseName;
            }
            if (!details.RaceTime.HasValue)
            {
                details.RaceTime = ParseLinkedTime(link.RaceTimeText);
            }
            if (string.IsNullOrWhiteSpace(details.RaceName))
            {
                details.RaceName = link.RaceTitle;
            }
            return details;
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
                string result = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                _nextRequestUtc = DateTime.UtcNow.AddMilliseconds(_requestDelayMs);
                return result;
            }
            finally
            {
                _gate.Release();
            }
        }

        private static TimeSpan? ParseLinkedTime(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            if (TimeSpan.TryParse(text.Trim(), out var time))
            {
                return time;
            }
            return null;
        }

        public void Dispose() => _http.Dispose();
    }
}
