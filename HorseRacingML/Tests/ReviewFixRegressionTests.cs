using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HorseRacingML.Tests
{
    public class ReviewFixRegressionTests
    {
        [Fact]
        public void SelectLiveMarketPrice_UsesCurrentQuoteBeforeAnchorCutoff()
        {
            var now = new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Utc);
            var cutoff = now.AddMinutes(30); // race still 35 minutes away
            var price = HyperparameterTrainer.SelectLiveMarketPrice(
                current: 3.2m,
                storedAnchor: 2.8m,
                earliest: 4.0m,
                anchorCutoffUtc: cutoff,
                nowUtc: now);

            Assert.Equal(3.2m, price);
        }

        [Fact]
        public void SelectLiveMarketPrice_PrefersStoredAnchorAtAnchorCutoff()
        {
            var now = new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Utc);
            var cutoff = now.AddMinutes(-1);
            var price = HyperparameterTrainer.SelectLiveMarketPrice(
                current: 3.2m,
                storedAnchor: 2.8m,
                earliest: 4.0m,
                anchorCutoffUtc: cutoff,
                nowUtc: now);

            Assert.Equal(2.8m, price);
        }

        [Fact]
        public void SelectLiveMarketPrice_OverridesPreCutoffStoredAnchorEvenIfCurrentIsHigher()
        {
            var now = new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Utc);
            var price = HyperparameterTrainer.SelectLiveMarketPrice(
                current: 4.5m,
                storedAnchor: 2.8m,
                earliest: 4.0m,
                anchorCutoffUtc: now.AddMinutes(30),
                nowUtc: now);

            Assert.Equal(4.5m, price);
        }

        [Fact]
        public void ApplyFinalProbabilityExponent_MatchesRuntimeSingleModel()
        {
            var model = BuildRaceSoftmaxModel(1f, probabilityExponent: 0.94f);
            var runtime = TrainedModelRuntime.FromModel(model, out var status);
            Assert.NotNull(runtime);

            var rows = new List<IDictionary<string, object?>>
            {
                new Dictionary<string, object?> { ["X"] = 0f },
                new Dictionary<string, object?> { ["X"] = 1f }
            };
            Assert.True(runtime!.TryPredictRace(rows, out var runtimeProbabilities));

            var rawModel = BuildRaceSoftmaxModel(1f, probabilityExponent: 1f);
            var rawRuntime = TrainedModelRuntime.FromModel(rawModel, out _);
            Assert.NotNull(rawRuntime);
            Assert.True(rawRuntime!.TryPredictRace(rows, out var rawProbabilities));

            var result = new HyperparameterTrainer.TrainingResult
            {
                Objective = "RaceSoftmax",
                Model = model,
                ValidationPredictions = rawProbabilities.Select(value => (float)value).ToArray(),
                ValidationRaceIds = new[] { 1, 1 },
                ValidationLabels = new[] { 1f, 0f }
            };

            HyperparameterTrainer.ApplyFinalProbabilityExponent(result);

            Assert.Equal((float)runtimeProbabilities[0], result.ValidationPredictions[0], 6);
            Assert.Equal((float)runtimeProbabilities[1], result.ValidationPredictions[1], 6);
        }

        [Fact]
        public void BinaryLiveRaceOdds_MatchTrainerFieldNormalisationAndTemperature()
        {
            var model = BuildBinaryModel(weight: 1f, temperature: 2f);
            var path = Path.Combine(Path.GetTempPath(), $"binary-race-{Guid.NewGuid():N}.json");
            File.WriteAllText(path, JsonSerializer.Serialize(model));
            try
            {
                var flows = new List<RunnerFlow>
                {
                    new()
                    {
                        HorseName = "A",
                        HasPreparedFeatures = true,
                        FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["X"] = 0f
                        }
                    },
                    new()
                    {
                        HorseName = "B",
                        HasPreparedFeatures = true,
                        FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                        {
                            ["X"] = 1.5f
                        }
                    }
                };

                var calculator = new AIOddsCalculator(path);
                Assert.True(calculator.TryCalculateBinaryRaceOdds(flows, out var live));

                double pA = 1.0 / (1.0 + Math.Exp(-0.0));
                double pB = 1.0 / (1.0 + Math.Exp(-1.5));
                double sum = pA + pB;
                double qA = Math.Pow(pA / sum, 1.0 / 2.0);
                double qB = Math.Pow(pB / sum, 1.0 / 2.0);
                double qSum = qA + qB;

                Assert.Equal(qA / qSum, live[0], 6);
                Assert.Equal(qB / qSum, live[1], 6);
                Assert.Equal(1.0, live.Sum(), 6);
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }

        [Fact]
        public void FindBestBhaSnapshot_RejectsSnapshotWithoutRaceTime()
        {
            var raceDate = new DateTime(2026, 12, 16);
            var snapshots = new List<RacecardSnapshot>
            {
                new()
                {
                    FixtureDate = raceDate,
                    CourseName = "Kempton",
                    RaceTime = null,
                    RaceClass = 2,
                    CapturedUtc = DateTime.UtcNow
                },
                new()
                {
                    FixtureDate = raceDate,
                    CourseName = "Kempton",
                    RaceTime = new TimeSpan(15, 0, 0),
                    RaceClass = 4,
                    CapturedUtc = DateTime.UtcNow.AddMinutes(-5)
                }
            };

            var match = DayReportRecommendationService.FindBestBhaSnapshot(
                raceDate,
                "Kempton",
                new TimeSpan(15, 0, 0),
                snapshots);

            Assert.NotNull(match);
            Assert.Equal((byte)4, match!.RaceClass);
        }

        [Fact]
        public void CreateRequestedFilter_UsesConfiguredCommissionAndKellyCap()
        {
            var betting = new BettingOptions
            {
                CommissionRate = 0.05m,
                MaxKellyFraction = 0.25m,
                KellyMultiplier = 0.5m
            };

            var filter = DayReportRecommendationService.CreateRequestedFilter(250m, betting);

            Assert.Equal(5m, filter.CommissionPercent);
            Assert.Equal(25m, filter.MaxKellyPercent);
            Assert.Equal(0.5m, filter.KellyMultiplier);
            Assert.Equal(250m, filter.StartingBankroll);
        }

        [Fact]
        public void Apply_UsesFilterCommissionAndRejectsUnavailableStartingPrice()
        {
            var race = new RaceDayReport
            {
                MarketId = "1.1",
                RaceTitle = "15:00 Kempton",
                VenueName = "Kempton",
                RaceDate = new DateTime(2026, 12, 16),
                OffTime = new TimeSpan(15, 0, 0),
                RaceType = "Flat",
                Surface = "Allweather",
                Class = 4,
                DistanceYards = 1540,
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Value",
                        MarketDecimalOdds = 3.0m,
                        AiProbability = 0.5,
                        AiDecimalOdds = 2.0m
                    },
                    new()
                    {
                        HorseName = "Other",
                        MarketDecimalOdds = 4.0m,
                        AiProbability = 0.25,
                        AiDecimalOdds = 4.0m
                    }
                }
            };
            var model = new DayReportViewModel
            {
                Bankroll = 200m,
                Races = new List<RaceDayReport> { race }
            };
            var filter = DayReportRecommendationService.CreateRequestedFilter(200m);
            filter.CommissionPercent = 5m;

            DayReportRecommendationService.Apply(model, filter);

            Assert.Single(model.Recommendations);
            Assert.Equal(2.9m, race.Runners[0].EffectiveMarketDecimalOdds); // 1 + 2 * 0.95
            Assert.Equal(0.05m, race.Runners[0].CommissionRate);
            Assert.Equal(0.45, race.Runners[0].Edge!.Value, 6);

            var startingPriceModel = new DayReportViewModel
            {
                Bankroll = 200m,
                Races = new List<RaceDayReport>
                {
                    new()
                    {
                        MarketId = "1.2",
                        RaceTitle = "15:30 Kempton",
                        VenueName = "Kempton",
                        RaceDate = new DateTime(2026, 12, 16),
                        OffTime = new TimeSpan(15, 30, 0),
                        RaceType = "Flat",
                        Class = 4,
                        DistanceYards = 1540,
                        Runners = new List<RunnerDayReport>
                        {
                            new()
                            {
                                HorseName = "Value",
                                MarketDecimalOdds = 3.0m,
                                AiProbability = 0.5
                            }
                        }
                    }
                }
            };
            var startingPriceFilter = DayReportRecommendationService.CreateRequestedFilter(200m);
            startingPriceFilter.PriceSource = SimulatorPriceSource.StartingPrice;
            DayReportRecommendationService.Apply(startingPriceModel, startingPriceFilter);

            Assert.Empty(startingPriceModel.Recommendations);
            Assert.Null(startingPriceModel.Races[0].Runners[0].Edge);
        }

        [Theory]
        [InlineData("£1,234.56", 1234.56)]
        [InlineData("Available balance: £99.50", 99.50)]
        [InlineData("1,250.00 GBP", 1250.00)]
        [InlineData("2|123.45", 123.45)]
        public void BetfairBalanceParser_ReadsLabelledAndFormattedAmounts(string text, decimal expected)
        {
            Assert.True(BetfairNavigationService.TryParseBalanceCandidate(text, out var value));
            Assert.Equal(expected, value);
        }

        [Fact]
        public void RecalculateRaceAi_RescoresStoredFeatureValuesWithActiveModel()
        {
            var directory = Path.Combine(Path.GetTempPath(), $"day-report-recalc-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                var model = BuildRaceSoftmaxModel(weight: 1f, probabilityExponent: 0.94f);
                var saved = ModelArtifactStore.Save(model, directory, activate: true);
                Assert.False(string.IsNullOrWhiteSpace(saved.FileName));

                var trainer = CreateTrainer(directory);

                var race = new RaceDayReport
                {
                    MarketId = "1.55",
                    RaceTitle = "15:00 Kempton",
                    VenueName = "Kempton",
                    RaceDate = new DateTime(2026, 12, 16),
                    OffTime = new TimeSpan(15, 0, 0),
                    RaceType = "Flat",
                    Class = 4,
                    DistanceYards = 1540,
                    ModelFeatureSchemaHash = saved.FeatureSchemaHash,
                    Runners = new List<RunnerDayReport>
                    {
                        new()
                        {
                            SelectionId = "1",
                            HorseName = "A",
                            MarketDecimalOdds = 2.5m,
                            HasPreparedFeatures = true,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["X"] = 0f
                            }
                        },
                        new()
                        {
                            SelectionId = "2",
                            HorseName = "B",
                            MarketDecimalOdds = 3.5m,
                            HasPreparedFeatures = true,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["X"] = 1f
                            }
                        }
                    }
                };

                bool updated = DayReportRaceService.RecalculateAiOdds(race, trainer, out var warning);

                Assert.True(updated, warning);
                Assert.Null(warning);
                Assert.All(race.Runners, runner =>
                {
                    Assert.NotNull(runner.AiProbability);
                    Assert.NotNull(runner.AiDecimalOdds);
                });
                Assert.Equal(1.0, race.Runners.Sum(runner => runner.AiProbability!.Value), 6);
            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
            }
        }

        [Fact]
        public void RecalculateRaceAi_RejectsUnmatchedRunnerEvenWhenRunnerCountWasStored()
        {
            var directory = Path.Combine(Path.GetTempPath(), $"day-report-unprepared-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                var model = BuildRaceSoftmaxModel(weight: 1f, probabilityExponent: 1f);
                var saved = ModelArtifactStore.Save(model, directory, activate: true);
                var trainer = CreateTrainer(directory);
                var race = new RaceDayReport
                {
                    MarketId = "1.56",
                    RaceTitle = "15:10 Kempton",
                    VenueName = "Kempton",
                    VenueCountry = "GB",
                    ModelFeatureSchemaHash = saved.FeatureSchemaHash,
                    Runners = new List<RunnerDayReport>
                    {
                        new()
                        {
                            SelectionId = "1",
                            HorseName = "A",
                            MarketDecimalOdds = 2.5m,
                            HasPreparedFeatures = true,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["X"] = 0f
                            }
                        },
                        new()
                        {
                            SelectionId = "2",
                            HorseName = "B",
                            MarketDecimalOdds = 3.5m,
                            HasPreparedFeatures = false,
                            AiProbability = 0.25,
                            AiDecimalOdds = 4m,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["RunnerCount"] = 2
                            }
                        }
                    }
                };

                bool updated = DayReportRaceService.RecalculateAiOdds(race, trainer, out var warning);

                Assert.False(updated);
                Assert.Contains("prepared features", warning, StringComparison.OrdinalIgnoreCase);
                Assert.All(race.Runners, runner =>
                {
                    Assert.Null(runner.AiProbability);
                    Assert.Null(runner.AiDecimalOdds);
                });
            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
            }
        }

        [Fact]
        public void RecalculateRaceAi_RejectsUnitedStatesRace()
        {
            var directory = Path.Combine(Path.GetTempPath(), $"day-report-us-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                var model = BuildRaceSoftmaxModel(weight: 1f, probabilityExponent: 1f);
                var saved = ModelArtifactStore.Save(model, directory, activate: true);
                var trainer = CreateTrainer(directory);
                var race = new RaceDayReport
                {
                    MarketId = "1.57",
                    RaceTitle = "15:20 Tampa Bay Downs",
                    VenueName = "Tampa Bay Downs",
                    VenueCountry = "US",
                    ModelFeatureSchemaHash = saved.FeatureSchemaHash,
                    Runners = new List<RunnerDayReport>
                    {
                        new()
                        {
                            SelectionId = "1",
                            HorseName = "A",
                            MarketDecimalOdds = 2.5m,
                            HasPreparedFeatures = true,
                            AiProbability = 0.6,
                            AiDecimalOdds = 1.6667m,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["X"] = 0f
                            }
                        },
                        new()
                        {
                            SelectionId = "2",
                            HorseName = "B",
                            MarketDecimalOdds = 3.5m,
                            HasPreparedFeatures = true,
                            AiProbability = 0.4,
                            AiDecimalOdds = 2.5m,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["X"] = 1f
                            }
                        }
                    }
                };

                bool updated = DayReportRaceService.RecalculateAiOdds(race, trainer, out var warning);

                Assert.False(updated);
                Assert.Contains("United States", warning, StringComparison.OrdinalIgnoreCase);
                Assert.All(race.Runners, runner =>
                {
                    Assert.Null(runner.AiProbability);
                    Assert.Null(runner.AiDecimalOdds);
                });
            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        public void RecalculateRaceAi_RejectsFeaturesFromADifferentModelSchema(string? storedSchemaHash)
        {
            var directory = Path.Combine(Path.GetTempPath(), $"day-report-schema-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                var model = BuildRaceSoftmaxModel(weight: 1f, probabilityExponent: 1f);
                ModelArtifactStore.Save(model, directory, activate: true);
                var trainer = CreateTrainer(directory);
                var race = new RaceDayReport
                {
                    MarketId = "1.58",
                    RaceTitle = "15:30 Kempton",
                    VenueName = "Kempton",
                    VenueCountry = "GB",
                    ModelFeatureSchemaHash = storedSchemaHash,
                    Runners = new List<RunnerDayReport>
                    {
                        new()
                        {
                            SelectionId = "1",
                            HorseName = "A",
                            MarketDecimalOdds = 2.5m,
                            HasPreparedFeatures = true,
                            AiProbability = 0.6,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["X"] = 0f
                            }
                        },
                        new()
                        {
                            SelectionId = "2",
                            HorseName = "B",
                            MarketDecimalOdds = 3.5m,
                            HasPreparedFeatures = true,
                            AiProbability = 0.4,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["X"] = 1f
                            }
                        }
                    }
                };

                bool updated = DayReportRaceService.RecalculateAiOdds(race, trainer, out var warning);

                Assert.False(updated);
                Assert.Contains("model schema", warning, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Reparse live odds", warning, StringComparison.OrdinalIgnoreCase);
                Assert.All(race.Runners, runner =>
                {
                    Assert.Null(runner.AiProbability);
                    Assert.Null(runner.AiDecimalOdds);
                });
            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
            }
        }

        [Fact]
        public void RecalculateRaceAi_PreservesLegacyLayPrice()
        {
            var directory = Path.Combine(Path.GetTempPath(), $"day-report-legacy-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                File.WriteAllText(
                    Path.Combine(directory, ModelArtifactStore.LegacyFileName),
                    "{\"Bias\":0,\"Weights\":[0,0,1]}");
                var trainer = CreateTrainer(directory);
                var race = new RaceDayReport
                {
                    MarketId = "1.59",
                    RaceTitle = "15:40 Kempton",
                    VenueName = "Kempton",
                    VenueCountry = "GB",
                    Runners = new List<RunnerDayReport>
                    {
                        new()
                        {
                            SelectionId = "1",
                            HorseName = "A",
                            Draw = 1,
                            MarketDecimalOdds = 3m,
                            LayDecimalOdds = 2m,
                            HasPreparedFeatures = true,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["RunnerCount"] = 2
                            }
                        },
                        new()
                        {
                            SelectionId = "2",
                            HorseName = "B",
                            Draw = 2,
                            MarketDecimalOdds = 4m,
                            LayDecimalOdds = 5m,
                            HasPreparedFeatures = true,
                            FeatureValues = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                            {
                                ["RunnerCount"] = 2
                            }
                        }
                    }
                };

                bool updated = DayReportRaceService.RecalculateAiOdds(race, trainer, out var warning);

                Assert.True(updated, warning);
                double rawA = 1.0 / (1.0 + Math.Exp(-2.0));
                double rawB = 1.0 / (1.0 + Math.Exp(-5.0));
                double sum = rawA + rawB;
                Assert.Equal(rawA / sum, race.Runners[0].AiProbability!.Value, 6);
                Assert.Equal(rawB / sum, race.Runners[1].AiProbability!.Value, 6);
            }
            finally
            {
                try { Directory.Delete(directory, recursive: true); } catch { }
            }
        }

        [Fact]
        public void NormalizeAiOdds_MeasuresNearUniformSpreadAfterNormalization()
        {
            var confidentLegacy = new List<RunnerFlow>
            {
                new() { HorseName = "A", AiOdds = 0.01 },
                new() { HorseName = "B", AiOdds = 0.005 }
            };
            Assert.True(BetfairMarketScraper.NormalizeAiOdds(confidentLegacy));
            Assert.Equal(2.0 / 3.0, confidentLegacy[0].AiOdds!.Value, 6);
            Assert.Equal(1.0 / 3.0, confidentLegacy[1].AiOdds!.Value, 6);

            var flatLarge = new List<RunnerFlow>
            {
                new() { HorseName = "A", AiOdds = 0.99 },
                new() { HorseName = "B", AiOdds = 0.9795 }
            };
            Assert.False(BetfairMarketScraper.NormalizeAiOdds(flatLarge));

            var outOfRange = new List<RunnerFlow>
            {
                new() { HorseName = "A", AiOdds = 1.2 },
                new() { HorseName = "B", AiOdds = 0.3 }
            };
            Assert.False(BetfairMarketScraper.NormalizeAiOdds(outOfRange));
        }

        [Fact]
        public void PopulateWinnerProbabilities_ClearsOutOfRangeAiProbability()
        {
            var trainer = CreateTrainer(Path.Combine(Path.GetTempPath(), $"populate-{Guid.NewGuid():N}"));
            var scraper = new BetfairMarketScraper(
                new MinimalRacingRepository(),
                trainer,
                bankroll: 100m);
            var race = new RaceDayReport
            {
                MarketId = "1.60",
                RaceTitle = "15:50 Kempton",
                VenueName = "Kempton",
                VenueCountry = "GB",
                RaceDate = new DateTime(2026, 12, 16),
                Runners = new List<RunnerDayReport>
                {
                    new()
                    {
                        HorseName = "Invalid",
                        MarketDecimalOdds = 3m,
                        AiProbability = 1.2,
                        AiDecimalOdds = 0.8333m
                    },
                    new()
                    {
                        HorseName = "Valid",
                        MarketDecimalOdds = 4m,
                        AiProbability = 0.4
                    }
                }
            };

            scraper.PopulateWinnerProbabilities(new[] { race });

            var invalid = race.Runners[0];
            Assert.Null(invalid.AiProbability);
            Assert.Null(invalid.AiDecimalOdds);
            Assert.Null(invalid.Differential);
            Assert.Null(invalid.KellyFraction);
            Assert.Equal(0.4, race.Runners[1].AiProbability!.Value, 6);
            Assert.Equal(2.5m, race.Runners[1].AiDecimalOdds!.Value, 3);
        }

        private static HyperparameterTrainer CreateTrainer(string modelDirectory)
        {
            return new HyperparameterTrainer(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:HorseRacingDb"] = "Server=(local);Database=HorseRacingMLTest;Trusted_Connection=True;",
                    ["Training:ModelDirectory"] = modelDirectory
                })
                .Build());
        }

        private sealed class MinimalRacingRepository : IRacingRepository
        {
            public void InsertRaceScreen(RaceScreen screen) { }
            public void InsertRunnerFlow(RunnerFlow flow) { }
            public int UpsertUpcomingRace(UpcomingRace race) => 0;
            public UpcomingRace? FindUpcomingRace(DateTime raceDate, string? raceTitle, string? venueName) => null;
            public UpcomingRace? GetUpcomingRaceByMarketId(string? marketId) => null;
        }

        private static TrainedModel BuildRaceSoftmaxModel(float weight, float probabilityExponent)
        {
            return new TrainedModel
            {
                HiddenLayers = new List<LayerWeights>(),
                OutputLayer = new LayerWeights
                {
                    Weights = new[] { new[] { weight } },
                    Bias = new[] { 0f }
                },
                Temperature = 1f,
                Objective = "RaceSoftmax",
                MarketOffsetScale = 0f,
                MarketOffsetMode = "LogProb",
                MarketBlind = true,
                BlendModelWeight = 1f,
                BlendMarketWeight = 0f,
                ProbabilityExponent = probabilityExponent,
                NormalizationMode = "PerRaceSoftmax",
                Metadata = new FeatureMetadata
                {
                    Keys = new List<string> { "X" },
                    FeatureDimensions = new Dictionary<string, int> { ["X"] = 1 },
                    StringMaps = new Dictionary<string, Dictionary<string, int>>()
                },
                Normalization = new NormalizationParameters
                {
                    Mean = new[] { 0f },
                    StdDev = new[] { 1f }
                }
            };
        }

        private static TrainedModel BuildBinaryModel(float weight, float temperature)
        {
            return new TrainedModel
            {
                HiddenLayers = new List<LayerWeights>(),
                OutputLayer = new LayerWeights
                {
                    Weights = new[] { new[] { weight } },
                    Bias = new[] { 0f }
                },
                Temperature = temperature,
                Objective = "Binary",
                MarketOffsetScale = 0f,
                NormalizationMode = "PerRaceNormalized",
                Metadata = new FeatureMetadata
                {
                    Keys = new List<string> { "X" },
                    FeatureDimensions = new Dictionary<string, int> { ["X"] = 1 },
                    StringMaps = new Dictionary<string, Dictionary<string, int>>()
                },
                Normalization = new NormalizationParameters
                {
                    Mean = new[] { 0f },
                    StdDev = new[] { 1f }
                }
            };
        }
    }
}
