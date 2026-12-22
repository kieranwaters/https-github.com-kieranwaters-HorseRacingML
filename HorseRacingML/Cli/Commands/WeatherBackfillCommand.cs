using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.Jobs;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Cli.Commands
{
    // One-off weather work:
    //   --backfill-weather           resumable: fetch only course-years that still need race rows
    //   --refresh-weather            re-fetch the selected range even when race rows already exist
    //   --populate-weather-features  recompute race features from CourseWeatherDaily only
    // All accept [--from yyyy-MM-dd] [--to yyyy-MM-dd] [--max-courses N].
    // Course coordinates are applied automatically before the weather is fetched.
    internal sealed class WeatherBackfillCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--populate-weather-features")
            || CliArguments.HasFlag(args, "--refresh-weather")
            || CliArguments.HasFlag(args, "--backfill-weather");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
    static (DateTime? From, DateTime? To, int? MaxCourses, int CourseOffset) ParseWeatherRangeArgs(string[] arguments)
    {
        DateTime? fromDate = null;
        DateTime? toDate = null;
        int? maxCourses = null;
        int courseOffset = 0;

        var fromIndex = Array.FindIndex(arguments, arg => string.Equals(arg, "--from", StringComparison.OrdinalIgnoreCase));
        if (fromIndex >= 0 && fromIndex + 1 < arguments.Length &&
            DateTime.TryParse(arguments[fromIndex + 1], out var parsedFrom))
        {
            fromDate = parsedFrom.Date;
        }

        var toIndex = Array.FindIndex(arguments, arg => string.Equals(arg, "--to", StringComparison.OrdinalIgnoreCase));
        if (toIndex >= 0 && toIndex + 1 < arguments.Length &&
            DateTime.TryParse(arguments[toIndex + 1], out var parsedTo))
        {
            toDate = parsedTo.Date;
        }

        var maxCoursesIndex = Array.FindIndex(arguments, arg => string.Equals(arg, "--max-courses", StringComparison.OrdinalIgnoreCase));
        if (maxCoursesIndex >= 0 && maxCoursesIndex + 1 < arguments.Length &&
            int.TryParse(arguments[maxCoursesIndex + 1], out var parsedMaxCourses))
        {
            maxCourses = Math.Max(0, parsedMaxCourses);
        }

        var offsetIndex = Array.FindIndex(arguments, arg => string.Equals(arg, "--course-offset", StringComparison.OrdinalIgnoreCase));
        if (offsetIndex >= 0 && offsetIndex + 1 < arguments.Length &&
            int.TryParse(arguments[offsetIndex + 1], out var parsedOffset))
        {
            courseOffset = Math.Max(0, parsedOffset);
        }

        return (fromDate, toDate, maxCourses, courseOffset);
    }

    var weatherMode =
        args.Any(arg => string.Equals(arg, "--populate-weather-features", StringComparison.OrdinalIgnoreCase))
            ? WeatherBackfillMode.CacheOnly
            : args.Any(arg => string.Equals(arg, "--refresh-weather", StringComparison.OrdinalIgnoreCase))
                ? WeatherBackfillMode.Refresh
                : args.Any(arg => string.Equals(arg, "--backfill-weather", StringComparison.OrdinalIgnoreCase))
                    ? WeatherBackfillMode.Normal
                    : (WeatherBackfillMode?)null;

        var (fromDate, toDate, maxCourses, courseOffset) = ParseWeatherRangeArgs(args);
        var weatherRepository = new WeatherRepository(context.ConnectionString);
        using var weatherClient = new OpenMeteoWeatherClient(context.Configuration);
        var weatherService = new WeatherBackfillService(weatherRepository, weatherClient, context.Configuration);
        await weatherService.BackfillAsync(
            fromDate ?? weatherService.GetDefaultBackfillStart(),
            toDate ?? DateTime.Today,
            maxCourses,
            Console.WriteLine,
            mode: weatherMode ?? WeatherBackfillMode.Normal,
            courseOffset: courseOffset);
        return 0;
        }
    }
}
