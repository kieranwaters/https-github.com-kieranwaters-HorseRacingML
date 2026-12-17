using System;
using System.Collections.Generic;
using System.Linq;
using Dapper;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.Models;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Live weather lookup/cache collaborator for the feature-engineering
    /// pipeline. Separated from HyperparameterTrainer so the synchronous live
    /// feature path and its short fetch-block circuit breaker can be reviewed
    /// and tested independently.
    /// </summary>
    public sealed class LiveWeatherFeatureService : IDisposable
    {
        private readonly bool _enabled;
        private readonly int _lookbackDays;
        private readonly WeatherRepository? _repository;
        private readonly OpenMeteoWeatherClient? _client;
        private readonly object _fetchLock = new();
        private DateTime _fetchDisabledUntilUtc;

        public LiveWeatherFeatureService(string connectionString, IConfiguration configuration)
        {
            var weather = WeatherOptions.Bind(configuration);
            _enabled = weather.Enabled;
            _lookbackDays = Math.Clamp(weather.LookbackDays, 15, 30);
            if (_enabled)
            {
                _repository = new WeatherRepository(connectionString);
                _client = new OpenMeteoWeatherClient(configuration);
            }
        }

        public RaceWeatherFeatures? TryBuildUpcomingWeatherFeatures(
            SqlConnection connection,
            int courseId,
            DateTime raceDate,
            TimeSpan? offTime,
            string? surface)
        {
            if (!_enabled ||
                _repository is null ||
                _client is null ||
                courseId <= 0 ||
                courseId > short.MaxValue)
            {
                return null;
            }

            try
            {
                var date = raceDate.Date;
                var startDate = date.AddDays(-_lookbackDays);
                var weather = _repository
                    .GetWeather((short)courseId, startDate, date)
                    .ToList();

                var today = DateTime.Today;
                var hasFreshRaceDay = weather.Any(day =>
                    day.WeatherDate.Date == date &&
                    (date < today ||
                     (day.Source == "forecast" &&
                      day.FetchedUtc.HasValue &&
                      day.FetchedUtc.Value >= DateTime.UtcNow.AddHours(-2))));
                var needsFetch = weather.Count == 0 ||
                                 !hasFreshRaceDay ||
                                 weather.All(day => !day.PrecipitationMm.HasValue && !day.TempMaxC.HasValue);
                if (needsFetch && !IsWeatherFetchBlocked() && date <= today.AddDays(16))
                {
                    var course = connection.QuerySingleOrDefault<Course>(
                        @"SELECT TOP (1) CourseId, Name, Latitude, Longitude, TimeZoneId
                          FROM dbo.Course WHERE CourseId = @CourseId",
                        new { CourseId = (short)courseId });
                    if (course?.Latitude is null || course.Longitude is null)
                    {
                        // Unmatched tracks keep null weather features rather than
                        // guessing a location; rerunning the backfill applies any
                        // new catalogue entries.
                        return null;
                    }

                    var fetched = new List<CourseWeatherDay>();
                    if (startDate <= today.AddDays(-5))
                    {
                        var archiveEnd = date < today.AddDays(-5) ? date : today.AddDays(-5);
                        fetched.AddRange(_client.GetArchive(
                            (short)courseId,
                            course.Latitude.Value,
                            course.Longitude.Value,
                            course.TimeZoneId,
                            startDate,
                            archiveEnd));
                    }

                    if (date >= today.AddDays(-14))
                    {
                        fetched.AddRange(_client.GetForecast(
                            (short)courseId,
                            course.Latitude.Value,
                            course.Longitude.Value,
                            course.TimeZoneId));
                    }

                    var refreshed = fetched
                        .Where(day => day.WeatherDate.Date >= startDate && day.WeatherDate.Date <= date)
                        .GroupBy(day => day.WeatherDate.Date)
                        .Select(group => group.First())
                        .OrderBy(day => day.WeatherDate)
                        .ToList();

                    if (refreshed.Count > 0)
                    {
                        weather = refreshed;
                        _repository.UpsertWeather(weather);
                    }
                }

                var dayMap = weather
                    .GroupBy(day => day.WeatherDate.Date)
                    .ToDictionary(group => group.Key, group => group.First());
                var lastRace = _repository.GetLastRaceOnOrBefore(
                    (short)courseId,
                    date,
                    offTime);
                var daysSinceLastMeeting = lastRace is null
                    ? (int?)null
                    : Math.Max(0, (date - lastRace.RaceDate.Date).Days);
                var (rainNormal14d, soilMoistureNormal) =
                    _repository.GetWeatherNormals((short)courseId, date);

                return WeatherFeatureCalculator.Compute(
                    0,
                    (short)courseId,
                    date,
                    offTime,
                    surface,
                    lastRace?.Going,
                    daysSinceLastMeeting,
                    dayMap,
                    includeRaceDayRain: date >= today,
                    source: weather.Any(day => day.Source == "archive") ? "archive" : "forecast",
                    rainNormal14d: rainNormal14d,
                    soilMoistureNormal: soilMoistureNormal);
            }
            catch (Exception ex)
            {
                // A network outage must not add a 20-second timeout to every
                // live market. Keep serving cached features and retry later.
                BlockWeatherFetch();
                Console.Error.WriteLine(
                    $"\tWeather features unavailable for course {courseId} on {raceDate:yyyy-MM-dd}: {ex.Message}");
                return null;
            }
        }

        private bool IsWeatherFetchBlocked()
        {
            lock (_fetchLock)
            {
                return DateTime.UtcNow < _fetchDisabledUntilUtc;
            }
        }

        private void BlockWeatherFetch()
        {
            lock (_fetchLock)
            {
                _fetchDisabledUntilUtc = DateTime.UtcNow.AddMinutes(10);
            }
        }

        public void Dispose()
        {
            _client?.Dispose();
        }
    }
}
