using System;
using System.Collections.Generic;
using System.Linq;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Independently switchable blocks of model features. <see cref="Default"/>
    /// is the schema used when no explicit Training:FeatureBlocks setting is
    /// present; the remaining blocks can still be added or removed individually.
    /// </summary>
    [Flags]
    public enum FeatureBlocks
    {
        None = 0,
        Pace = 1 << 0,
        TrainerForm = 1 << 1,
        MarketMovement = 1 << 2,
        WeatherBalance = 1 << 3,
        RaceContext = 1 << 4,
        FormContext = 1 << 5,
        PriceData = 1 << 6,
        WeatherExtended = 1 << 7,
        TrackGeometry = 1 << 8,
        DeepForm = 1 << 9,
        MarketLiquidity = 1 << 10,
        Sectionals = 1 << 11,
        Breeding = 1 << 12,
        BeatenLengths = 1 << 13,
        Racecard = 1 << 14,
        MarketMovementDetail = 1 << 15,
        OverseasForm = 1 << 16,
        /// <summary>
        /// Explicit pace-scenario interactions: how a runner's own pace style
        /// fits the projected field pace shape (lone speed, contested lead,
        /// pace pressure, draw and distance change). Built only from prior-run
        /// pace history and pre-race field context.
        /// </summary>
        PaceScenario = 1 << 17,
        /// <summary>
        /// Prior-run trouble-in-running and jumping-error flags parsed from
        /// race comments, aggregated as rolling rates/last-run indicators.
        /// The current race's own comment is only used to update history.
        /// </summary>
        TroubleInRunning = 1 << 18,
        /// <summary>
        /// Market-adjusted trainer, jockey and trainer-jockey skill: actual
        /// wins versus expected wins from each prior runner's pre-off no-vig
        /// probability, with Bayesian shrinkage and rolling 90d/1y/3y windows.
        /// </summary>
        MarketAdjustedConnections = 1 << 19,
        /// <summary>
        /// Timestamped Betfair order-book features from live/historical
        /// listMarketBook snapshots: spread, depth imbalance, volume-weighted
        /// price, matched-volume acceleration and liquidity-adjusted steam.
        /// </summary>
        MarketBook = 1 << 20,
        /// <summary>
        /// Multi-bookmaker odds panel: no-vig consensus, price dispersion,
        /// best available price, bookmaker count and move timing.
        /// </summary>
        BookmakerOddsPanel = 1 << 21,
        /// <summary>
        /// Independent pre-race ratings (Timeform stars / 1-2-3 ranking from
        /// Sporting Life racecards and imported rating/speed figures).
        /// </summary>
        IndependentRatings = 1 << 22,
        /// <summary>
        /// Trip/context-adjusted per-run performance rating from finish
        /// position, beaten lengths, closing sectionals, pace shape,
        /// trouble/hard-luck flags, class, going, weight and draw. Only the
        /// horse's prior runs enter its rolling best/average/trend/consistency
        /// features; the current race's rating is committed afterwards.
        /// </summary>
        TripAdjustedPerformance = 1 << 23,
        /// <summary>
        /// Race-strength and collateral form: strength of the fields a horse
        /// has previously contested, plus how rivals from those races
        /// performed on their next start. Only prior races and rival results
        /// known before the target race enter the feature vector.
        /// </summary>
        CollateralForm = 1 << 24,
        /// <summary>
        /// Course-specific going response learned from prior races: shrunk
        /// residual versus the global weather-implied going, recent residual,
        /// volatility, and a shrunk regression of official going on the
        /// weather-implied index for each course/surface.
        /// </summary>
        CourseGoingResponse = 1 << 25,
        /// <summary>
        /// Jockey pace-style tendencies from prior rides plus equipment /
        /// trainer-intent signals (headgear transitions, trainer-specific
        /// first-time headgear and 60+ day layoff records, jockey retention).
        /// </summary>
        JockeyEquipmentIntent = 1 << 26,
        Default = Pace
            | MarketMovement
            | RaceContext
            | PriceData
            | TrackGeometry
            | Sectionals
            | Breeding
            | PaceScenario
            | OverseasForm
            | TroubleInRunning
            | MarketAdjustedConnections
            | CollateralForm
            | CourseGoingResponse,
    }

    public static class FeatureBlockNames
    {
        /// <summary>
        /// Union of every individually selectable feature block. Kept in one
        /// place so <c>all</c>, <see cref="IndividualBlocks"/> and tests cannot
        /// drift apart when a new block is added.
        /// </summary>
        public const FeatureBlocks All =
            FeatureBlocks.Pace
            | FeatureBlocks.TrainerForm
            | FeatureBlocks.MarketMovement
            | FeatureBlocks.WeatherBalance
            | FeatureBlocks.RaceContext
            | FeatureBlocks.FormContext
            | FeatureBlocks.PriceData
            | FeatureBlocks.WeatherExtended
            | FeatureBlocks.TrackGeometry
            | FeatureBlocks.DeepForm
            | FeatureBlocks.MarketLiquidity
            | FeatureBlocks.Sectionals
            | FeatureBlocks.Breeding
            | FeatureBlocks.BeatenLengths
            | FeatureBlocks.Racecard
            | FeatureBlocks.OverseasForm
            | FeatureBlocks.MarketMovementDetail
            | FeatureBlocks.PaceScenario
            | FeatureBlocks.TroubleInRunning
            | FeatureBlocks.MarketAdjustedConnections
            | FeatureBlocks.MarketBook
            | FeatureBlocks.BookmakerOddsPanel
            | FeatureBlocks.IndependentRatings
            | FeatureBlocks.TripAdjustedPerformance
            | FeatureBlocks.CollateralForm
            | FeatureBlocks.CourseGoingResponse
            | FeatureBlocks.JockeyEquipmentIntent;

        public static FeatureBlocks Parse(string? value, FeatureBlocks fallback = FeatureBlocks.Default)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }

            var blocks = FeatureBlocks.None;
            var names = value.Split(
                new[] { ',', ';', '|', ' ', '\t' },
                StringSplitOptions.RemoveEmptyEntries);

            foreach (var rawName in names)
            {
                var name = rawName.Trim();
                if (name.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    return FeatureBlocks.None;
                }

                if (name.Equals("default", StringComparison.OrdinalIgnoreCase))
                {
                    return FeatureBlocks.Default;
                }

                if (name.Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    return All;
                }

                var parsed = name.ToLowerInvariant() switch
                {
                    "pace" or "runstyle" => FeatureBlocks.Pace,
                    "trainer" or "trainerform" or "trainerage" or "age" => FeatureBlocks.TrainerForm,
                    "market" or "marketmovement" or "pricemovement" => FeatureBlocks.MarketMovement,
                    "weather" or "weatherbalance" => FeatureBlocks.WeatherBalance,
                    "race" or "racecontext" or "course" => FeatureBlocks.RaceContext,
                    "pricedata" or "rating" or "ratings" or "weight" or "purse" or "headgear" => FeatureBlocks.PriceData,
                    "weatherextended" or "soil" or "soilmoisture" or "climate" or "wind" => FeatureBlocks.WeatherExtended,
                    "track" or "trackgeometry" or "geometry" or "festival" => FeatureBlocks.TrackGeometry,
                    "deepform" or "headtohead" or "h2h" or "peak" or "bounce" or "secondup" => FeatureBlocks.DeepForm,
                    "marketliquidity" or "liquidity" or "betfair" or "betfairsp" or "bsp" or "volume" or "tradedvolume" => FeatureBlocks.MarketLiquidity,
                    "sectionals" or "sectional" or "sectionaltimes" or "raceiq" or "splits" => FeatureBlocks.Sectionals,
                    "breeding" or "pedigree" or "sire" or "dam" or "damsire" => FeatureBlocks.Breeding,
                    "beatenlengths" or "beaten" or "margin" or "margins" or "btn" => FeatureBlocks.BeatenLengths,
                    "racecard" or "declarations" or "officialconditions" or "bha" => FeatureBlocks.Racecard,
                    "overseasform" or "overseas" or "foreignform" or "foreign" or "internationalform" => FeatureBlocks.OverseasForm,
                    "marketmovementdetail" or "marketmovementdrift" or "marketdrift" or "marketmovementextended" => FeatureBlocks.MarketMovementDetail,
                    "pacescenario" or "pacescenarios" or "paceinteraction" or "paceinteractions" or "pacefit" => FeatureBlocks.PaceScenario,
                    "trouble" or "troubleinrunning" or "troubleflags" or "hardluck" or "luck" => FeatureBlocks.TroubleInRunning,
                    "marketadjustedconnections" or "marketadjusted" or "connections" or "connection" or "connectionskill" or "marketconnectionskill" or "ae" => FeatureBlocks.MarketAdjustedConnections,
                    "marketbook" or "orderbook" or "orderbookdepth" or "depth" or "book" or "betfairbook" or "bookimbalance" or "imbalance" => FeatureBlocks.MarketBook,
                    "bookmakeroddspanel" or "bookmakerodds" or "odds panel" or "oddspanel" or "multibookmaker" or "multibook" or "consensus" => FeatureBlocks.BookmakerOddsPanel,
                    "independentratings" or "independentrating" or "timeform" or "speedfigures" or "ratingspanel" or "externalratings" => FeatureBlocks.IndependentRatings,
                    "tripadjustedperformance" or "tripadjusted" or "performance" or "performancerating" or "triprating" or "trip" or "contextadjusted" => FeatureBlocks.TripAdjustedPerformance,
                    "collateralform" or "collateral" or "racestrength" or "race-strength" or "raceformstrength" or "formstrength" => FeatureBlocks.CollateralForm,
                    "coursegoingresponse" or "coursegoing" or "goingresponse" or "courseresponse" => FeatureBlocks.CourseGoingResponse,
                    "jockeyequipmentintent" or "jockeyequipment" or "jockeyintent" or "jockeystyle" or "equipmentintent" or "equipment" or "intent" => FeatureBlocks.JockeyEquipmentIntent,
                    "form" or "formcontext" => FeatureBlocks.FormContext,
                    _ => FeatureBlocks.None
                };

                if (parsed == FeatureBlocks.None)
                {
                    throw new ArgumentException(
                        $"Unknown feature block '{rawName}'. Valid blocks: " +
                        string.Join(", ", AllBlockNames()) + ", none, default, all.",
                        nameof(value));
                }

                blocks |= parsed;
            }

            return blocks;
        }

        private static IEnumerable<string> AllBlockNames()
        {
            foreach (var block in IndividualBlocks())
            {
                yield return Format(block);
            }
        }

        public static string Format(FeatureBlocks blocks)
        {
            if (blocks == FeatureBlocks.None)
            {
                return "None";
            }

            var names = new List<string>();
            if (blocks.HasFlag(FeatureBlocks.Pace)) names.Add("Pace");
            if (blocks.HasFlag(FeatureBlocks.TrainerForm)) names.Add("TrainerForm");
            if (blocks.HasFlag(FeatureBlocks.MarketMovement)) names.Add("MarketMovement");
            if (blocks.HasFlag(FeatureBlocks.WeatherBalance)) names.Add("WeatherBalance");
            if (blocks.HasFlag(FeatureBlocks.RaceContext)) names.Add("RaceContext");
            if (blocks.HasFlag(FeatureBlocks.FormContext)) names.Add("FormContext");
            if (blocks.HasFlag(FeatureBlocks.PriceData)) names.Add("PriceData");
            if (blocks.HasFlag(FeatureBlocks.WeatherExtended)) names.Add("WeatherExtended");
            if (blocks.HasFlag(FeatureBlocks.TrackGeometry)) names.Add("TrackGeometry");
            if (blocks.HasFlag(FeatureBlocks.DeepForm)) names.Add("DeepForm");
            if (blocks.HasFlag(FeatureBlocks.MarketLiquidity)) names.Add("MarketLiquidity");
            if (blocks.HasFlag(FeatureBlocks.Sectionals)) names.Add("Sectionals");
            if (blocks.HasFlag(FeatureBlocks.Breeding)) names.Add("Breeding");
            if (blocks.HasFlag(FeatureBlocks.BeatenLengths)) names.Add("BeatenLengths");
            if (blocks.HasFlag(FeatureBlocks.Racecard)) names.Add("Racecard");
            if (blocks.HasFlag(FeatureBlocks.OverseasForm)) names.Add("OverseasForm");
            if (blocks.HasFlag(FeatureBlocks.MarketMovementDetail)) names.Add("MarketMovementDetail");
            if (blocks.HasFlag(FeatureBlocks.PaceScenario)) names.Add("PaceScenario");
            if (blocks.HasFlag(FeatureBlocks.TroubleInRunning)) names.Add("TroubleInRunning");
            if (blocks.HasFlag(FeatureBlocks.MarketAdjustedConnections)) names.Add("MarketAdjustedConnections");
            if (blocks.HasFlag(FeatureBlocks.MarketBook)) names.Add("MarketBook");
            if (blocks.HasFlag(FeatureBlocks.BookmakerOddsPanel)) names.Add("BookmakerOddsPanel");
            if (blocks.HasFlag(FeatureBlocks.IndependentRatings)) names.Add("IndependentRatings");
            if (blocks.HasFlag(FeatureBlocks.TripAdjustedPerformance)) names.Add("TripAdjustedPerformance");
            if (blocks.HasFlag(FeatureBlocks.CollateralForm)) names.Add("CollateralForm");
            if (blocks.HasFlag(FeatureBlocks.CourseGoingResponse)) names.Add("CourseGoingResponse");
            if (blocks.HasFlag(FeatureBlocks.JockeyEquipmentIntent)) names.Add("JockeyEquipmentIntent");
            return string.Join(",", names);
        }

        public static IEnumerable<FeatureBlocks> IndividualBlocks()
        {
            yield return FeatureBlocks.Pace;
            yield return FeatureBlocks.TrainerForm;
            yield return FeatureBlocks.MarketMovement;
            yield return FeatureBlocks.WeatherBalance;
            yield return FeatureBlocks.RaceContext;
            yield return FeatureBlocks.FormContext;
            yield return FeatureBlocks.PriceData;
            yield return FeatureBlocks.WeatherExtended;
            yield return FeatureBlocks.TrackGeometry;
            yield return FeatureBlocks.DeepForm;
            yield return FeatureBlocks.MarketLiquidity;
            yield return FeatureBlocks.Sectionals;
            yield return FeatureBlocks.Breeding;
            yield return FeatureBlocks.BeatenLengths;
            yield return FeatureBlocks.Racecard;
            yield return FeatureBlocks.OverseasForm;
            yield return FeatureBlocks.MarketMovementDetail;
            yield return FeatureBlocks.PaceScenario;
            yield return FeatureBlocks.TroubleInRunning;
            yield return FeatureBlocks.MarketAdjustedConnections;
            yield return FeatureBlocks.MarketBook;
            yield return FeatureBlocks.BookmakerOddsPanel;
            yield return FeatureBlocks.IndependentRatings;
            yield return FeatureBlocks.TripAdjustedPerformance;
            yield return FeatureBlocks.CollateralForm;
            yield return FeatureBlocks.CourseGoingResponse;
            yield return FeatureBlocks.JockeyEquipmentIntent;
        }
    }

    /// <summary>
    /// Stable feature names for each block. Keeping the list in one
    /// place means the schema builder, live feature writer and benchmark
    /// report cannot drift apart.
    /// </summary>
    public static class FeatureBlockCatalog
    {
        public static readonly string[] TrainerForm =
        {
            "TrainerWinRate",
            "TrainerWinRateRecentDays",
            "TrainerWinRateLast50",
            "TrainerSurfaceWinRate",
            "TrainerSurfaceAvgNorm",
            "LastTrainerSurfaceNormPos",
            "TrainerGoingWinRate",
            "TrainerGoingAvgNorm",
            "LastTrainerGoingNormPos",
            "TrainerDistanceBucketWinRate",
            "TrainerDistanceBucketAvgNorm",
            "LastTrainerDistanceBucketNormPos",
            "TrainerCourseWinRate",
            "TrainerClassWinRate",
            "TrainerClassAvgNorm",
            "LastTrainerClassNormPos",
            "TrainerJockeyWinRate",
            "TrainerJockeySurfaceWinRate",
            "Age",
            "AgeRelative",
            "AgeProgression"
        };

        // The Sporting Life historical_odds series now populates both sides of
        // the pre-off range, so the block carries drift, range position and
        // explicit presence flags.
        public static readonly string[] MarketMovement =
        {
            "MarketMoveOpeningToLowLog",
            "MarketMoveOpeningToHighLog",
            "MarketMoveOpeningMinusLow",
            "MarketMoveShortenedFlag",
            "MarketMoveOpeningRankRelative",
            "MarketMoveRangeLog",
            "MarketMoveOpeningInRange",
            "MarketMoveBackedFlag",
            "MarketMoveDriftFlag",
            "MarketMoveOpeningMissing",
            "MarketMoveLowMissing",
            "MarketMoveHighMissing",
            "MarketMoveOpeningToAnchorLog",
            "MarketMoveOpeningToAnchorProbDelta",
            "MarketMoveOpeningToAnchorRankRelative",
            "MarketMoveOpeningToAnchorMinusFieldMean",
            "MarketMoveOpeningToAnchorFieldMean",
            "MarketMoveOpeningToAnchorRankChange",
            "MarketMovePriceMissing",
            "MarketMoveProbDeltaMissing",
            "MarketMoveRankChangeMissing",
            "MarketMoveBfPositionInRange",
            "MarketMoveBfRangeLog",
            "MarketMoveBfAnchorVsMidLog",
            "MarketMoveBfPositionMinusFieldMean",
            "MarketMoveBfMissing",
            "MarketMoveT60ToDecisionLog",
            "MarketMoveT30ToDecisionLog",
            "MarketMoveT15ToDecisionLog",
            "MarketMoveT60ToT30Log",
            "MarketMoveT30ToT15Log",
            "MarketMoveT60ToDecisionRankRelative",
            "MarketMoveT60ToDecisionMinusFieldMean",
            "MarketMoveT30ToDecisionRankRelative",
            "MarketMoveT30ToDecisionMinusFieldMean",
            "MarketMoveT60Missing",
            "MarketMoveT30Missing",
            "MarketMoveT15Missing"
        };

        public static readonly string[] WeatherBalance =
        {
            "WeatherBalance7dMm",
            "WeatherBalance3dMm",
            "WeatherBalanceRainEt0Ratio7",
            "WeatherBalanceRainAccel7",
            "WeatherBalanceDryness7",
            "WeatherBalanceRain1dShare"
        };

        public static readonly string[] RaceContext =
        {
            "RaceContextDrawBiasGoing",
            "RaceContextMeetingDay",
            "RaceContextMeetingRaceIndex"
        };

        // String/categorical members are discovered by the metadata
        // accumulator because they need a category map.
        public static readonly string[] RaceContextCategorical =
        {
            "RaceContextCourse",
            "RaceContextCourseDistance"
        };

        public static readonly string[] PriceData =
        {
            "OfficialRating",
            "OfficialRatingRelative",
            "OfficialRatingMissing",
            "RatingDiffFromField",
            "OfficialRatingVsFieldMax",
            "OfficialRatingRankRelative",
            "FieldRatingMean",
            "FieldRatingMax",
            "FieldRatingMin",
            "FieldRatingRange",
            "FieldRatingStdDev",
            "FieldRatingTop3Mean",
            "FieldRatingKnownCount",
            "FieldRatingCoverage",
            "WeightLbs",
            "WeightDiffFromMean",
            "WeightMissing",
            "IsTopWeight",
            "IsBottomWeight",
            "WeightChangeFromLast",
            "PurseLevel",
            "PurseLog",
            "HeadgearFlag",
            "HeadgearFirstTime",
            "MedicationFlag"
        };

        public static readonly string[] WeatherExtended =
        {
            "WeatherSoilMoisture",
            "WeatherSoilMoistureDeep",
            "WeatherSoilMoistureAnomaly",
            "WeatherRainAnomaly14d",
            "WeatherWindDirectionDegrees",
            "WeatherWindDirectionSin",
            "WeatherWindDirectionCos",
            "WeatherHumidity",
            "WeatherDewPointC",
            "WeatherFrostDaysPrev7",
            "WeatherRainHoursPrev1"
        };

        public static readonly string[] TrackGeometry =
        {
            "TrackGeometryKnown",
            "TrackGeometryLeftHanded",
            "TrackGeometryRightHanded",
            "TrackGeometryStraight",
            "TrackGeometryRunInNormalized",
            "TrackGeometryFestivalRace",
            "TrackGeometryFestivalMeeting"
        };

        /// <summary>
        /// Features that were deliberately pruned from the DeepForm block.
        /// They remain here as a guard because block membership is otherwise
        /// prefix-based; keeping the retired names explicit prevents a stale
        /// feature writer or an old branch from silently re-introducing them.
        /// </summary>
        public static readonly HashSet<string> RetiredDeepFormFeatures =
            new(StringComparer.OrdinalIgnoreCase)
            {
                "DeepFormPeakSpeedRatio",
                "DeepFormLastRunSpeedRatio",
                "DeepFormH2HStarts"
            };

        /// <summary>
        /// Exact-zero columns retired from the default training schema. These
        /// had no first-layer weight in the saved model and are either
        /// structurally missing or duplicated. Near-dead but potentially
        /// useful columns are deliberately kept.
        /// </summary>
        public static readonly HashSet<string> RetiredFeatureNames =
            new(StringComparer.OrdinalIgnoreCase)
            {
                // Exact zero first-layer weight in the saved model.
                "MarketMoveOpeningToLowLog",
                "MarketMoveOpeningToHighLog",
                "MarketMoveOpeningMinusLow",
                "MarketMoveShortenedFlag",
                "MarketMoveRangeLog",
                "MarketMoveOpeningInRange",
                "MarketMoveBackedFlag",
                "MarketMoveDriftFlag",
                "MarketMoveLowMissing",
                "MarketMoveHighMissing",
                "MedicationFlag",
                "MarketProbGapToLeader"
            };

        /// <summary>
        /// Retired market-movement features that an explicit
        /// MarketMovementDetail feature block can re-enable for evaluation.
        /// </summary>
        public static readonly string[] MarketMovementDetail =
        {
            "MarketMoveOpeningToLowLog",
            "MarketMoveOpeningToHighLog",
            "MarketMoveOpeningMinusLow",
            "MarketMoveShortenedFlag",
            "MarketMoveRangeLog",
            "MarketMoveOpeningInRange",
            "MarketMoveBackedFlag",
            "MarketMoveDriftFlag",
            "MarketMoveLowMissing",
            "MarketMoveHighMissing"
        };

        public static bool IsRetired(string key) =>
            RetiredFeatureNames.Contains(key) ||
            RetiredDeepFormFeatures.Contains(key);

        public static readonly string[] DeepForm =
        {
            "DeepFormSecondUpAfterLayoff",
            "DeepFormBounceFlag",
            "DeepFormH2HWins",
            "DeepFormH2HWinRate",
            "DeepFormH2HNormPos"
        };

        // BSP itself is stored on RunnerResult but deliberately excluded from
        // the model: it is only known at the off. These are the pre-off
        // liquidity and exchange price-range features.
        public static readonly string[] MarketLiquidity =
        {
            "BetfairMarketMatchedLog",
            "BetfairPreOffRangeLog",
            "BetfairProjectedSPLog",
            "BetfairLiquidityMissing",
            "BetfairExchangeRangeMissing",
            "BetfairProjectedSPMissing"
        };

        // Sectional times are post-race information. Only a horse's prior
        // sectionals enter the feature vector; the current race's splits are
        // used exclusively to advance the rolling state.
        public static readonly string[] Sectionals =
        {
            "SectionalHasHistory",
            "SectionalStarts",
            "SectionalLastFinishSpeedPct",
            "SectionalAvgFinishSpeedPctLast3",
            "SectionalAvgFinishSpeedPctLast5",
            "SectionalBestFinishSpeedPctLast5",
            "SectionalFinishSpeedTrendLast5",
            "SectionalLast3FSecondsLast",
            "SectionalAvgLast3FSecondsLast5",
            "SectionalLast3FPercentileLast",
            "SectionalAvgLast3FPercentileLast3",
            "SectionalAvgLast3FPercentileLast5",
            "SectionalBestLast3FPercentileLast5",
            "SectionalClosingRankNormLast",
            "SectionalAvgClosingRankNormLast5",
            "SectionalEarlyRankNormLast",
            "SectionalAvgEarlyRankNormLast5",
            "SectionalPaceStyleLast",
            "SectionalAvgPaceStyleLast5",
            "SectionalFieldKnownCount",
            "SectionalFieldAvgFinishSpeedPct",
            "SectionalFieldMaxFinishSpeedPct",
            "SectionalFieldMinFinishSpeedPct",
            "SectionalOwnFinishSpeedMinusFieldMean",
            "SectionalFieldAvgLast3FPercentile",
            "SectionalFieldMaxLast3FPercentile",
            "SectionalFieldMinLast3FPercentile",
            "SectionalOwnLast3FPercentileMinusFieldMean",
            "SectionalFieldAvgClosingRankNorm",
            "SectionalOwnClosingRankMinusFieldMean",
            "SectionalFieldAvgPaceStyle",
            "SectionalOwnPaceStyleMinusFieldMean",
            "SectionalFinishSpeedRankRelative",
            "SectionalLast3FPercentileRankRelative",
            "SectionalClosingRankRankRelative"
        };

        // The raw sire/dam/damsire identifiers are excluded from the feature
        // schema; these are the rolling progeny statistics built from them.
        public static readonly string[] Breeding =
        {
            "PedigreeKnown",
            "PedigreeSireStarts",
            "PedigreeSireWinRate",
            "PedigreeSireAvgNormPos",
            "PedigreeSireLastNormPos",
            "PedigreeSireSurfaceStarts",
            "PedigreeSireSurfaceWinRate",
            "PedigreeSireGoingStarts",
            "PedigreeSireGoingWinRate",
            "PedigreeSireDistanceStarts",
            "PedigreeSireDistanceWinRate",
            "PedigreeDamStarts",
            "PedigreeDamWinRate",
            "PedigreeDamAvgNormPos",
            "PedigreeDamLastNormPos",
            "PedigreeDamSireStarts",
            "PedigreeDamSireWinRate",
            "PedigreeDamSireAvgNormPos",
            "PedigreeSireWinRateRankRelative",
            "PedigreeDamWinRateRankRelative",
            "PedigreeFieldKnownCount",
            "PedigreeFieldSireWinRateMean",
            "PedigreeOwnSireWinRateMinusFieldMean",
            "PedigreeFieldDamWinRateMean",
            "PedigreeOwnDamWinRateMinusFieldMean"
        };

        public static readonly string[] FormContext =
        {
            "FormLastRunNonFinisher",
            "FormNonFinishRateLast5",
            "FormNonFinishRateLast10",
            "FormCompletedStarts",
            "FormAvgNormPosCompletedLast5",
            "FormHasCompletedHistory",
            "FormAvgDaysBetweenRuns",
            "FormLayoffVsTypical",
            "FormIsSecondCareerStart",
            "FormJockeyChanged",
            "FormJockeyWinRateDelta",
            "FormTrainerChanged",
            "FormTrainerWinRateDelta",
            "FormLastRunSameGoing",
            "FormLastRunSameCourse",
            "FormLastRunSameDistance",
            "FormClassDrop",
            "FormClassRise",
            "FormBestClassWon",
            "FormClassVsBestWon",
            "FormLastRunWasWin",
            "FormLastRunPlaced"
        };

        // Beaten lengths are post-race information, so only a horse's prior
        // margins enter the feature vector. A win is stored as zero lengths
        // beaten rather than missing, which lets the rolling averages treat it
        // as the best possible result.
        public static readonly string[] BeatenLengths =
        {
            "BeatenLengthsHasHistory",
            "BeatenLengthsStarts",
            "BeatenLengthsLast",
            "BeatenLengthsAvgLast3",
            "BeatenLengthsAvgLast5",
            "BeatenLengthsBestLast5",
            "BeatenLengthsWorstLast5",
            "BeatenLengthsTrendLast5",
            "BeatenLengthsLastPerFurlong",
            "BeatenLengthsAvgPerFurlongLast5",
            "BeatenLengthsAvgLast5RankRelative",
            "BeatenLengthsFieldKnownCount",
            "BeatenLengthsFieldAvgLast5",
            "BeatenLengthsOwnMinusFieldMean"
        };

        public static readonly string[] Racecard =
        {
            "RacecardHasSnapshot",
            "RacecardHasRunnerSnapshot",
            "RacecardNonRunnerCount",
            "RacecardNonRunnerFraction",
            "RacecardDeclaredFieldSize",
            "RacecardGoingStick",
            "RacecardHasGoingStick",
            "RacecardDistanceChangeYards",
            "RacecardDistanceChangedFlag",
            "RacecardTrackConditionInPlaces",
            "RacecardJockeyClaimLbs",
            "RacecardPenaltyLbs",
            "RacecardWindSurgeryFirstRun",
            "RacecardWeightDeltaVsResult",
            "RacecardRatingDeltaVsResult"
        };

        // Overseas form is opt-in so the default model remains a purely
        // UK/Ireland-trained baseline. Raw foreign class/rating values are
        // deliberately absent because they are not comparable across
        // jurisdictions; only normalised form, surface, distance, going-band
        // and race-type summaries are exposed.
        public static readonly string[] PaceScenario =
        {
            "PaceScenarioFrontRunLoneSpeed",
            "PaceScenarioFrontRunContested",
            "PaceScenarioFrontRunPressure",
            "PaceScenarioFrontRunDrawBias",
            "PaceScenarioFrontRunDistanceChange",
            "PaceScenarioFrontRunKeen",
            "PaceScenarioProminentPressure",
            "PaceScenarioProminentContested",
            "PaceScenarioHeldUpPressure",
            "PaceScenarioHeldUpContested",
            "PaceScenarioHeldUpLoneSpeed"
        };

        public static readonly string[] TroubleInRunning =
        {
            "TroubleHasHistory",
            "TroubleLastRun",
            "TroubleRateLast5",
            "TroubleRateLast10",
            "TroubleStartsLast5",
            "TroubleStartsLast10",
            "TroubleHardLuckLastRun",
            "TroubleHardLuckRateLast5",
            "TroubleJumpErrorLastRun",
            "TroubleJumpErrorRateLast5",
            "TroubleJumpErrorRateLast10"
        };

        public static readonly string[] OverseasForm =
        {
            "OverseasHasHistory",
            "OverseasStarts",
            "OverseasCompletedStarts",
            "OverseasWins",
            "OverseasWinRate",
            "OverseasPlacedRate",
            "OverseasAvgNormPos",
            "OverseasLastNormPos",
            "OverseasDaysSinceLastRun",
            "OverseasWinRateLast3",
            "OverseasAvgNormPosLast3",
            "OverseasWinRateLast5",
            "OverseasAvgNormPosLast5",
            "OverseasSurfaceStarts",
            "OverseasSurfaceWinRate",
            "OverseasDistanceStarts",
            "OverseasDistanceWinRate",
            "OverseasSimilarGoingStarts",
            "OverseasSimilarGoingWinRate",
            "OverseasRaceTypeStarts",
            "OverseasRaceTypeWinRate",
            "OverseasFieldKnownCount",
            "OverseasAvgNormPosRankRelative",
            "OverseasAvgNormPosMinusFieldMean"
        };

        // A/E, wins above expectation and ROI are derived from each prior
        // runner's pre-off no-vig market probability. Overall trainer, jockey
        // and trainer-jockey figures use rolling 90/365/1095-day windows;
        // split metrics are cumulative with the same shrinkage prior.
        public static readonly string[] MarketAdjustedConnections =
        {
            "MarketAdjustedTrainerAe90d",
            "MarketAdjustedTrainerAe365d",
            "MarketAdjustedTrainerAe1095d",
            "MarketAdjustedTrainerWinsAboveExpected90d",
            "MarketAdjustedTrainerWinsAboveExpected365d",
            "MarketAdjustedTrainerWinsAboveExpected1095d",
            "MarketAdjustedTrainerRoi90d",
            "MarketAdjustedTrainerRoi365d",
            "MarketAdjustedTrainerRoi1095d",
            "MarketAdjustedTrainerStarts90d",
            "MarketAdjustedTrainerStarts365d",
            "MarketAdjustedTrainerStarts1095d",
            "MarketAdjustedJockeyAe90d",
            "MarketAdjustedJockeyAe365d",
            "MarketAdjustedJockeyAe1095d",
            "MarketAdjustedJockeyWinsAboveExpected90d",
            "MarketAdjustedJockeyWinsAboveExpected365d",
            "MarketAdjustedJockeyWinsAboveExpected1095d",
            "MarketAdjustedJockeyRoi90d",
            "MarketAdjustedJockeyRoi365d",
            "MarketAdjustedJockeyRoi1095d",
            "MarketAdjustedJockeyStarts90d",
            "MarketAdjustedJockeyStarts365d",
            "MarketAdjustedJockeyStarts1095d",
            "MarketAdjustedTrainerJockeyAe90d",
            "MarketAdjustedTrainerJockeyAe365d",
            "MarketAdjustedTrainerJockeyAe1095d",
            "MarketAdjustedTrainerJockeyWinsAboveExpected90d",
            "MarketAdjustedTrainerJockeyWinsAboveExpected365d",
            "MarketAdjustedTrainerJockeyWinsAboveExpected1095d",
            "MarketAdjustedTrainerJockeyRoi90d",
            "MarketAdjustedTrainerJockeyRoi365d",
            "MarketAdjustedTrainerJockeyRoi1095d",
            "MarketAdjustedTrainerJockeyStarts90d",
            "MarketAdjustedTrainerJockeyStarts365d",
            "MarketAdjustedTrainerJockeyStarts1095d",
            "MarketAdjustedTrainerCourseAe",
            "MarketAdjustedTrainerGoingAe",
            "MarketAdjustedTrainerDistanceAe",
            "MarketAdjustedTrainerClassAe",
            "MarketAdjustedJockeyCourseAe",
            "MarketAdjustedJockeyGoingAe",
            "MarketAdjustedJockeyDistanceAe",
            "MarketAdjustedJockeyClassAe"
        };

        public static readonly string[] MarketBook =
        {
            "MarketBookHasSnapshot",
            "MarketBookHasDepth",
            "MarketBookSpread",
            "MarketBookSpreadLog",
            "MarketBookSpreadChange",
            "MarketBookImbalance",
            "MarketBookImbalanceChange",
            "MarketBookDepthBackLog",
            "MarketBookDepthLayLog",
            "MarketBookVolumeWeightedBackLog",
            "MarketBookVolumeWeightedLayLog",
            "MarketBookMatchedLog",
            "MarketBookMatchedAccel",
            "MarketBookSteam",
            "MarketBookSteamPerHour",
            "MarketBookLiquidityAdjustedSteam",
            "MarketBookExchangeRangeLog",
            "MarketBookProjectedSPLog",
            "MarketBookProjectedSPMissing",
            "MarketBookProjectedSPMoveLog",
            "MarketBookProjectedSPMoveMissing",
            "MarketBookBookPercentageGap"
        };

        public static readonly string[] BookmakerOddsPanel =
        {
            "BookmakerOddsHasPanel",
            "BookmakerOddsBookmakerCount",
            "BookmakerOddsConsensusProb",
            "BookmakerOddsConsensusLogit",
            "BookmakerOddsConsensusProbRankRelative",
            "BookmakerOddsConsensusProbMinusFieldMean",
            "BookmakerOddsBestPriceLog",
            "BookmakerOddsBestPriceEdge",
            "BookmakerOddsDispersion",
            "BookmakerOddsDispersionLog",
            "BookmakerOddsMoveLog",
            "BookmakerOddsMoveHours",
            "BookmakerOddsMoveVelocity",
            "BookmakerOddsMissing",
            "BookmakerOddsMoveMissing"
        };

        public static readonly string[] IndependentRatings =
        {
            "IndependentRatingHasSnapshot",
            "IndependentRatingTimeformStars",
            "IndependentRatingTimeformStarsFieldMean",
            "IndependentRatingTimeformStarsMinusFieldMean",
            "IndependentRatingTimeformStarsRankRelative",
            "IndependentRatingTimeform123",
            "IndependentRatingTop3Flag",
            "IndependentRatingValue",
            "IndependentRatingValueFieldMean",
            "IndependentRatingValueMinusFieldMean",
            "IndependentRatingValueRankRelative"
        };

        // The rating is computed after each race and only subsequent races read
        // it from history, so no current-race result, sectional, comment or
        // trouble flag can enter the current feature vector.
        public static readonly string[] TripAdjustedPerformance =
        {
            "TripAdjustedPerformanceHasHistory",
            "TripAdjustedPerformanceStarts",
            "TripAdjustedPerformanceLast",
            "TripAdjustedPerformanceAvgLast3",
            "TripAdjustedPerformanceAvgLast5",
            "TripAdjustedPerformanceAvgLast10",
            "TripAdjustedPerformanceBestLast3",
            "TripAdjustedPerformanceBestLast5",
            "TripAdjustedPerformanceWorstLast5",
            "TripAdjustedPerformanceTrendLast5",
            "TripAdjustedPerformanceConsistencyLast5",
            "TripAdjustedPerformanceLastMinusAvgLast5"
        };

        public static readonly string[] CollateralForm =
        {
            "CollateralFormHasHistory",
            "CollateralFormStarts",
            "CollateralFormLastRaceFieldRating",
            "CollateralFormLastRaceFieldRatingVsToday",
            "CollateralFormLastRaceOpponentCount",
            "CollateralFormLastRaceOpponentNextStarts",
            "CollateralFormLastRaceCoverage",
            "CollateralFormLastRaceOpponentNextWinRate",
            "CollateralFormLastRaceOpponentNextPlaceRate",
            "CollateralFormLastRaceOpponentNextAvgNorm",
            "CollateralFormLastRaceOpponentRatingDelta",
            "CollateralFormLast3OpponentNextWinRate",
            "CollateralFormLast3OpponentNextPlaceRate",
            "CollateralFormLast3OpponentNextAvgNorm",
            "CollateralFormLast3OpponentRatingDelta",
            "CollateralFormLast5OpponentNextWinRate",
            "CollateralFormLast5OpponentNextAvgNorm",
            "CollateralFormLast5OpponentRatingDelta",
            "CollateralFormLast5RaceFieldRating"
        };

        public static readonly string[] CourseGoingResponse =
        {
            "CourseGoingResponseHasHistory",
            "CourseGoingResponseStarts",
            "CourseGoingResponseMeanResidual",
            "CourseGoingResponseRecent3Residual",
            "CourseGoingResponseResidualStdDev",
            "CourseGoingResponseLastResidual",
            "CourseGoingResponseSurprise",
            "CourseGoingResponseSlope",
            "CourseGoingResponsePredictedGoing",
            "CourseGoingResponseSlopeSurprise",
            "CourseGoingResponseCurrentMissing"
        };

        public static readonly string[] JockeyEquipmentIntent =
        {
            "JockeyStyleHasHistory",
            "JockeyStyleStarts",
            "JockeyStyleFrontRunRate",
            "JockeyStyleProminentRate",
            "JockeyStyleHeldUpRate",
            "JockeyStyleKeenRate",
            "JockeyStyleSlowStartRate",
            "JockeyStyleAvgPaceScore",
            "JockeyStyleRecentFrontRunRate",
            "JockeyStyleRecentHeldUpRate",
            "JockeyStyleFrontRunInteraction",
            "JockeyStyleHeldUpInteraction",
            "JockeyStylePaceMismatch",
            "EquipmentIntentCurrentNonEmpty",
            "EquipmentIntentChangedFromLast",
            "EquipmentIntentAddedFromLast",
            "EquipmentIntentRemovedFromLast",
            "EquipmentIntentReturning",
            "EquipmentIntentTrainerLayoff60Starts",
            "EquipmentIntentTrainerLayoff60WinRate",
            "EquipmentIntentTrainerLayoff60PlaceRate",
            "EquipmentIntentTrainerFirstHeadgearStarts",
            "EquipmentIntentTrainerFirstHeadgearWinRate",
            "EquipmentIntentTrainerFirstHeadgearPlaceRate",
            "JockeyIntentRetainedFromLast",
            "JockeyIntentChangedFromLast"
        };
    }
}

