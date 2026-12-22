using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Configuration;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Thin client for the free Open-Meteo APIs. The free tier is intended for
    /// non-commercial use and data is licensed CC BY 4.0, so the application
    /// includes attribution wherever the weather is displayed.
    ///
    /// Background backfills use the async methods. Synchronous wrappers remain
    /// for the synchronous trainer feature-engineering path and use
    /// <see cref="HttpClient.Send"/> rather than blocking on async HTTP tasks.
    /// </summary>
    public sealed class OpenMeteoWeatherClient : IDisposable
    {
        private const string DailyVariables =
            "precipitation_sum,rain_sum,temperature_2m_max,temperature_2m_min," +
            "wind_speed_10m_max,wind_gusts_10m_max,et0_fao_evapotranspiration," +
            "relative_humidity_2m_mean,dew_point_2m_mean,wind_direction_10m_dominant," +
            "precipitation_hours,snowfall_sum,soil_moisture_0_to_7cm_mean," +
            "soil_moisture_7_to_28cm_mean";

        private readonly HttpClient _http;
        private readonly string _archiveBaseUrl;
        private readonly string _forecastBaseUrl;
        private readonly string _forecastArchiveBaseUrl;
        private readonly int _pastDays;
        private readonly int _forecastDays;

        public OpenMeteoWeatherClient(IConfiguration configuration)
            : this(WeatherOptions.Bind(configuration))
        {
        }

        private OpenMeteoWeatherClient(WeatherOptions options)
            : this(
                options.ArchiveBaseUrl,
                options.ForecastBaseUrl,
                options.RequestTimeoutSeconds,
                options.PastDays,
                options.ForecastDays,
                forecastArchiveBaseUrl: options.ForecastArchiveBaseUrl)
        {
        }

        internal OpenMeteoWeatherClient(
            string archiveBaseUrl,
            string forecastBaseUrl,
            int timeoutSeconds,
            int pastDays,
            int forecastDays,
            HttpClient? httpClient = null,
            string? forecastArchiveBaseUrl = null)
        {
            _archiveBaseUrl = archiveBaseUrl;
            _forecastBaseUrl = forecastBaseUrl;
            _forecastArchiveBaseUrl = string.IsNullOrWhiteSpace(forecastArchiveBaseUrl)
                ? "https://historical-forecast-api.open-meteo.com/v1/forecast"
                : forecastArchiveBaseUrl;
            _pastDays = Math.Clamp(pastDays, 0, 92);
            _forecastDays = Math.Clamp(forecastDays, 1, 16);
            _http = httpClient ?? new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds));
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("HorseRacingML/1.0 (weather backfill)");
        }

        public static string Attribution => "Weather data by Open-Meteo.com (CC BY 4.0)";

        public IReadOnlyList<CourseWeatherDay> GetArchive(
            short courseId,
            double latitude,
            double longitude,
            string? timeZoneId,
            DateTime startDate,
            DateTime endDate,
            CancellationToken cancellationToken = default)
        {
            if (endDate < startDate)
            {
                return Array.Empty<CourseWeatherDay>();
            }

            var url = BuildArchiveUrl(latitude, longitude, timeZoneId, startDate, endDate);
            return Fetch(courseId, url, "archive", cancellationToken);
        }

        public async Task<IReadOnlyList<CourseWeatherDay>> GetArchiveAsync(
            short courseId,
            double latitude,
            double longitude,
            string? timeZoneId,
            DateTime startDate,
            DateTime endDate,
            CancellationToken cancellationToken = default)
        {
            if (endDate < startDate)
            {
                return Array.Empty<CourseWeatherDay>();
            }

            var url = BuildArchiveUrl(latitude, longitude, timeZoneId, startDate, endDate);
            return await FetchAsync(courseId, url, "archive", cancellationToken).ConfigureAwait(false);
        }

        public IReadOnlyList<CourseWeatherDay> GetForecastArchive(
            short courseId,
            double latitude,
            double longitude,
            string? timeZoneId,
            DateTime startDate,
            DateTime endDate,
            CancellationToken cancellationToken = default)
        {
            if (endDate < startDate)
            {
                return Array.Empty<CourseWeatherDay>();
            }

            var url = BuildForecastArchiveUrl(latitude, longitude, timeZoneId, startDate, endDate);
            return Fetch(courseId, url, "forecast_archive", cancellationToken);
        }

        public async Task<IReadOnlyList<CourseWeatherDay>> GetForecastArchiveAsync(
            short courseId,
            double latitude,
            double longitude,
            string? timeZoneId,
            DateTime startDate,
            DateTime endDate,
            CancellationToken cancellationToken = default)
        {
            if (endDate < startDate)
            {
                return Array.Empty<CourseWeatherDay>();
            }

            var url = BuildForecastArchiveUrl(latitude, longitude, timeZoneId, startDate, endDate);
            return await FetchAsync(courseId, url, "forecast_archive", cancellationToken).ConfigureAwait(false);
        }

        public IReadOnlyList<CourseWeatherDay> GetForecast(
            short courseId,
            double latitude,
            double longitude,
            string? timeZoneId,
            CancellationToken cancellationToken = default)
        {
            var url = BuildForecastUrl(latitude, longitude, timeZoneId);
            return Fetch(courseId, url, "forecast", cancellationToken);
        }

        public async Task<IReadOnlyList<CourseWeatherDay>> GetForecastAsync(
            short courseId,
            double latitude,
            double longitude,
            string? timeZoneId,
            CancellationToken cancellationToken = default)
        {
            var url = BuildForecastUrl(latitude, longitude, timeZoneId);
            return await FetchAsync(courseId, url, "forecast", cancellationToken).ConfigureAwait(false);
        }

        private string BuildArchiveUrl(
            double latitude,
            double longitude,
            string? timeZoneId,
            DateTime startDate,
            DateTime endDate)
            => string.Format(
                CultureInfo.InvariantCulture,
                "{0}?latitude={1:0.####}&longitude={2:0.####}&start_date={3:yyyy-MM-dd}&end_date={4:yyyy-MM-dd}&daily={5}&timezone={6}&timeformat=iso8601",
                _archiveBaseUrl,
                latitude,
                longitude,
                startDate,
                endDate,
                DailyVariables,
                Uri.EscapeDataString(string.IsNullOrWhiteSpace(timeZoneId) ? "auto" : timeZoneId!));

        private string BuildForecastUrl(double latitude, double longitude, string? timeZoneId)
            => string.Format(
                CultureInfo.InvariantCulture,
                "{0}?latitude={1:0.####}&longitude={2:0.####}&daily={3}&timezone={4}&past_days={5}&forecast_days={6}&timeformat=iso8601",
                _forecastBaseUrl,
                latitude,
                longitude,
                DailyVariables,
                Uri.EscapeDataString(string.IsNullOrWhiteSpace(timeZoneId) ? "auto" : timeZoneId!),
                _pastDays,
                _forecastDays);

        private string BuildForecastArchiveUrl(
            double latitude,
            double longitude,
            string? timeZoneId,
            DateTime startDate,
            DateTime endDate)
            => string.Format(
                CultureInfo.InvariantCulture,
                "{0}?latitude={1:0.####}&longitude={2:0.####}&start_date={3:yyyy-MM-dd}&end_date={4:yyyy-MM-dd}&daily={5}&timezone={6}&timeformat=iso8601",
                _forecastArchiveBaseUrl,
                latitude,
                longitude,
                startDate,
                endDate,
                DailyVariables,
                Uri.EscapeDataString(string.IsNullOrWhiteSpace(timeZoneId) ? "auto" : timeZoneId!));

        private IReadOnlyList<CourseWeatherDay> Fetch(
            short courseId,
            string url,
            string source,
            CancellationToken cancellationToken = default)
        {
            string json;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                HttpResponseMessage response;
                try
                {
                    response = _http.Send(
                        request,
                        HttpCompletionOption.ResponseContentRead,
                        cancellationToken);
                }
                catch (NotSupportedException)
                {
                    // Custom test handlers only implement SendAsync; the real
                    // SocketsHttpHandler supports the synchronous Send path.
                    using var fallbackRequest = new HttpRequestMessage(HttpMethod.Get, url);
                    response = _http.SendAsync(
                        fallbackRequest,
                        HttpCompletionOption.ResponseContentRead,
                        cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
                }

                using (response)
                {
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        throw new WeatherRateLimitException(
                            $"Open-Meteo rate limit reached for course {courseId} ({source}). " +
                            "The backfill is resumable; rerun it later or self-host Open-Meteo.");
                    }

                    response.EnsureSuccessStatusCode();
                    using var stream = response.Content.ReadAsStream(cancellationToken);
                    using var reader = new StreamReader(stream);
                    json = reader.ReadToEnd();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new WeatherRateLimitException(
                    $"Open-Meteo rate limit reached for course {courseId} ({source}). " +
                    "The backfill is resumable; rerun it later or self-host Open-Meteo.", ex);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                throw new InvalidOperationException(
                    $"Weather request failed for course {courseId} ({source}): {ex.Message}", ex);
            }

            return ParseDaily(json, courseId, source);
        }

        private async Task<IReadOnlyList<CourseWeatherDay>> FetchAsync(
            short courseId,
            string url,
            string source,
            CancellationToken cancellationToken = default)
        {
            string json;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await _http.SendAsync(
                    request,
                    HttpCompletionOption.ResponseContentRead,
                    cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    throw new WeatherRateLimitException(
                        $"Open-Meteo rate limit reached for course {courseId} ({source}). " +
                        "The backfill is resumable; rerun it later or self-host Open-Meteo.");
                }

                response.EnsureSuccessStatusCode();
                json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new WeatherRateLimitException(
                    $"Open-Meteo rate limit reached for course {courseId} ({source}). " +
                    "The backfill is resumable; rerun it later or self-host Open-Meteo.", ex);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
            {
                throw new InvalidOperationException(
                    $"Weather request failed for course {courseId} ({source}): {ex.Message}", ex);
            }

            return ParseDaily(json, courseId, source);
        }

        internal static IReadOnlyList<CourseWeatherDay> ParseDaily(string json, short courseId, string source)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return Array.Empty<CourseWeatherDay>();
            }

            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("daily", out var daily) ||
                !daily.TryGetProperty("time", out var times) ||
                times.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<CourseWeatherDay>();
            }

            var precipitation = GetArray(daily, "precipitation_sum");
            var rain = GetArray(daily, "rain_sum");
            var tempMax = GetArray(daily, "temperature_2m_max");
            var tempMin = GetArray(daily, "temperature_2m_min");
            var windMax = GetArray(daily, "wind_speed_10m_max");
            var windGustMax = GetArray(daily, "wind_gusts_10m_max");
            var windDirection = GetArray(daily, "wind_direction_10m_dominant");
            var humidity = GetArray(daily, "relative_humidity_2m_mean");
            var dewPoint = GetArray(daily, "dew_point_2m_mean");
            var precipitationHours = GetArray(daily, "precipitation_hours");
            var snowfall = GetArray(daily, "snowfall_sum");
            var soilMoisture0To7 = GetArray(daily, "soil_moisture_0_to_7cm_mean");
            // Open-Meteo has 0-7 cm and 7-28 cm layers, not a single 0-28 cm
            // daily variable. Combine them by layer thickness below.
            var soilMoisture7To28 = GetArray(daily, "soil_moisture_7_to_28cm_mean");
            var et0 = GetArray(daily, "et0_fao_evapotranspiration");

            var result = new List<CourseWeatherDay>(times.GetArrayLength());
            for (var i = 0; i < times.GetArrayLength(); i++)
            {
                if (times[i].ValueKind != JsonValueKind.String ||
                    !DateTime.TryParseExact(
                        times[i].GetString(),
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out var date))
                {
                    continue;
                }

                var shallowSoil = ReadDouble(soilMoisture0To7, i);
                var midSoil = ReadDouble(soilMoisture7To28, i);
                var soil0To28 = shallowSoil.HasValue && midSoil.HasValue
                    ? (shallowSoil.Value * 7 + midSoil.Value * 21) / 28
                    : shallowSoil ?? midSoil;

                result.Add(new CourseWeatherDay
                {
                    CourseId = courseId,
                    WeatherDate = date.Date,
                    PrecipitationMm = ReadDouble(precipitation, i),
                    RainMm = ReadDouble(rain, i),
                    TempMaxC = ReadDouble(tempMax, i),
                    TempMinC = ReadDouble(tempMin, i),
                    WindMaxKph = ReadDouble(windMax, i),
                    WindGustMaxKph = ReadDouble(windGustMax, i),
                    WindDirectionDominant = ReadDouble(windDirection, i),
                    RelativeHumidityMean = ReadDouble(humidity, i),
                    DewPointMean = ReadDouble(dewPoint, i),
                    PrecipitationHours = ReadDouble(precipitationHours, i),
                    SnowfallCm = ReadDouble(snowfall, i),
                    SoilMoisture0To7 = shallowSoil,
                    SoilMoisture0To28 = soil0To28,
                    Et0Mm = ReadDouble(et0, i),
                    Source = source,
                    FetchedUtc = DateTime.UtcNow
                });
            }

            return result;
        }

        private static JsonElement? GetArray(JsonElement parent, string propertyName)
        {
            return parent.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.Array
                ? value
                : null;
        }

        private static double? ReadDouble(JsonElement? array, int index)
        {
            if (!array.HasValue || index < 0 || index >= array.Value.GetArrayLength())
            {
                return null;
            }

            var item = array.Value[index];
            if (item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return null;
            }

            return item.TryGetDouble(out var value) && double.IsFinite(value) ? value : null;
        }

        public void Dispose() => _http.Dispose();
    }

    public sealed class WeatherRateLimitException : Exception
    {
        public WeatherRateLimitException(string message, Exception? innerException = null)
            : base(message, innerException)
        {
        }
    }
}
