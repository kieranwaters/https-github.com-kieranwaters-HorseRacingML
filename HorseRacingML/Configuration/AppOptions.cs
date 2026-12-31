using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.Configuration
{
    /// <summary>
    /// Strongly-typed <c>Training</c> section. Property initializers are the
    /// single source of fallback defaults (they mirror <c>appsettings.json</c>);
    /// previously the controller, trainer and simulator each re-read the same
    /// keys with their own hard-coded fallbacks, and several had drifted from
    /// the shipped values (commission 0.05 vs 0.02, LightGBM member on vs off,
    /// keep-unpriced on vs off). Present keys always win via the binder.
    /// </summary>
    public sealed class TrainingOptions
    {
        [Range(0.01, 0.50)]
        public double ValidationFraction { get; set; } = 0.10;

        [Range(0.01, 0.40)]
        public double DevFraction { get; set; } = 0.10;

        [Range(0.01, 0.40)]
        public double TestFraction { get; set; } = 0.10;

        public DateTime MinimumRaceDate { get; set; } = new DateTime(2017, 1, 1);

        /// <summary>Optional override; falls back to <see cref="MinimumRaceDate"/>.</summary>
        public DateTime? MinimumMarketRaceDate { get; set; }

        public DateTime SimulatorMinimumRaceDate { get; set; } = new DateTime(2017, 1, 1);

        [Range(1_000, int.MaxValue)]
        public int SimulatorMaxTrainingRaces { get; set; } = 200_000;

        [Range(10_000, int.MaxValue)]
        public int SimulatorMaxRunners { get; set; } = 2_000_000;

        public bool RequirePreOffPrice { get; set; } = true;

        public bool KeepUnpricedRunners { get; set; } = false;

        public string Objective { get; set; } = "RaceSoftmax";

        public float AuxiliaryWinLossWeight { get; set; } = 0.1f;

        public float AuxiliaryFinishLossWeight { get; set; } = 0.1f;

        public float AuxiliaryPlaceLossWeight { get; set; } = 0.1f;

        public float PairwiseLossWeight { get; set; }

        public float SmoothMaxLossWeight { get; set; } = 0.005f;

        public float SmoothMaxScale { get; set; } = 1.0f;

        /// <summary>
        /// Weight of the closing-price (industry SP) soft-target distillation
        /// loss in RaceSoftmax training. Closing SP is a sharper probability
        /// estimate than the decision-time anchor/opening price; matching its
        /// distribution as an auxiliary target teaches the model expected
        /// closing-price moves using only pre-off features. Set to 0 to
        /// disable. Training-only; the inference artifact is unchanged.
        /// </summary>
        public float ClosingPriceDistillWeight { get; set; } = 0.05f;

        /// <summary>
        /// When a historical race has a partial T-N anchor book but a complete
        /// opening book, complete the anchor book using opening-implied
        /// probabilities for the missing runners instead of falling back to
        /// the weaker opening show for the whole race.
        /// </summary>
        public bool CompletePartialAnchorBook { get; set; } = true;

        /// <summary>
        /// Width of the factorization-machine second-order interaction layer
        /// (DeepFM-style cross term) over the encoded feature vector. 0 disables
        /// it. Benchmark-only for now: the persisted artifact/runtime does not
        /// yet carry the FM embedding table.
        /// </summary>
        [Range(0, 64)]
        public int FmDimension { get; set; }

        /// <summary>
        /// Restrict FM interactions to categorical/one-hot feature fields
        /// (StringMaps keys). Continuous standardised fields are left out.
        /// </summary>
        public bool FmCategoricalOnly { get; set; } = true;

        /// <summary>Dedicated L2 penalty for the FM embedding table.</summary>
        public float FmL2WeightDecay { get; set; } = 0.05f;

        /// <summary>Feature dropout applied to the FM input during training only.</summary>
        [Range(0, 0.9)]
        public float FmDropout { get; set; }

        /// <summary>Gradient multiplier applied to the FM embedding update.</summary>
        [Range(0.01, 1)]
        public float FmLearningRateScale { get; set; } = 0.1f;

        public string? FeatureBlocks { get; set; } =
            "Pace,MarketMovement,RaceContext,PriceData,TrackGeometry,Sectionals,Breeding,OverseasForm,PaceScenario,TroubleInRunning,MarketAdjustedConnections,CollateralForm,CourseGoingResponse";

        public bool UseMarketOffset { get; set; } = true;

        public string MarketOffsetMode { get; set; } = "LogProb";

        public bool MarketBlind { get; set; }

        public double MinimumBlendLogLossImprovement { get; set; } = 0.0002;

        public bool UseMarketBlend { get; set; }

        public int MarketAnchorMinutes { get; set; } = 5;

        public bool UseFullDayMarketMovement { get; set; }

        /// <summary>
        /// Explicit opt-in for the leaky full-day touched-range ablation.
        /// UseFullDayMarketMovement is ignored unless this is also true.
        /// </summary>
        public bool AllowFullDayMarketMovementAblation { get; set; }

        public double RecencyHalfLifeDays { get; set; }

        public int RaceBatchSize { get; set; } = 128;

        public int Seed { get; set; } = 42;

        public int SeedCount { get; set; } = 4;

        public int EnsembleSize { get; set; } = 3;

        /// <summary>
        /// How seed-ensemble members are combined: "Arithmetic" averages
        /// probabilities within the race (the default base), "Geometric"
        /// averages log-probabilities.
        /// </summary>
        public string EnsembleCombination { get; set; } = "Arithmetic";

        public int MarketBlindEnsembleMembers { get; set; }

        public bool LightGbmEnsembleMember { get; set; }

        public int LightGbmIterations { get; set; } = 200;

        public bool RequireMarketEdge { get; set; } = true;

        public float L2WeightDecay { get; set; } = 0.0015f;

        /// <summary>
        /// Hidden-layer normalisation used by new RaceSoftmax fits. Off by
        /// default so existing artifacts and the baseline training path are
        /// unchanged; inference reads the same flag from the artifact.
        /// </summary>
        public bool LayerNormalization { get; set; }

        /// <summary>
        /// Adds identity shortcuts between hidden layers of equal width for
        /// newly trained RaceSoftmax models. Off by default.
        /// </summary>
        public bool ResidualConnections { get; set; }

        /// <summary>
        /// Learning-rate schedule for RaceSoftmax training: "constant"
        /// (historical behaviour) or "cosine" (decays to
        /// MinimumLearningRateFactor * LearningRate over the epoch budget).
        /// </summary>
        public string LearningRateSchedule { get; set; } = "constant";

        /// <summary>
        /// Floor of the cosine learning-rate schedule as a fraction of the
        /// initial LearningRate (0.05 = 5%).
        /// </summary>
        public float MinimumLearningRateFactor { get; set; } = 0.05f;

        public int EarlyStoppingPatience { get; set; } = 8;

        public int EvaluationFrequency { get; set; } = 1;

        /// <summary>
        /// Diagnostic trailing-epoch weight-average (SWA-style) evaluation for
        /// RaceSoftmax training. When greater than zero, the trainer also scores
        /// the equal-weight average of the last N completed epoch snapshots on
        /// dev and reports those metrics alongside the normal best-epoch result.
        /// Diagnostic only: the persisted model and primary metrics still come
        /// from the normal best-epoch path. 0 disables the extra evaluation.
        /// </summary>
        public int SwaEpochs { get; set; }

        public int LiveStateCacheMinutes { get; set; } = 60;

        /// <summary>
        /// How many days of completed races are replayed when warming the live
        /// feature state used by Day Report / live scoring. 0 replays all
        /// history. A bounded window keeps the first live race responsive; the
        /// default covers the longest rolling feature windows (about 3 years).
        /// </summary>
        [Range(0, 36_500)]
        public int LiveStateLookbackDays { get; set; } = 1_095;

        public bool BatchPrefetch { get; set; }

        public bool ProfileTraining { get; set; }

        public int MaxParallelTrials { get; set; } = 1;

        public bool? EnablePaceFeatures { get; set; } = true;

        public string? ModelDirectory { get; set; } = string.Empty;

        // Top-level (non-section) keys read by trainer/controller/simulator.
        public double WinRateAlpha { get; set; } = 1.0;

        public double WinRateBeta { get; set; } = 9.0;

        public static TrainingOptions Bind(IConfiguration configuration)
        {
            var options = configuration.GetSection("Training").Get<TrainingOptions>()
                          ?? new TrainingOptions();
            options.WinRateAlpha = configuration.GetValue<double?>("WinRateAlpha") ?? options.WinRateAlpha;
            options.WinRateBeta = configuration.GetValue<double?>("WinRateBeta") ?? options.WinRateBeta;
            return options;
        }

        public IEnumerable<string> Validate()
        {
            var results = new List<ValidationResult>();
            Validator.TryValidateObject(this, new ValidationContext(this), results, validateAllProperties: true);
            if (DevFraction + TestFraction >= 1.0)
            {
                results.Add(new ValidationResult("DevFraction + TestFraction must be less than 1."));
            }

            return results.Select(result => result.ErrorMessage ?? "Invalid training option.");
        }
    }

    /// <summary>Strongly-typed <c>Betting</c> section. See <see cref="TrainingOptions"/>.</summary>
    public sealed class BettingOptions
    {
        public decimal Bankroll { get; set; } = 100m;

        public decimal? MaxKellyFraction { get; set; } = 0.10m;

        /// <summary>
        /// Fraction of full Kelly to stake when Kelly staking is selected.
        /// Quarter-Kelly (0.25) is the usual choice when the win probability
        /// is an estimate rather than a known edge (Baker &amp; McHale, 2013;
        /// Metel, 2018); full Kelly overbets and increases drawdown risk.
        /// </summary>
        [Range(0, 1)]
        public decimal KellyMultiplier { get; set; } = 0.25m;

        [Range(0, 1)]
        public decimal CommissionRate { get; set; } = 0.02m;

        public bool EnableSnapshotScheduler { get; set; }

        /// <summary>
        /// Explicit opt-in required before any job may click Betfair back
        /// buttons. Market snapshot scans never place bets regardless of this
        /// setting.
        /// </summary>
        public bool AllowAutomatedBetExecution { get; set; }

        public int SnapshotIntervalMinutes { get; set; } = 10;

        public int SnapshotStartHour { get; set; } = 11;

        public int SnapshotEndHour { get; set; } = 22;

        public static BettingOptions Bind(IConfiguration configuration)
            => configuration.GetSection("Betting").Get<BettingOptions>() ?? new BettingOptions();
    }

    /// <summary>Strongly-typed <c>Weather</c> section. See <see cref="TrainingOptions"/>.</summary>
    public sealed class WeatherOptions
    {
        public bool Enabled { get; set; } = true;

        public string ArchiveBaseUrl { get; set; } = "https://archive-api.open-meteo.com/v1/archive";

        public string ForecastBaseUrl { get; set; } = "https://api.open-meteo.com/v1/forecast";

        /// <summary>
        /// Open-Meteo Historical Forecast API. Unlike the ERA5 archive this
        /// stores archived operational forecast runs, removing the
        /// live-forecast-versus-reanalysis train/serve mismatch for recent
        /// seasons (available from roughly 2022).
        /// </summary>
        public string ForecastArchiveBaseUrl { get; set; } = "https://historical-forecast-api.open-meteo.com/v1/forecast";

        public bool UseForecastArchive { get; set; } = true;

        public DateTime ForecastArchiveFrom { get; set; } = new DateTime(2022, 1, 1);

        public int RequestTimeoutSeconds { get; set; } = 30;

        public int PastDays { get; set; } = 14;

        public int ForecastDays { get; set; } = 16;

        public int LookbackDays { get; set; } = 20;

        public static WeatherOptions Bind(IConfiguration configuration)
            => configuration.GetSection("Weather").Get<WeatherOptions>() ?? new WeatherOptions();
    }
}
