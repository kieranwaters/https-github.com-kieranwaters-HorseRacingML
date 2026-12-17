using System;
using System.Collections.Concurrent;
using System.Linq;
using HorseRacingML.Data;
using HorseRacingML.Models;
using HorseRacingML.Scraping;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Last-resort live pedigree lookup for runners without a HorsePedigree
    /// row. Keeps the Racing TV search/profile fallback and its retry cache out
    /// of HyperparameterTrainer.
    /// </summary>
    internal sealed class PedigreeLookupService
    {
        private readonly bool _breedingEnabled;
        private readonly RacingTvClient? _client;
        private readonly RacingTvRepository? _repository;
        private readonly ConcurrentDictionary<int, DateTime> _fetchAttempts = new();

        public PedigreeLookupService(
            string connectionString,
            FeatureBlocks featureBlocks,
            RacingTvClient? racingTvClient)
        {
            _breedingEnabled = featureBlocks.HasFlag(FeatureBlocks.Breeding);
            _client = racingTvClient;
            _repository = racingTvClient is null ? null : new RacingTvRepository(connectionString);
        }

        public HorsePedigree? TryFetchPedigreeFromRacingTv(int horseId, string horseName)
        {
            if (!_breedingEnabled ||
                _client is null ||
                _repository is null ||
                horseId <= 0 ||
                string.IsNullOrWhiteSpace(horseName))
            {
                return null;
            }

            string normalizedName = FeatureText.NormalizeHorseName(horseName);
            if (normalizedName.Length == 0)
            {
                return null;
            }

            // Do not hammer the source for the same unknown horse on every
            // market scan. A missing profile is retried after a day.
            if (_fetchAttempts.TryGetValue(horseId, out var lastAttempt) &&
                (DateTime.UtcNow - lastAttempt).TotalHours < 24)
            {
                return null;
            }
            _fetchAttempts[horseId] = DateTime.UtcNow;

            try
            {
                var search = _client.SearchHorses(horseName);
                var hit = search?.Hits?
                    .Where(candidate => candidate.Horse is not null)
                    .FirstOrDefault(candidate =>
                        FeatureText.NormalizeHorseName(candidate.Horse!.Name) == normalizedName);
                if (hit?.Horse?.Slug is null)
                {
                    return null;
                }

                var profile = _client.GetHorseProfile(hit.Horse.Slug);
                var sourceHorse = profile?.Horse ?? hit.Horse;
                if (sourceHorse is null ||
                    (string.IsNullOrWhiteSpace(sourceHorse.SireName) &&
                     string.IsNullOrWhiteSpace(sourceHorse.DamName)))
                {
                    return null;
                }

                var row = new HorsePedigree
                {
                    HorseId = horseId,
                    SireName = CleanPedigreeName(sourceHorse.SireName),
                    DamName = CleanPedigreeName(sourceHorse.DamName),
                    DamSireName = CleanPedigreeName(sourceHorse.DamSireName),
                    Sex = sourceHorse.Gender,
                    Colour = sourceHorse.Colors is { Count: > 0 }
                        ? string.Join("/", sourceHorse.Colors)
                        : null,
                    FoalingDate = sourceHorse.FoalingDate,
                    SourceHorseId = sourceHorse.Id.HasValue &&
                                    sourceHorse.Id.Value > 0 &&
                                    sourceHorse.Id.Value <= int.MaxValue
                        ? (int?)sourceHorse.Id.Value
                        : null,
                    SourceSlug = sourceHorse.Slug,
                    Source = "RacingTV",
                    FetchedUtc = DateTime.UtcNow
                };
                _repository.UpsertHorsePedigree(new[] { row });
                return row;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[breeding] Racing TV pedigree lookup failed for '{horseName}': {ex.Message}");
                return null;
            }
        }

        private static string? CleanPedigreeName(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string cleaned = value.Trim();
            int bracket = cleaned.IndexOf('(');
            if (bracket > 0)
            {
                cleaned = cleaned[..bracket].Trim();
            }
            return cleaned.Length == 0 ? null : cleaned;
        }
    }
}
