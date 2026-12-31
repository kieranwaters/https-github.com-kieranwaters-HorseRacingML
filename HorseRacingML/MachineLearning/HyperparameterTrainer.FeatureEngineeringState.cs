using Dapper;
using HorseRacingML.Models;
using HorseRacingML.Services;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PreparedDataset = HorseRacingML.ML.HyperparameterTrainer.TrainingDataset.PreparedDataset;
using PreparedRace = HorseRacingML.ML.HyperparameterTrainer.TrainingDataset.PreparedDataset.PreparedRace;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Chronological feature-engineering state, extracted from
    /// HyperparameterTrainer.FeatureEngineering.cs into its own file. It
    /// remains a nested type of the (partial) trainer so the unqualified
    /// references throughout both files keep working; the split is purely
    /// physical and does not change semantics.
    /// </summary>
    public partial class HyperparameterTrainer
    {
        private sealed class FeatureEngineeringState
        {
            private readonly HyperparameterTrainer _trainer;
            private readonly ISet<string>? _identifierKeys;
            private readonly IReadOnlyDictionary<int, List<OverseasFormEntry>>? _overseasFormHistory;
            private ExternalMarketFeatureLookup _externalLookup;
            // The feature blocks that this run actually needs. Historical
            // training passes Training:FeatureBlocks here; the live state uses
            // All so persisted artifacts (including older schemas) can still be
            // scored. This value is fixed for the lifetime of the state.
            private readonly FeatureBlocks _activeFeatureBlocks;
            private readonly Dictionary<int, List<HistoryEntry>> _horseHistory = new();
            private readonly Dictionary<(int courseId, string surface), CourseGoingStats> _courseGoingStats = new();
            private readonly Dictionary<int, JockeyStyleTracker> _jockeyStyleStats = new();
            private readonly Dictionary<int, TrainerIntentStats> _trainerIntentStats = new();
            // Collateral-form updates waiting for each rival's next run.
            // Registered when a race is committed and consumed on that
            // rival's next appearance, then discarded.
            private readonly Dictionary<int, List<PendingCollateralUpdate>> _pendingCollateralUpdates = new();
            private readonly Dictionary<int, RollingStat> _trainerStats = new();
            private readonly Dictionary<int, RollingStat> _jockeyStats = new();
            private readonly Dictionary<(int trainerId, int jockeyId), (int starts, int wins)> _trainerJockeyStats = new();
            // Market-adjusted connection skill (A/E, wins above expectation,
            // ROI) from prior priced starts only.
            private readonly Dictionary<int, MarketSkillHistory> _trainerMarketSkill = new();
            private readonly Dictionary<int, MarketSkillHistory> _jockeyMarketSkill = new();
            private readonly Dictionary<(int trainerId, int jockeyId), MarketSkillHistory> _trainerJockeyMarketSkill = new();
            private readonly Dictionary<(int trainerId, int courseId), MarketSkillTotals> _trainerMarketCourseStats = new();
            private readonly Dictionary<(int trainerId, string going), MarketSkillTotals> _trainerMarketGoingStats = new();
            private readonly Dictionary<(int trainerId, string bucket), MarketSkillTotals> _trainerMarketDistanceStats = new();
            private readonly Dictionary<(int trainerId, int classVal), MarketSkillTotals> _trainerMarketClassStats = new();
            private readonly Dictionary<(int jockeyId, int courseId), MarketSkillTotals> _jockeyMarketCourseStats = new();
            private readonly Dictionary<(int jockeyId, string going), MarketSkillTotals> _jockeyMarketGoingStats = new();
            private readonly Dictionary<(int jockeyId, string bucket), MarketSkillTotals> _jockeyMarketDistanceStats = new();
            private readonly Dictionary<(int jockeyId, int classVal), MarketSkillTotals> _jockeyMarketClassStats = new();
            private readonly Dictionary<(int trainerId, int jockeyId, string surface), (int starts, int wins)> _trainerJockeySurfaceStats = new();
            private readonly Dictionary<(int trainerId, int courseId), (int starts, int wins)> _trainerCourseStats = new();
            private readonly Dictionary<(int jockeyId, int courseId), (int starts, int wins)> _jockeyCourseStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _surfaceStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _goingStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _goingCourseStats = new();
            private readonly Dictionary<int, Dictionary<int, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _courseStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _ageStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _distanceBucketStats = new();
            private readonly Dictionary<(int horseId, int classVal), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _horseClassStats = new();
            private readonly Dictionary<(int trainerId, int classVal), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _trainerClassStats = new();
            private readonly Dictionary<(int jockeyId, int classVal), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _jockeyClassStats = new();
            private readonly Dictionary<(int horseId, string going, string bucket), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _goingDistanceStats = new();
            private readonly Dictionary<(int courseId, string bucket, int draw), (int starts, int wins)> _drawStats = new();
            private readonly Dictionary<(int courseId, string bucket), (int starts, int wins)> _drawBaselineStats = new();
            private readonly Dictionary<(int courseId, string bucket, string going, int draw), (int starts, int wins)> _drawGoingStats = new();
            private readonly Dictionary<(int courseId, string bucket, string going), (int starts, int wins)> _drawGoingBaselineStats = new();
            private readonly Dictionary<int, (DateTime lastDate, int meetingDay, int raceIndex)> _courseMeetingState = new();
            private readonly Dictionary<(int horseId, int opponentId), (int starts, int wins, float sumNorm)> _headToHead = new();
            private readonly Dictionary<int, (double sum, int count)> _horseDistanceAll = new();
            private readonly Dictionary<int, (double sum, int count)> _horseDistanceWins = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _trainerSurfaceStats = new();
            private readonly Dictionary<int, int> _horseLastDistance = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _trainerGoingStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _trainerDistanceStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _jockeySurfaceStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _jockeyGoingStats = new();
            private readonly Dictionary<int, Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)>> _jockeyDistanceStats = new();
            private readonly Dictionary<(int jockeyId, string going, string bucket), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _jockeyGoingDistanceStats = new();
            private readonly Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _sireStats = new(StringComparer.Ordinal);
            private readonly Dictionary<(string key, string surface), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _sireSurfaceStats = new();
            private readonly Dictionary<(string key, string going), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _sireGoingStats = new();
            private readonly Dictionary<(string key, string bucket), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _sireDistanceStats = new();
            private readonly Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _damStats = new(StringComparer.Ordinal);
            private readonly Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> _damSireStats = new(StringComparer.Ordinal);

            public FeatureEngineeringState(HyperparameterTrainer trainer, ISet<string>? identifierKeys = null)
                : this(trainer, identifierKeys, null)
            {
            }

            public FeatureEngineeringState(
                HyperparameterTrainer trainer,
                ISet<string>? identifierKeys,
                IReadOnlyDictionary<int, List<OverseasFormEntry>>? overseasFormHistory)
                : this(trainer, identifierKeys, overseasFormHistory, null)
            {
            }

            public FeatureEngineeringState(
                HyperparameterTrainer trainer,
                ISet<string>? identifierKeys,
                IReadOnlyDictionary<int, List<OverseasFormEntry>>? overseasFormHistory,
                ExternalMarketFeatureLookup? externalLookup)
                : this(
                    trainer,
                    identifierKeys,
                    overseasFormHistory,
                    externalLookup,
                    trainer?.EnabledFeatureBlocks ?? FeatureBlocks.None)
            {
            }

            public FeatureEngineeringState(
                HyperparameterTrainer trainer,
                ISet<string>? identifierKeys,
                IReadOnlyDictionary<int, List<OverseasFormEntry>>? overseasFormHistory,
                ExternalMarketFeatureLookup? externalLookup,
                FeatureBlocks activeFeatureBlocks)
            {
                _trainer = trainer ?? throw new ArgumentNullException(nameof(trainer));
                _identifierKeys = identifierKeys;
                _overseasFormHistory = overseasFormHistory;
                _externalLookup = externalLookup ?? ExternalMarketFeatureLookup.Empty;
                _activeFeatureBlocks = activeFeatureBlocks;
            }

            private bool IsBlockEnabled(FeatureBlocks block)
                => _activeFeatureBlocks.HasFlag(block);

            private bool PaceFeaturesEnabled
                => IsBlockEnabled(FeatureBlocks.Pace) ||
                   IsBlockEnabled(FeatureBlocks.PaceScenario);

            public void UpdateExternalLookup(ExternalMarketFeatureLookup externalLookup)
            {
                _externalLookup = externalLookup ?? ExternalMarketFeatureLookup.Empty;
            }

            private readonly record struct RunnerUpdate(
                int HorseId,
                DateTime Date,
                short? Finish,
                float NormFinish,
                bool Won,
                string Going,
                string Surface,
                int CourseId,
                string Bucket,
                int ClassVal,
                string AgeRestriction,
                float? Speed,
                float? SpeedDiff,
                float BeatenLengths,
                bool BeatenLengthsKnown,
                int Age,
                float? Rating,
                float? Weight,
                int DistanceYards,
                int Draw,
                bool DrawKnown,
                int? TrainerId,
                int? JockeyId,
                bool MarketProbabilityKnown,
                float MarketProbability,
                RunStyleInfo RunStyle,
                string Headgear,
                string Medication,
                bool HasSectional,
                float SectionalFinishSpeedPct,
                float SectionalLast3FPercentile,
                float SectionalLast3FSeconds,
                float SectionalEarlyPositionNorm,
                float SectionalClosingPositionNorm,
                float SectionalPaceStyle,
                string SireKey,
                string DamKey,
                string DamSireKey,
                float? PerformanceRating,
                float? OfficialGoingIndex,
                float? WeatherGoingIndex);

            private readonly record struct PendingCollateralUpdate(
                CollateralAccumulator Target,
                float? OpponentRatingAtRace);

            private readonly record struct SectionalResultInfo(
                bool HasSectional,
                float FinishSpeedPct,
                float Last3FPercentile,
                float Last3FSeconds,
                float EarlyPositionNorm,
                float ClosingPositionNorm,
                float PaceStyle)
            {
                public static readonly SectionalResultInfo Empty = new(false, 0f, 0.5f, 0f, 0.5f, 0.5f, 0f);
            }

            private readonly record struct RunnerPedigreeInfo(
                string SireKey,
                string DamKey,
                string DamSireKey)
            {
                public static readonly RunnerPedigreeInfo Empty = new(string.Empty, string.Empty, string.Empty);
            }

            /// <summary>
            /// The imported Race rows usually have an empty RaceType and often a
            /// null Class, and a few Going values carry scraper artefacts. Fill
            /// those from the title/surface once per race before any features
            /// are built so the historical and live paths share the same
            /// categorical values.
            /// </summary>
            private static void NormalizeRaceMetadata(List<Dictionary<string, object?>> rows)
            {
                if (rows.Count == 0)
                {
                    return;
                }

                var first = rows[0];
                string? storedRaceType = ReadString(first, "RaceType");
                string? title = ReadString(first, "Title");
                string? surface = ReadString(first, "Surface");
                string derivedRaceType = FeatureText.DeriveRaceType(storedRaceType, title, surface);
                byte? derivedClass = FeatureText.TryParseRaceClass(title);

                foreach (var row in rows)
                {
                    row["RaceType"] = derivedRaceType;

                    if ((!row.TryGetValue("Class", out var classValue) || classValue is null) &&
                        derivedClass.HasValue)
                    {
                        row["Class"] = derivedClass.Value;
                    }

                    if (row.TryGetValue("Going", out var goingValue) && goingValue is string goingText)
                    {
                        row["Going"] = FeatureText.NormalizeGoing(goingText);
                    }
                }
            }

            private static string? ReadString(Dictionary<string, object?> row, string key) =>
                row.TryGetValue(key, out var value) ? value as string : null;

            private void ApplyRacecardFeatures(List<Dictionary<string, object?>> rows)
            {
                if (rows.Count == 0 || !IsBlockEnabled(FeatureBlocks.Racecard))
                {
                    return;
                }

                bool useExactCard = IsBlockEnabled(FeatureBlocks.Racecard);
                foreach (var row in rows)
                {
                    bool hasSnapshot = row.TryGetValue("RacecardSnapshotId", out var snapshotObj) &&
                                       snapshotObj != null;
                    bool hasRunner = row.TryGetValue("RacecardRunnerSnapshotId", out var runnerObj) &&
                                     runnerObj != null;

                    float nonRunnerCount = hasSnapshot
                        ? Math.Max(0f, RowFloat(row, "RacecardNonRunnerCount"))
                        : 0f;
                    float snapshotRunnerCount = hasSnapshot
                        ? Math.Max(0f, RowFloat(row, "RacecardSnapshotRunnerCount"))
                        : 0f;
                    float existingRunnerCount = Math.Max(0f, RowFloat(row, "RunnerCount"));
                    float activeCount = snapshotRunnerCount > 0f
                        ? snapshotRunnerCount
                        : existingRunnerCount;
                    float declaredField = activeCount + nonRunnerCount;
                    float goingStick = hasSnapshot && row.TryGetValue("RacecardGoingStick", out var stickObj) &&
                                       stickObj != null
                        ? RowFloat(row, "RacecardGoingStick")
                        : 0f;
                    bool hasStick = hasSnapshot && row.TryGetValue("RacecardGoingStick", out stickObj) &&
                                    stickObj != null;
                    float distanceChange = hasSnapshot
                        ? RowFloat(row, "RacecardDistanceChangeYards")
                        : 0f;
                    string conditionText = hasSnapshot
                        ? RowString(row, "RacecardTrackConditionText")
                        : string.Empty;

                    float? exactWeight = hasRunner && TryReadNullableFloat(row, "RacecardWeightLbs", out var weightValue)
                        ? weightValue
                        : null;
                    float? exactRating = hasRunner && TryReadNullableFloat(row, "RacecardOfficialRating", out var ratingValue)
                        ? ratingValue
                        : null;
                    float? originalWeight = TryReadNullableFloat(row, "WeightLbs", out var originalWeightValue)
                        ? originalWeightValue
                        : null;
                    float? originalRating = TryReadNullableFloat(row, "OfficialRating", out var originalRatingValue)
                        ? originalRatingValue
                        : null;

                    row["RacecardHasSnapshot"] = hasSnapshot ? 1f : 0f;
                    row["RacecardHasRunnerSnapshot"] = hasRunner ? 1f : 0f;
                    row["RacecardNonRunnerCount"] = nonRunnerCount;
                    row["RacecardNonRunnerFraction"] = declaredField > 0f
                        ? nonRunnerCount / declaredField
                        : 0f;
                    row["RacecardDeclaredFieldSize"] = declaredField;
                    row["RacecardGoingStick"] = goingStick;
                    row["RacecardHasGoingStick"] = hasStick ? 1f : 0f;
                    row["RacecardDistanceChangeYards"] = distanceChange;
                    row["RacecardDistanceChangedFlag"] = Math.Abs(distanceChange) > 0.5f ? 1f : 0f;
                    row["RacecardTrackConditionInPlaces"] =
                        conditionText.Contains("places", StringComparison.OrdinalIgnoreCase) ? 1f : 0f;
                    row["RacecardJockeyClaimLbs"] = hasRunner
                        ? Math.Max(0f, RowFloat(row, "RacecardJockeyClaimLbs"))
                        : 0f;
                    row["RacecardPenaltyLbs"] = hasRunner
                        ? RowFloat(row, "RacecardPenaltyLbs")
                        : 0f;
                    bool windSurgery = hasRunner && RowBool(row, "RacecardWindSurgeryFirstRun");
                    row["RacecardWindSurgeryFirstRun"] = windSurgery ? 1f : 0f;
                    row["RacecardWeightDeltaVsResult"] =
                        exactWeight.HasValue && originalWeight.HasValue
                            ? exactWeight.Value - originalWeight.Value
                            : 0f;
                    row["RacecardRatingDeltaVsResult"] =
                        exactRating.HasValue && originalRating.HasValue
                            ? exactRating.Value - originalRating.Value
                            : 0f;

                    if (!useExactCard || !hasRunner)
                    {
                        continue;
                    }

                    // Exact current-card values replace the previous-result fallback
                    // for existing PriceData / TrainerForm features; baseline models
                    // with the block disabled keep the original behaviour.
                    if (exactWeight.HasValue)
                    {
                        row["WeightLbs"] = (float)exactWeight.Value;
                    }
                    if (exactRating.HasValue)
                    {
                        row["OfficialRating"] = (float)exactRating.Value;
                    }
                    if (TryReadNullableFloat(row, "RacecardDraw", out var drawValue))
                    {
                        row["Draw"] = (int)Math.Round(drawValue);
                    }
                    if (TryReadNullableFloat(row, "RacecardAge", out var ageValue))
                    {
                        row["Age"] = (int)Math.Round(ageValue);
                    }
                    if (TryReadNullableInt(row, "RacecardTrainerId", out var trainerId))
                    {
                        row["TrainerId"] = trainerId;
                    }
                    if (TryReadNullableInt(row, "RacecardJockeyId", out var jockeyId))
                    {
                        row["JockeyId"] = jockeyId;
                    }
                    string trainerName = RowString(row, "RacecardTrainerName");
                    if (!string.IsNullOrWhiteSpace(trainerName))
                    {
                        row["TrainerName"] = trainerName;
                    }
                    string jockeyName = RowString(row, "RacecardJockeyName");
                    if (!string.IsNullOrWhiteSpace(jockeyName))
                    {
                        row["JockeyName"] = jockeyName;
                    }
                    string headgear = RowString(row, "RacecardHeadgearDescription");
                    if (string.IsNullOrWhiteSpace(headgear))
                    {
                        headgear = RowString(row, "RacecardHeadgearCode");
                    }
                    if (!string.IsNullOrWhiteSpace(headgear))
                    {
                        row["Headgear"] = FeatureText.NormalizeHeadgear(headgear);
                    }
                }
            }

            private void ApplyExternalMarketFeatures(List<Dictionary<string, object?>> rows)
            {
                bool marketBookEnabled = IsBlockEnabled(FeatureBlocks.MarketBook) ||
                                         IsBlockEnabled(FeatureBlocks.MarketLiquidity);
                bool bookmakerOddsEnabled = IsBlockEnabled(FeatureBlocks.BookmakerOddsPanel);
                bool independentRatingsEnabled = IsBlockEnabled(FeatureBlocks.IndependentRatings);
                if (rows.Count == 0 ||
                    (!marketBookEnabled && !bookmakerOddsEnabled && !independentRatingsEnabled))
                {
                    return;
                }

                int anchorMinutes = _trainer._marketAnchorMinutes;
                DateTime? raceCutoff = null;
                foreach (var row in rows)
                {
                    var cutoff = ExternalMarketFeatureCalculator.ResolveCutoffUtc(row, anchorMinutes);
                    if (cutoff.HasValue)
                    {
                        raceCutoff = cutoff;
                        break;
                    }
                }

                if (marketBookEnabled)
                {
                    foreach (var row in rows)
                    {
                        var cutoff = ExternalMarketFeatureCalculator.ResolveCutoffUtc(row, anchorMinutes);
                        ExternalMarketFeatureCalculator.ApplyMarketBookAndLiquidity(
                            row,
                            _externalLookup,
                            cutoff ?? DateTime.UtcNow);
                    }
                }

                if (bookmakerOddsEnabled)
                {
                    ExternalMarketFeatureCalculator.ApplyBookmakerOddsFeatures(
                        rows,
                        _externalLookup,
                        raceCutoff ?? DateTime.MinValue);
                }
                if (independentRatingsEnabled)
                {
                    ExternalMarketFeatureCalculator.ApplyIndependentRatingFeatures(
                        rows,
                        _externalLookup,
                        raceCutoff ?? DateTime.UtcNow);
                }
            }

            private static bool TryReadNullableFloat(
                Dictionary<string, object?> row,
                string key,
                out float value)
            {
                value = 0f;
                if (!row.TryGetValue(key, out var raw) || raw is null)
                {
                    return false;
                }

                try
                {
                    value = Convert.ToSingle(raw, CultureInfo.InvariantCulture);
                    return !float.IsNaN(value) && !float.IsInfinity(value);
                }
                catch
                {
                    return false;
                }
            }

            private static bool TryReadNullableInt(
                Dictionary<string, object?> row,
                string key,
                out int value)
            {
                value = 0;
                if (!row.TryGetValue(key, out var raw) || raw is null)
                {
                    return false;
                }

                return PreparedDataset.TryConvertToInt32(raw, out value);
            }

            public void ProcessRace(List<Dictionary<string, object?>> rows, bool includeRace, bool updateState)
            {
                var commit = ProcessRaceCore(rows, includeRace, updateState, deferCommit: false);
                commit?.Invoke();
            }

            /// <summary>
            /// Processes a race and returns the deferred post-race state commit
            /// instead of applying it immediately. Callers use this to finish
            /// every race sharing the same scheduled off time before any of
            /// their results advance the rolling history. Null is returned when
            /// the race was skipped or was only encoded without a state update.
            /// </summary>
            public Action? ProcessRaceDeferred(List<Dictionary<string, object?>> rows, bool includeRace, bool updateState)
            {
                if (rows is null)
                {
                    throw new ArgumentNullException(nameof(rows));
                }
                if (rows.Count == 0 || (!includeRace && !updateState))
                {
                    return null;
                }

                return ProcessRaceCore(rows, includeRace, updateState, deferCommit: true);
            }

            private Action? ProcessRaceCore(List<Dictionary<string, object?>> rows, bool includeRace, bool updateState, bool deferCommit)
            {
                if (rows is null)
                {
                    throw new ArgumentNullException(nameof(rows));
                }
                if (rows.Count == 0 || (!includeRace && !updateState))
                {
                    return null;
                }
                rows.RemoveAll(row =>
                {
                    if (!PreparedDataset.TryGetRequiredInt32(row, "HorseId", out _))
                    {
                        return true;
                    }

                    if (!PreparedDataset.TryGetRequiredInt32(row, "RaceId", out _))
                    {
                        return true;
                    }

                    if (row.TryGetValue("OutcomeCode", out var outcome) && outcome is string outcomeCode)
                    {
                        var code = outcomeCode.Trim();
                        if (code.Equals("NR", StringComparison.OrdinalIgnoreCase) ||
                            code.Equals("WD", StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }

                    return false;
                });

                if (rows.Count == 0 || (!includeRace && !updateState))
                {
                    return null;
                }

                bool weatherBalanceEnabled = IsBlockEnabled(FeatureBlocks.WeatherBalance);
                bool marketLiquidityEnabled = IsBlockEnabled(FeatureBlocks.MarketLiquidity);
                bool marketMovementEnabled = IsBlockEnabled(FeatureBlocks.MarketMovement) ||
                                             IsBlockEnabled(FeatureBlocks.MarketMovementDetail);
                bool raceContextEnabled = IsBlockEnabled(FeatureBlocks.RaceContext);
                bool formContextEnabled = IsBlockEnabled(FeatureBlocks.FormContext);
                bool overseasFormEnabled = IsBlockEnabled(FeatureBlocks.OverseasForm);
                bool beatenLengthsEnabled = IsBlockEnabled(FeatureBlocks.BeatenLengths);
                bool tripAdjustedEnabled = IsBlockEnabled(FeatureBlocks.TripAdjustedPerformance);
                bool collateralFormEnabled = IsBlockEnabled(FeatureBlocks.CollateralForm);
                bool courseGoingResponseEnabled = IsBlockEnabled(FeatureBlocks.CourseGoingResponse);
                bool jockeyEquipmentEnabled = IsBlockEnabled(FeatureBlocks.JockeyEquipmentIntent);
                bool trackGeometryEnabled = IsBlockEnabled(FeatureBlocks.TrackGeometry);
                bool deepFormEnabled = IsBlockEnabled(FeatureBlocks.DeepForm);
                bool sectionalsEnabled = IsBlockEnabled(FeatureBlocks.Sectionals);
                bool breedingEnabled = IsBlockEnabled(FeatureBlocks.Breeding);
                bool troubleEnabled = IsBlockEnabled(FeatureBlocks.TroubleInRunning);
                bool marketAdjustedEnabled = IsBlockEnabled(FeatureBlocks.MarketAdjustedConnections);
                bool paceFeaturesEnabled = PaceFeaturesEnabled;

                NormalizeRaceMetadata(rows);

                foreach (var runnerRow in rows)
                {
                    bool distanceKnown = false;
                    float beatenLengths = 0f;
                    if (runnerRow.TryGetValue("DistanceBeatenLengths", out var lenObj) && lenObj != null)
                    {
                        beatenLengths = Convert.ToSingle(lenObj);
                        distanceKnown = true;
                    }

                    if (runnerRow.TryGetValue("DistanceBeatenText", out var txtObj) && txtObj is string txt)
                    {
                        var parsed = ParseDistanceBeaten(txt);
                        if (parsed.HasValue)
                        {
                            beatenLengths = parsed.Value;
                            distanceKnown = true;
                        }
                    }

                    runnerRow["DistanceBeatenKnown"] = distanceKnown;
                    runnerRow["DistanceBeatenLengths"] = beatenLengths;
                }

                ApplyRacecardFeatures(rows);
                ApplyExternalMarketFeatures(rows);
                var raceStat = ComputeRaceStats(rows);
                // Actual early-pace shape for this race, used only to build
                // post-race performance ratings for future starts. At least
                // three runners asking for the lead is treated as a contested
                // pace; this is never written into the current race's features.
                int racePaceLeadersAndPressers = 0;
                foreach (var paceRow in rows)
                {
                    var style = ReadRunStyleInfo(paceRow);
                    if (style.Position == EarlyPosition.Led ||
                        style.Position == EarlyPosition.Pressed)
                    {
                        racePaceLeadersAndPressers++;
                    }
                }
                bool contestedRacePace = racePaceLeadersAndPressers >= 3;
                bool targetIsUkOrIrishRace = RacingJurisdiction.IsUkOrIrelandRace(
                    ReadString(rows[0], "CourseCountry") ?? ReadString(rows[0], "VenueCountry"),
                    RowString(rows[0], "CourseName"));

                // Meeting context: the going, draw bias and pace bias can move
                // across the days of a meeting as the ground is used. Day 1/2/3
                // and the race index within the meeting are known before the off.
                // Live feature building uses the full schema; historical runs use
                // the configured block mask.
                int meetingCourseId = 0;
                DateTime meetingDate = default;
                int meetingDay = 1;
                int meetingRaceIndex = 1;
                if (raceContextEnabled && rows.Count > 0)
                {
                    var firstRow = rows[0];
                    if (firstRow.TryGetValue("CourseId", out var courseObj) &&
                        PreparedDataset.TryConvertToInt32(courseObj, out var parsedCourseId))
                    {
                        meetingCourseId = parsedCourseId;
                    }
                    if (firstRow.TryGetValue("RaceDate", out var dateObj) && dateObj is DateTime parsedDate)
                    {
                        meetingDate = parsedDate.Date;
                    }

                    if (meetingCourseId != 0 &&
                        meetingDate != default &&
                        _courseMeetingState.TryGetValue(meetingCourseId, out var meetingState))
                    {
                        if (meetingState.lastDate == meetingDate)
                        {
                            meetingDay = meetingState.meetingDay;
                            meetingRaceIndex = meetingState.raceIndex + 1;
                        }
                        else if (meetingState.lastDate == meetingDate.AddDays(-1))
                        {
                            meetingDay = meetingState.meetingDay + 1;
                            meetingRaceIndex = 1;
                        }
                    }
                }

                void UpdateMeetingState()
                {
                    if (updateState &&
                        raceContextEnabled &&
                        meetingCourseId != 0 &&
                        meetingDate != default)
                    {
                        _courseMeetingState[meetingCourseId] = (meetingDate, meetingDay, meetingRaceIndex);
                    }
                }

                // Pre-off market features. Historical rows use the timestamped
                // Betfair anchor (T-N, normally five minutes before the off)
                // when the importer stored one, and fall back to the opening
                // show otherwise. Live rows use the fresh current quote until
                // T-N has actually passed, then the stored anchor or current
                // quote; the final SP is deliberately not used.
                int rowCount = rows.Count;
                var marketProbabilities = new float[rowCount];
                var marketRanks = new int[rowCount];

                // Coherent per-race market source: never de-vig a mixture of
                // Betfair anchor prices, live back prices and bookmaker
                // opening odds in one book. Choose one source for the whole
                // race; a complete partial-anchor book is completed by
                // MarketPriceBookSelector using opening-implied probabilities
                // for missing runners when enabled.
                var anchorPrices = new float[rowCount];
                var livePrices = new float[rowCount];
                var openingPrices = new float[rowCount];
                for (int i = 0; i < rowCount; i++)
                {
                    var marketRow = rows[i];
                    float anchorPrice = ReadHistoricalMarketPrice(marketRow, "MarketAnchorPrice");
                    if (anchorPrice > 1f && float.IsFinite(anchorPrice))
                    {
                        anchorPrices[i] = anchorPrice;
                    }

                    if (marketRow.TryGetValue("MarketDecimalOdds", out var liveValue) &&
                        liveValue != null)
                    {
                        float livePrice = Convert.ToSingle(liveValue, CultureInfo.InvariantCulture);
                        if (livePrice > 1f && float.IsFinite(livePrice))
                        {
                            livePrices[i] = livePrice;
                        }
                    }

                    float openingPrice = ReadHistoricalMarketPrice(marketRow, "OpeningFraction");
                    if (openingPrice <= 1f &&
                        marketRow.TryGetValue("MarketMoveEarlyPrice", out var earlyValue) &&
                        earlyValue != null)
                    {
                        float earlyPrice = Convert.ToSingle(earlyValue, CultureInfo.InvariantCulture);
                        if (earlyPrice > 1f && float.IsFinite(earlyPrice))
                        {
                            openingPrice = earlyPrice;
                        }
                    }

                    if (openingPrice > 1f && float.IsFinite(openingPrice))
                    {
                        openingPrices[i] = openingPrice;
                    }
                }

                var marketSelection = MarketPriceBookSelector.Select(
                    anchorPrices,
                    livePrices,
                    openingPrices,
                    _trainer.CompletePartialAnchorBook);
                float[] marketPrices = marketSelection.Prices;
                int marketSourceCode = marketSelection.SourceCode;
                int anchorPricedRunners = marketSelection.AnchorPricedRunners;
                int livePricedRunners = marketSelection.LivePricedRunners;
                int openingPricedRunners = marketSelection.OpeningPricedRunners;

                float marketAnchorCoverage = rowCount > 0 ? (float)anchorPricedRunners / rowCount : 0f;
                float marketLiveCoverage = rowCount > 0 ? (float)livePricedRunners / rowCount : 0f;
                float marketOpeningCoverage = rowCount > 0 ? (float)openingPricedRunners / rowCount : 0f;

                int pricedRunners = 0;
                float overround = 0f;
                for (int i = 0; i < rowCount; i++)
                {
                    float price = marketPrices[i];
                    if (price > 1f && float.IsFinite(price))
                    {
                        overround += 1f / price;
                        pricedRunners++;
                    }
                }

                if (overround > 0f)
                {
                    for (int i = 0; i < rowCount; i++)
                    {
                        marketProbabilities[i] = marketPrices[i] > 1f
                            ? (1f / marketPrices[i]) / overround
                            : 0f;
                    }

                    var ranked = Enumerable.Range(0, rowCount)
                        .Where(i => marketPrices[i] > 1f)
                        .OrderByDescending(i => marketProbabilities[i])
                        .ToList();
                    // Competition ranks: tied prices share the first rank of
                    // their group instead of arbitrary row-order ranks.
                    for (int rank = 0; rank < ranked.Count;)
                    {
                        int groupEnd = rank;
                        while (groupEnd + 1 < ranked.Count &&
                               marketProbabilities[ranked[groupEnd + 1]] ==
                               marketProbabilities[ranked[rank]])
                        {
                            groupEnd++;
                        }

                        for (int k = rank; k <= groupEnd; k++)
                        {
                            marketRanks[ranked[k]] = rank + 1;
                        }

                        rank = groupEnd + 1;
                    }
                }

                // Genuine opening-book ranks (average ranks for ties), used
                // by MarketMoveOpeningRankRelative instead of the current
                // anchor/live rank.
                var openingRankRelative = new float[rowCount];
                bool openingUsable = openingPricedRunners >= 2;
                if (openingUsable)
                {
                    double openingOverround = 0;
                    for (int i = 0; i < rowCount; i++)
                    {
                        if (openingPrices[i] > 1f)
                        {
                            openingOverround += 1.0 / openingPrices[i];
                        }
                    }

                    if (openingOverround > 0)
                    {
                        var openingRanked = Enumerable.Range(0, rowCount)
                            .Where(i => openingPrices[i] > 1f)
                            .OrderByDescending(i => 1.0 / openingPrices[i])
                            .ToList();
                        for (int rank = 0; rank < openingRanked.Count;)
                        {
                            int groupEnd = rank;
                            while (groupEnd + 1 < openingRanked.Count &&
                                   openingPrices[openingRanked[groupEnd + 1]] ==
                                   openingPrices[openingRanked[rank]])
                            {
                                groupEnd++;
                            }

                            float averageRank = (rank + 1 + groupEnd + 1) / 2f;
                            for (int k = rank; k <= groupEnd; k++)
                            {
                                openingRankRelative[openingRanked[k]] =
                                    rowCount > 0 ? averageRank / rowCount : 0f;
                            }

                            rank = groupEnd + 1;
                        }
                    }
                    else
                    {
                        openingUsable = false;
                    }
                }

                bool marketUsable = pricedRunners >= 2 && overround > 0f;
                float marketMean = marketUsable ? 1f / pricedRunners : 0f;

                // Note: marketMovementEnabled was computed from the active
                // feature blocks at the start of this race pass.

                float marketFavouriteProb = 0f;
                float marketProbEntropy = 0f;
                float marketHerfindahl = 0f;
                float marketProbStdDev = 0f;
                float marketTop2Mass = 0f;
                float marketProbGapTop2 = 0f;
                float marketOverround = marketUsable ? Math.Max(0f, overround - 1f) : 0f;
                if (marketUsable)
                {
                    var pricedProbabilities = new List<float>(pricedRunners);
                    for (int i = 0; i < rowCount; i++)
                    {
                        if (marketProbabilities[i] > 0f)
                        {
                            pricedProbabilities.Add(marketProbabilities[i]);
                        }
                    }

                    if (pricedProbabilities.Count > 0)
                    {
                        pricedProbabilities.Sort((left, right) => right.CompareTo(left));
                        marketFavouriteProb = pricedProbabilities[0];
                        marketTop2Mass = pricedProbabilities.Take(2).Sum();
                        marketProbGapTop2 = pricedProbabilities.Count > 1
                            ? pricedProbabilities[0] - pricedProbabilities[1]
                            : pricedProbabilities[0];

                        double mean = pricedProbabilities.Average();
                        double variance = 0;
                        double entropy = 0;
                        double herfindahl = 0;
                        foreach (var probability in pricedProbabilities)
                        {
                            double diff = probability - mean;
                            variance += diff * diff;
                            if (probability > 0)
                            {
                                entropy -= probability * Math.Log(probability);
                            }
                            herfindahl += probability * probability;
                        }

                        marketProbStdDev = (float)Math.Sqrt(variance / pricedProbabilities.Count);
                        marketHerfindahl = (float)herfindahl;
                        marketProbEntropy = pricedProbabilities.Count > 1
                            ? (float)(entropy / Math.Log(pricedProbabilities.Count))
                            : 0f;
                    }
                }

                void ProcessRows(List<RunnerUpdate> updates)
                {
                    for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
                    {
                        var row = rows[rowIndex];
                        if (weatherBalanceEnabled)
                        {
                            AddWeatherBalanceFeatures(row, enabled: true);
                        }
                        if (marketLiquidityEnabled)
                        {
                            AddBetfairLiquidityFeatures(row);
                        }
                        if (raceContextEnabled)
                        {
                            row["RaceContextMeetingDay"] = meetingDay;
                            row["RaceContextMeetingRaceIndex"] = meetingRaceIndex;
                        }
                        row["MarketImpliedProb"] = marketUsable ? marketProbabilities[rowIndex] : 0f;
                        row["MarketLogOdds"] = marketPrices[rowIndex] > 1f ? MathF.Log(marketPrices[rowIndex]) : 0f;
                        row["MarketProbRankRelative"] = marketUsable && marketRanks[rowIndex] > 0 ? (float)marketRanks[rowIndex] / rowCount : 0f;
                        row["MarketProbDiffFromMean"] = marketMean > 0f ? marketProbabilities[rowIndex] - marketMean : 0f;
                        row["MarketProbMissing"] = !marketUsable || marketPrices[rowIndex] <= 1f;
                        float rowMarketProbability = marketUsable ? marketProbabilities[rowIndex] : 0f;
                        row["MarketLogit"] = rowMarketProbability > 0f && rowMarketProbability < 1f
                            ? Logit(rowMarketProbability)
                            : 0f;
                        row["MarketFavouriteProb"] = marketFavouriteProb;
                        row["MarketProbEntropy"] = marketProbEntropy;
                        row["MarketHerfindahl"] = marketHerfindahl;
                        row["MarketProbStdDev"] = marketProbStdDev;
                        row["MarketTop2Mass"] = marketTop2Mass;
                        row["MarketProbGapTop2"] = marketProbGapTop2;
                        row["MarketOverround"] = marketOverround;
                        row["MarketPriceSourceCode"] = (float)marketSourceCode;
                        row["MarketPriceSourceAnchor"] =
                            marketSourceCode == MarketPriceBookSelector.SourceAnchor ||
                            marketSourceCode == MarketPriceBookSelector.SourceLive;
                        row["MarketPriceSourceOpening"] =
                            marketSourceCode == MarketPriceBookSelector.SourceOpening;
                        row["MarketAnchorCoverage"] = marketAnchorCoverage;
                        row["MarketLiveCoverage"] = marketLiveCoverage;
                        row["MarketOpeningCoverage"] = marketOpeningCoverage;
                        if (marketMovementEnabled)
                        {
                            float earlyPrice = ReadHistoricalMarketPrice(row, "OpeningFraction");
                            if (row.TryGetValue("MarketMoveEarlyPrice", out var earlyValue) &&
                                earlyValue is not null)
                            {
                                earlyPrice = Convert.ToSingle(earlyValue, CultureInfo.InvariantCulture);
                            }

                            // Prefer the live snapshot range (already limited to
                            // the T-N cutoff by ResolveFlowPriceRange). For
                            // historical rows the only safe movement is opening
                            // -> anchor; the full-day touched high/low includes
                            // prices observed after the live decision time, so
                            // it is opt-in for ablation only.
                            float anchorPrice = ReadHistoricalMarketPrice(row, "MarketAnchorPrice");
                            float touchedLow = 0f;
                            float touchedHigh = 0f;
                            if (anchorPrice > 1f && earlyPrice > 1f)
                            {
                                // The only two prices known at the decision
                                // time are the opening show and the T-N anchor.
                                // Treat them as a two-point movement range so
                                // backed/drifted flags remain meaningful.
                                touchedLow = Math.Min(earlyPrice, anchorPrice);
                                touchedHigh = Math.Max(earlyPrice, anchorPrice);
                            }

                            if (row.TryGetValue("MarketMoveLowPrice", out var lowValue) &&
                                lowValue is not null)
                            {
                                touchedLow = Convert.ToSingle(lowValue, CultureInfo.InvariantCulture);
                            }
                            if (row.TryGetValue("MarketMoveHighPrice", out var highValue) &&
                                highValue is not null)
                            {
                                touchedHigh = Convert.ToSingle(highValue, CultureInfo.InvariantCulture);
                            }
                            else if (touchedLow <= 1f && _trainer.UseFullDayMarketMovement)
                            {
                                touchedLow = ReadHistoricalMarketPrice(row, "TouchedLowFraction");
                                touchedHigh = ReadHistoricalMarketPrice(row, "TouchedHighFraction");
                            }

                            AddMarketMovementFeatures(
                                row,
                                earlyPrice,
                                touchedLow,
                                touchedHigh,
                                openingUsable && openingPrices[rowIndex] > 1f
                                    ? openingRankRelative[rowIndex]
                                    : (float?)null);
                        }
                        int horseId = PreparedDataset.GetRequiredInt32(row, "HorseId");
                        DateTime date = row["RaceDate"] is DateTime raceDateValue ? raceDateValue : default;
                        var paceInfo = ReadRunStyleInfo(row);
                        if (TryGetTimeOfDay(row, out var timeOfDay))
                        {
                            float minutes = (float)timeOfDay.TotalMinutes;
                            float timeAngle = 2f * MathF.PI * minutes / (24f * 60f);
                            row["TimeOfDaySin"] = MathF.Sin(timeAngle);
                            row["TimeOfDayCos"] = MathF.Cos(timeAngle);
                        }
                        else
                        {
                            row["TimeOfDaySin"] = 0f;
                            row["TimeOfDayCos"] = 0f;
                        }

                        // Calendar features are always available. Previously they
                        // were only written when the scheduled off time was
                        // missing, which made them effectively dead features.
                        int month = date.Month;
                        float monthAngle = 2f * MathF.PI * month / 12f;
                        row["RaceMonthSin"] = MathF.Sin(monthAngle);
                        row["RaceMonthCos"] = MathF.Cos(monthAngle);

                        int dayOfWeek = (int)date.DayOfWeek;
                        float dowAngle = 2f * MathF.PI * dayOfWeek / 7f;
                        row["RaceDayOfWeekSin"] = MathF.Sin(dowAngle);
                        row["RaceDayOfWeekCos"] = MathF.Cos(dowAngle);
                        row["IsWeekend"] = date.DayOfWeek == DayOfWeek.Saturday || date.DayOfWeek == DayOfWeek.Sunday;
                        int season = (month % 12) / 3;
                        float seasonAngle = 2f * MathF.PI * season / 4f;
                        row["SeasonSin"] = MathF.Sin(seasonAngle);
                        row["SeasonCos"] = MathF.Cos(seasonAngle);

                        // Common feature block: this must run for every runner,
                        // whether or not the time-of-day fields were available.
                        short? finish = row["FinishPos"] != null ? (short?)Convert.ToInt16(row["FinishPos"]) : null;
                            int raceId = PreparedDataset.GetRequiredInt32(row, "RaceId");
                            int runnerCount = row.TryGetValue("RunnerCount", out var runnerCountObj) &&
                                                PreparedDataset.TryConvertToInt32(runnerCountObj, out var runnerValue)
                                ? runnerValue
                            : raceStat.RunnerCount;
                            row["RunnerCountInv"] = runnerCount > 0 ? 1f / runnerCount : 0f;
                            int? trainerId = row.TryGetValue("TrainerId", out var tObj) &&
                                              PreparedDataset.TryConvertToInt32(tObj, out var trainerValue)
                                ? trainerValue
                                : (int?)null;
                            int? jockeyId = row.TryGetValue("JockeyId", out var jObj) &&
                                             PreparedDataset.TryConvertToInt32(jObj, out var jockeyValue)
                                ? jockeyValue
                            : (int?)null;
                            row["HasJockey"] = jockeyId.HasValue;

                            bool drawMissing = row["Draw"] == null;
                            int draw = 0;
                            if (!drawMissing)
                            {
                                if (!PreparedDataset.TryConvertToInt32(row["Draw"], out draw))
                                {
                                    drawMissing = true;
                                }
                            }
                            row["DrawMissing"] = drawMissing;

                            float runnerSpeed = 0f;

                            bool weightMissing = row["WeightLbs"] == null;
                            float weight = weightMissing ? 0f : Convert.ToSingle(row["WeightLbs"]);
                            row["WeightMissing"] = weightMissing;

                            bool ratingMissing = !(row.TryGetValue("OfficialRating", out var ratingObj) && ratingObj != null);
                            float rating = ratingMissing ? raceStat.AvgRating : Convert.ToSingle(ratingObj);
                            row["RatingMissing"] = ratingMissing;
                            row["OfficialRating"] = ratingMissing ? null : (float?)Convert.ToSingle(ratingObj);
                            row["OfficialRatingRelative"] = rating - raceStat.AvgRating;
                            row["OfficialRatingMissing"] = ratingMissing;
                            row["PurseLog"] = MathF.Log(1f + Math.Max(0f, raceStat.TotalPurse));
                            row["RelativeDraw"] = drawMissing
                                ? 0.5f
                                : runnerCount > 0 ? (float)draw / runnerCount : 0.5f;
                            int saddlecloth = 0;
                            bool saddleclothMissing = !(row.TryGetValue("SaddleclothNumber", out var saddleclothObj) &&
                                                         PreparedDataset.TryConvertToInt32(saddleclothObj, out saddlecloth));
                            row["SaddleclothMissing"] = saddleclothMissing;
                            row["SaddleclothRelative"] = !saddleclothMissing && runnerCount > 0 ? (float)saddlecloth / runnerCount : 0f;
                            row["SaddleclothDiffFromMean"] = !saddleclothMissing && raceStat.HasSaddleclothStats
                                ? saddlecloth - raceStat.AvgSaddlecloth
                                : 0f;
                            row["WeightDiffFromMean"] = weight - raceStat.AvgWeight;
                            bool hasWeightStats = raceStat.HasWeightStats;
                            row["IsTopWeight"] = !weightMissing && hasWeightStats && Math.Abs(weight - raceStat.MaxWeight) < 0.001f;
                            row["IsBottomWeight"] = !weightMissing && hasWeightStats && Math.Abs(weight - raceStat.MinWeight) < 0.001f;
                            row["RatingDiffFromField"] = rating - raceStat.AvgRating;
                            row["FieldRatingStdDev"] = raceStat.StdRating;
                            // Field-strength aggregates. These are constant within
                            // a race, so together with OfficialRatingRankRelative
                            // and OfficialRatingVsFieldMax they tell the network
                            // how strong the opposition is, not just how this
                            // runner compares with the average.
                            row["FieldRatingMean"] = raceStat.AvgRating;
                            row["FieldRatingMax"] = raceStat.MaxRating;
                            row["FieldRatingMin"] = raceStat.MinRating;
                            row["FieldRatingRange"] = raceStat.MaxRating - raceStat.MinRating;
                            row["FieldRatingTop3Mean"] = raceStat.Top3RatingMean;
                            row["FieldRatingKnownCount"] = raceStat.KnownRatingCount;
                            row["FieldRatingCoverage"] = raceStat.RunnerCount > 0
                                ? (float)raceStat.KnownRatingCount / raceStat.RunnerCount
                                : 0f;
                            row["OfficialRatingVsFieldMax"] = ratingMissing || raceStat.KnownRatingCount == 0
                                ? 0f
                                : rating - raceStat.MaxRating;
                            row["PurseLevel"] = raceStat.TotalPurse;
                            int age = row.TryGetValue("Age", out var ageObj) && PreparedDataset.TryConvertToInt32(ageObj, out var ageValue)
                                ? ageValue
                                : 0;
                            row["AgeRelative"] = age - raceStat.AvgAge;
                            int classVal = row.TryGetValue("Class", out var classObj) && PreparedDataset.TryConvertToInt32(classObj, out var classValue)
                                ? classValue
                            : 0;
                            var horseClassKey = (horseId, classVal);
                            if (!_horseClassStats.TryGetValue(horseClassKey, out var horseClassStat))
                                horseClassStat = (0, 0, 0f, 0f, 0);
                            row["ClassStarts"] = horseClassStat.starts;
                            row["ClassWinRate"] = _trainer.SmoothedWinRate(horseClassStat.wins, horseClassStat.starts);
                            row["ClassAvgNorm"] = horseClassStat.completedStarts > 0
                                ? horseClassStat.sumNorm / horseClassStat.completedStarts
                                : NeutralNormPosition;
                            row["LastClassNormPos"] = horseClassStat.starts > 0
                                ? horseClassStat.lastNorm
                                : NeutralNormPosition;

                            (int trainerId, int classVal) trainerClassKey = default;
                            (int starts, int wins, float sumNorm, float lastNorm, int completedStarts) trainerClassStat = default;
                            if (trainerId.HasValue)
                            {
                                trainerClassKey = (trainerId.Value, classVal);
                                if (!_trainerClassStats.TryGetValue(trainerClassKey, out trainerClassStat))
                                    trainerClassStat = (0, 0, 0f, 0f, 0);
                                row["TrainerClassWinRate"] = _trainer.SmoothedWinRate(trainerClassStat.wins, trainerClassStat.starts);
                                row["TrainerClassAvgNorm"] = trainerClassStat.completedStarts > 0
                                    ? trainerClassStat.sumNorm / trainerClassStat.completedStarts
                                    : 0f;
                                row["LastTrainerClassNormPos"] = trainerClassStat.lastNorm;
                            }
                            else
                            {
                                row["TrainerClassWinRate"] = 0f;
                                row["TrainerClassAvgNorm"] = 0f;
                                row["LastTrainerClassNormPos"] = 0f;
                            }

                            (int jockeyId, int classVal) jockeyClassKey = default;
                            (int starts, int wins, float sumNorm, float lastNorm, int completedStarts) jockeyClassStat = default;
                            if (jockeyId.HasValue)
                            {
                                jockeyClassKey = (jockeyId.Value, classVal);
                                if (!_jockeyClassStats.TryGetValue(jockeyClassKey, out jockeyClassStat))
                                    jockeyClassStat = (0, 0, 0f, 0f, 0);
                                row["JockeyClassStarts"] = jockeyClassStat.starts;
                                row["JockeyClassWinRate"] = _trainer.SmoothedWinRate(jockeyClassStat.wins, jockeyClassStat.starts);
                                row["JockeyClassAvgNorm"] = jockeyClassStat.completedStarts > 0
                                                    ? jockeyClassStat.sumNorm / jockeyClassStat.completedStarts
                                                    : NeutralNormPosition;
                                row["LastJockeyClassNormPos"] = jockeyClassStat.starts > 0
                                                    ? jockeyClassStat.lastNorm
                                                    : NeutralNormPosition;
                            }
                            else
                            {
                                row["JockeyClassStarts"] = 0;
                                row["JockeyClassWinRate"] = 0f;
                                row["JockeyClassAvgNorm"] = NeutralNormPosition;
                                row["LastJockeyClassNormPos"] = NeutralNormPosition;
                            }
                            if (!_horseHistory.TryGetValue(horseId, out var history))
                            {
                                history = new List<HistoryEntry>();
                                _horseHistory[horseId] = history;
                            }
                            bool hasHistory = history.Count > 0;
                            row["HasHistory"] = hasHistory;
                            row["IsFirstStart"] = !hasHistory;
                            string currentHeadgear = RowString(row, "Headgear");
                            row["HeadgearFlag"] = !string.IsNullOrEmpty(currentHeadgear);
                            row["HeadgearFirstTime"] = hasHistory &&
                                !string.IsNullOrEmpty(currentHeadgear) &&
                                string.IsNullOrEmpty(history[^1].Headgear);
                            row["MedicationFlag"] = !string.IsNullOrEmpty(RowString(row, "Medication"));
                            row["HasSpeedHistory"] = history.Any(h => h.Speed.HasValue && h.Speed.Value > 0f);
                            row["HasRatingHistory"] = history.Any(h => h.Rating.HasValue);
                            row["KnownSpeedHistoryStarts"] = history.Count(h => h.Speed.HasValue);
                            row["KnownRatingHistoryStarts"] = history.Count(h => h.Rating.HasValue);
                            row["KnownWeightHistoryStarts"] = history.Count(h => h.Weight.HasValue);
                            var lastKnownRating = history.LastOrDefault(h => h.Rating.HasValue);
                            var lastKnownWeight = history.LastOrDefault(h => h.Weight.HasValue);
                            row["RatingChangeFromLast"] = !ratingMissing && lastKnownRating.Rating.HasValue
                                ? rating - lastKnownRating.Rating.Value
                                : 0f;
                            row["WeightChangeFromLast"] = !weightMissing && lastKnownWeight.Weight.HasValue
                                ? weight - lastKnownWeight.Weight.Value
                                : 0f;
                            row["AgeProgression"] = history.Count > 0 ? age - history[^1].Age : 0f;
                            row["ClassChangeFromLast"] = history.Count > 0 ? classVal - history[^1].RaceClass : 0;
                            float daysSinceLast = history.Count > 0 ? (float)(date - history[^1].Date).TotalDays : 0f;
                            row["DaysSinceLastRace"] = daysSinceLast;
                            row["LastFinishPos"] = history.Count > 0 ? history[^1].Finish ?? 0 : 0;
                            int lastWinIdx = history.FindLastIndex(h => h.Won);
                            bool hasLastWin = lastWinIdx >= 0;
                            row["HasLastWin"] = hasLastWin;
                            if (hasLastWin)
                            {
                                row["DaysSinceLastWin"] = (float?)(date - history[lastWinIdx].Date).TotalDays;
                                row["RacesSinceLastWin"] = history.Count - 1 - lastWinIdx;
                            }
                            else
                            {
                                row["DaysSinceLastWin"] = null;
                                row["RacesSinceLastWin"] = null;
                            }
                            row["LayoffShort"] = hasHistory && daysSinceLast < 30f;
                            row["LayoffMedium"] = hasHistory && daysSinceLast >= 30f && daysSinceLast <= 90f;
                            row["LayoffLong"] = hasHistory && daysSinceLast > 90f;
                            row["LayoffNormalized"] = daysSinceLast / TypicalRestDays;
                            for (int i = 0; i < PastRaceCount; i++)
                            {
                                var key = $"Last{i + 1}NormPos";
                                row[key] = i < history.Count
                                     ? history[history.Count - 1 - i].NormFinish
                                    : NeutralNormPosition;
                            }
                            int normCount = Math.Min(PastRaceCount, history.Count);
                            var recentCompletedNorms = normCount > 0
                                ? history
                                    .GetRange(history.Count - normCount, normCount)
                                    .Where(h => h.Completed)
                                    .Select(h => h.NormFinish)
                                    .ToList()
                                : new List<float>();
                            if (recentCompletedNorms.Count > 1)
                            {
                                // Oldest first for regression; non-finishers
                                // are excluded from the completed-position trend.
                                var recentNorms = recentCompletedNorms;

                                float xMean = (recentNorms.Count - 1) / 2f;
                                float yMean = recentNorms.Average();
                                float num = 0f, den = 0f;
                                for (int j = 0; j < recentNorms.Count; j++)
                                {
                                    float x = j;
                                    float y = recentNorms[j];
                                    num += (x - xMean) * (y - yMean);
                                    den += (x - xMean) * (x - xMean);
                                }
                                row["NormPosSlope"] = den != 0f ? num / den : 0f;
                            }
                            else
                            {
                                row["NormPosSlope"] = 0f;
                            }
                            int speedCount = Math.Min(PastRaceCount, history.Count);
                            var recentSpeeds = speedCount > 0
                                ? history
                                    .GetRange(history.Count - speedCount, speedCount)
                                    .Where(h => h.Speed.HasValue)
                                    .Select(h => h.Speed!.Value)
                                    .ToList()
                                : new List<float>();
                            if (recentSpeeds.Count > 0)
                            {
                                float speedMean = recentSpeeds.Average();
                                float variance = 0f;
                                foreach (var s in recentSpeeds)
                                {
                                    float diff = s - speedMean;
                                    variance += diff * diff;
                                }
                                row["SpeedStdDev"] = (float)Math.Sqrt(variance / recentSpeeds.Count);
                                if (recentSpeeds.Count > 1)
                                {
                                    float xMean = (recentSpeeds.Count - 1) / 2f;
                                    float num = 0f, den = 0f;
                                    for (int j = 0; j < recentSpeeds.Count; j++)
                                    {
                                        float x = j;
                                        float y = recentSpeeds[j];
                                        num += (x - xMean) * (y - speedMean);
                                        den += (x - xMean) * (x - xMean);
                                    }
                                    row["SpeedSlope"] = den != 0f ? num / den : 0f;
                                }
                                else
                                {
                                    row["SpeedSlope"] = 0f;
                                }
                            }
                            else
                            {
                                row["SpeedSlope"] = 0f;
                                row["SpeedStdDev"] = 0f;
                            }
                            int ratingCount = Math.Min(PastRaceCount, history.Count);
                            var recentRatings = ratingCount > 0
                                ? history
                                    .GetRange(history.Count - ratingCount, ratingCount)
                                    .Where(h => h.Rating.HasValue)
                                    .Select(h => h.Rating!.Value)
                                    .ToList()
                                : new List<float>();
                            if (recentRatings.Count > 0)
                            {
                                if (recentRatings.Count > 1)
                                {
                                    float ratingMean = recentRatings.Average();
                                    float xMean = (recentRatings.Count - 1) / 2f;
                                    float num = 0f, den = 0f;
                                    for (int j = 0; j < recentRatings.Count; j++)
                                    {
                                        float x = j;
                                        float y = recentRatings[j];
                                        num += (x - xMean) * (y - ratingMean);
                                        den += (x - xMean) * (x - xMean);
                                    }
                                    row["RatingSlope"] = den != 0f ? num / den : 0f;
                                }
                                else
                                {
                                    row["RatingSlope"] = 0f;
                                }
                            }
                            else
                            {
                                row["RatingSlope"] = 0f;
                            }
                            var completedTrend = history
                                .Where(h => h.Completed)
                                .TakeLast(PastRaceCount)
                                .ToList();
                            row["RecentImprovement"] = completedTrend.Count >= 2
                                    ? completedTrend[^1].NormFinish - completedTrend[0].NormFinish
                                    : 0f;
                            int careerStarts = history.Count;
                            int careerWins = history.Count(h => h.Won);
                            row["CareerStarts"] = careerStarts;
                            row["IsFirstStart"] = careerStarts == 0;
                            row["HasHistory"] = careerStarts > 0;
                            row["LifetimeWinRate"] = _trainer.SmoothedWinRate(careerWins, careerStarts);

                            // Run style is post-race information, so only prior runs
                            // may contribute. paceInfo belongs to the current race
                            // and is carried into RunnerUpdate for the next race,
                            // never written into this row's own feature vector.
                            if (paceFeaturesEnabled)
                            {
                                AddRollingPaceFeatures(row, history);
                                row["LastRunStyle"] = history.Count > 0
                                    ? (float)(byte)history[^1].RunStyle.Position
                                    : 0f;
                                row["LastRunStyleKnown"] = history.Count > 0 &&
                                                           history[^1].RunStyle.HasPosition;
                            }
                            if (troubleEnabled)
                            {
                                AddRollingTroubleFeatures(row, history);
                            }

                            bool marketMissingForDisagreement = row.TryGetValue("MarketProbMissing", out var marketMissingValue) &&
                                                                marketMissingValue is bool marketMissingFlag &&
                                                                marketMissingFlag;
                            if (!marketMissingForDisagreement)
                            {
                                float disagreementMarketProbability = Convert.ToSingle(row["MarketImpliedProb"]);
                                float lifetimeWinRate = Convert.ToSingle(row["LifetimeWinRate"]);
                                row["MarketProbMinusLifetimeWinRate"] = disagreementMarketProbability - lifetimeWinRate;
                                row["MarketLogitMinusFormLogit"] = Convert.ToSingle(row["MarketLogit"]) - Logit(lifetimeWinRate);
                            }
                            else
                            {
                                row["MarketProbMinusLifetimeWinRate"] = 0f;
                                row["MarketLogitMinusFormLogit"] = 0f;
                            }
                            foreach (var window in PerformanceWindows)
                            {
                                int count = Math.Min(window, history.Count);

                                // Ensure `recent` is available regardless of branch to avoid scope issues.
                                List<HistoryEntry> recent;
                                if (count > 0)
                                {
                                    recent = history.GetRange(history.Count - count, count);
                                    int wins = recent.Count(h => h.Finish == 1);

                                    row[$"WinRateLast{window}"] = _trainer.SmoothedWinRate(wins, count);
                                    var completedInWindow = recent.Where(h => h.Completed).ToList();
                                    row[$"AvgNormPosLast{window}"] = completedInWindow.Count > 0
                                        ? completedInWindow.Average(h => h.NormFinish)
                                        : NeutralNormPosition;
                                    var knownSpeedsInWindow = recent.Where(h => h.Speed.HasValue).Select(h => h.Speed!.Value).ToList();
                                    row[$"AvgSpeedLast{window}"] = knownSpeedsInWindow.Count > 0
                                        ? knownSpeedsInWindow.Average()
                                        : 0f;
                                    var knownSpeedDiffsInWindow = recent.Where(h => h.SpeedDiff.HasValue).Select(h => h.SpeedDiff!.Value).ToList();
                                    row[$"AvgSpeedDiffLast{window}"] = knownSpeedDiffsInWindow.Count > 0
                                        ? knownSpeedDiffsInWindow.Average()
                                        : 0f;
                                    var knownRatingsInWindow = recent.Where(h => h.Rating.HasValue).Select(h => h.Rating!.Value).ToList();
                                    row[$"AvgRatingLast{window}"] = knownRatingsInWindow.Count > 0
                                        ? knownRatingsInWindow.Average()
                                        : 0f;

                                }
                                else
                                {
                                    recent = new();
                                    row[$"WinRateLast{window}"] = _trainer.SmoothedWinRate(0, 0);
                                    row[$"AvgNormPosLast{window}"] = NeutralNormPosition;
                                    row[$"AvgSpeedLast{window}"] = 0f;
                                    row[$"AvgSpeedDiffLast{window}"] = 0f;
                                    row[$"AvgRatingLast{window}"] = 0f;

                                }
                            }
                            // Going performance
                            string going = FeatureText.NormalizeGoing(row["Going"] as string);
                            row["Going"] = going;

                            // Ordinal going and the gap between the official
                            // reading and the weather-implied going. A positive
                            // delta means the track is softer than the weather
                            // alone would suggest (watering, drainage, covers).
                            var goingOrdinal = WeatherFeatureCalculator.GoingIndex(going);
                            row["GoingIndex"] = goingOrdinal;
                            if (goingOrdinal.HasValue &&
                                row.TryGetValue("WeatherGoingIndex", out var weatherGoingObj) &&
                                weatherGoingObj is not null)
                            {
                                row["GoingWeatherDelta"] =
                                    goingOrdinal.Value - Convert.ToDouble(weatherGoingObj, CultureInfo.InvariantCulture);
                            }
                            else
                            {
                                row["GoingWeatherDelta"] = null;
                            }

                            if (!_goingStats.TryGetValue(horseId, out var gDict))
                            {
                                gDict = new();
                                _goingStats[horseId] = gDict;
                            }
                            if (!gDict.TryGetValue(going, out var gStats))
                                gStats = (0, 0, 0f, 0f, 0);
                            row["GoingStarts"] = gStats.starts;
                            row["GoingWinRate"] = _trainer.SmoothedWinRate(gStats.wins, gStats.starts);
                            row["GoingAvgNorm"] = gStats.completedStarts > 0 ? gStats.sumNorm / gStats.completedStarts : NeutralNormPosition;
                            row["LastGoingNormPos"] = gStats.starts > 0 ? gStats.lastNorm : NeutralNormPosition;
                            var goingFeatureKey = going.Replace(" ", "");
                            row[$"LayoffNormalized_{goingFeatureKey}"] =
                                row["LayoffNormalized"] is float layoffNormalizedValue ? layoffNormalizedValue : 0f;
                            string surface = FeatureText.NormalizeSurface(row["Surface"] as string);
                            row["Surface"] = surface;
                            if (!_surfaceStats.TryGetValue(horseId, out var sDict))
                            {
                                sDict = new();
                                _surfaceStats[horseId] = sDict;
                            }
                            if (!sDict.TryGetValue(surface, out var sStats))
                                sStats = (0, 0, 0f, 0f, 0);
                            row["SurfaceStarts"] = sStats.starts;
                            row["SurfaceWinRate"] = _trainer.SmoothedWinRate(sStats.wins, sStats.starts);
                            row["SurfaceAvgNorm"] = sStats.completedStarts > 0 ? sStats.sumNorm / sStats.completedStarts : NeutralNormPosition;
                            row["LastSurfaceNormPos"] = sStats.starts > 0 ? sStats.lastNorm : NeutralNormPosition;
                            // Going + Course preference
                            int courseId = row.TryGetValue("CourseId", out var courseObj) && PreparedDataset.TryConvertToInt32(courseObj, out var courseIdValue)
                                ? courseIdValue
                            : 0;
                            if (!_courseStats.TryGetValue(horseId, out var cDict))
                            {
                                cDict = new();
                                _courseStats[horseId] = cDict;
                            }
                            if (!cDict.TryGetValue(courseId, out var cStats))
                                cStats = (0, 0, 0f, 0f, 0);
                            row["CourseStarts"] = cStats.starts;
                            row["CourseWinRate"] = _trainer.SmoothedWinRate(cStats.wins, cStats.starts);
                            row["LastCourseNormPos"] = cStats.starts > 0 ? cStats.lastNorm : NeutralNormPosition;
                            string gcKey = going + "_" + courseId;
                            if (!_goingCourseStats.TryGetValue(horseId, out var gcDict))
                            {
                                gcDict = new();
                                _goingCourseStats[horseId] = gcDict;
                            }
                            if (!gcDict.TryGetValue(gcKey, out var gcStats))
                                gcStats = (0, 0, 0f, 0f, 0);
                            row["GoingCourseStarts"] = gcStats.starts;
                            row["GoingCourseWinRate"] = _trainer.SmoothedWinRate(gcStats.wins, gcStats.starts);
                            row["GoingCourseAvgNorm"] = gcStats.completedStarts > 0 ? gcStats.sumNorm / gcStats.completedStarts : NeutralNormPosition;
                            row["LastGoingCourseNormPos"] = gcStats.starts > 0 ? gcStats.lastNorm : NeutralNormPosition;
                            // Age restriction context
                            string ageRes = FeatureText.NormalizeAgeRestriction(row["AgeRestriction"] as string);
                            row["AgeRestriction"] = ageRes;
                            if (!_ageStats.TryGetValue(horseId, out var aDict))
                            {
                                aDict = new();
                                _ageStats[horseId] = aDict;
                            }
                            if (!aDict.TryGetValue(ageRes, out var aStats))
                                aStats = (0, 0, 0f, 0f, 0);
                            row["AgeRestrictionStarts"] = aStats.starts;
                            row["AgeRestrictionWinRate"] = _trainer.SmoothedWinRate(aStats.wins, aStats.starts);
                            row["LastAgeRestrictionNormPos"] = aStats.starts > 0 ? aStats.lastNorm : NeutralNormPosition;

                            // Distance specialization
                            int distanceYards = row.TryGetValue("DistanceYards", out var distanceObj) && PreparedDataset.TryConvertToInt32(distanceObj, out var distanceValue)
                                            ? distanceValue
                                            : 0;
                            int winningMs = row.TryGetValue("WinningTimeMs", out var winningObj) && PreparedDataset.TryConvertToInt32(winningObj, out var winningValue)
                                ? winningValue
                                : 0;
                            bool speedMissing = winningMs <= 0;
                            float raceSpeed = speedMissing
                                ? 0f
                                : distanceYards / (float)winningMs;
                            row["RaceSpeed"] = raceSpeed;
                            if (!speedMissing)
                            {
                                float beaten = row["DistanceBeatenLengths"] != null ? Convert.ToSingle(row["DistanceBeatenLengths"]) : 0f;
                                float runnerTime = winningMs + beaten * MsPerLength;
                                runnerSpeed = runnerTime > 0f ? distanceYards / runnerTime : 0f;
                                row["RunnerSpeed"] = runnerSpeed;
                            }
                            else
                            {
                                runnerSpeed = 0f;
                                row["RunnerSpeed"] = 0f;
                            }
                            float speedDiff = runnerSpeed - raceSpeed;
                            row["SpeedMissing"] = speedMissing;
                            row["SpeedDiff"] = speedDiff;
                            row["SpeedRatio"] = raceSpeed != 0f ? runnerSpeed / raceSpeed : 0f;
                            string bucket = DistanceBucket(distanceYards);
                            row["DistanceBucket"] = bucket;
                            row[$"RelativeDraw_{bucket}"] =
                                row["RelativeDraw"] is float relativeDrawValue ? relativeDrawValue : 0f;
                            // Missing draws carry no draw-bias signal and must
                            // not be pooled into the draw-0 bucket.
                            row["DrawBias"] = 0f;
                            if (!drawMissing)
                            {
                                var drawKey = (courseId, bucket, draw);
                                _drawStats.TryGetValue(drawKey, out var drawStat);
                                var baseKey = (courseId, bucket);
                                _drawBaselineStats.TryGetValue(baseKey, out var baseStat);
                                row["DrawBias"] = _trainer.SmoothedWinRate(drawStat.wins, drawStat.starts) -
                                                 _trainer.SmoothedWinRate(baseStat.wins, baseStat.starts);
                            }
                            if (raceContextEnabled)
                            {
                                if (courseId > 0)
                                {
                                    var courseCode = courseId.ToString(CultureInfo.InvariantCulture);
                                    row["RaceContextCourse"] = courseCode;
                                    row["RaceContextCourseDistance"] = courseCode + "_" + bucket;
                                }
                                else
                                {
                                    row["RaceContextCourse"] = null;
                                    row["RaceContextCourseDistance"] = null;
                                }

                                row["RaceContextDrawBiasGoing"] = 0f;
                                if (!drawMissing)
                                {
                                    var drawGoingKey = (courseId, bucket, going, draw);
                                    _drawGoingStats.TryGetValue(drawGoingKey, out var drawGoingStat);
                                    var drawGoingBaselineKey = (courseId, bucket, going);
                                    _drawGoingBaselineStats.TryGetValue(drawGoingBaselineKey, out var drawGoingBaselineStat);
                                    row["RaceContextDrawBiasGoing"] =
                                        _trainer.SmoothedWinRate(drawGoingStat.wins, drawGoingStat.starts) -
                                        _trainer.SmoothedWinRate(drawGoingBaselineStat.wins, drawGoingBaselineStat.starts);
                                }
                            }
                            if (formContextEnabled)
                            {
                                AddFormContextFeatures(
                                    row,
                                    history,
                                    daysSinceLast,
                                    jockeyId,
                                    trainerId,
                                    going,
                                    courseId,
                                    bucket,
                                    distanceYards,
                                    classVal);
                            }
                            if (overseasFormEnabled)
                            {
                                List<OverseasFormEntry>? overseasHistory = null;
                                _overseasFormHistory?.TryGetValue(horseId, out overseasHistory);
                                OverseasFormFeatureBuilder.AddFeatures(
                                    row,
                                    overseasHistory,
                                    date,
                                    surface,
                                    goingOrdinal,
                                    bucket,
                                    RowString(row, "RaceType"),
                                    targetIsUkOrIrishRace,
                                    _trainer._winRateAlpha,
                                    _trainer._winRateBeta);
                            }
                            if (beatenLengthsEnabled)
                            {
                                AddBeatenLengthsHistoryFeatures(row, history);
                            }
                            if (tripAdjustedEnabled)
                            {
                                AddTripAdjustedPerformanceFeatures(row, history);
                            }
                            if (collateralFormEnabled)
                            {
                                AddCollateralFormFeatures(
                                    row,
                                    history,
                                    RowFloat(row, "FieldRatingMean"));
                            }
                            if (courseGoingResponseEnabled)
                            {
                                AddCourseGoingResponseFeatures(
                                    row,
                                    courseId,
                                    surface,
                                    goingOrdinal,
                                    RowNullableFloat(row, "WeatherGoingIndex"));
                            }
                            if (jockeyEquipmentEnabled)
                            {
                                AddJockeyEquipmentIntentFeatures(
                                    row,
                                    history,
                                    trainerId,
                                    jockeyId);
                            }
                            if (trackGeometryEnabled)
                            {
                                AddTrackGeometryFeatures(
                                    row,
                                    RowString(row, "CourseName"),
                                    RowString(row, "Title"),
                                    date);
                            }
                            if (deepFormEnabled)
                            {
                                AddDeepFormFeatures(
                                    row,
                                    history,
                                    horseId,
                                    rows,
                                    daysSinceLast);
                            }

                            // Sectional times and pedigree are post-race / pre-race
                            // information respectively. Only a horse's earlier
                            // sectionals enter these features; the current race's
                            // splits are read for the state update below and are
                            // never written into this row's feature vector.
                            var sectionalResult = (sectionalsEnabled || tripAdjustedEnabled)
                                ? ReadSectionalResultInfo(row)
                                : SectionalResultInfo.Empty;
                            if (sectionalsEnabled)
                            {
                                AddSectionalHistoryFeatures(row, history);
                            }
                            var pedigreeInfo = breedingEnabled
                                ? ReadPedigreeInfo(row)
                                : RunnerPedigreeInfo.Empty;
                            if (breedingEnabled)
                            {
                                AddPedigreeFeatures(row, pedigreeInfo, surface, going, bucket);
                            }

                            if (!_distanceBucketStats.TryGetValue(horseId, out var dDict))
                            {
                                dDict = new();
                                _distanceBucketStats[horseId] = dDict;
                            }
                            if (!dDict.TryGetValue(bucket, out var dStats))
                                dStats = (0, 0, 0f, 0f, 0);
                            row["DistanceBucketStarts"] = dStats.starts;
                            row["DistanceBucketWinRate"] = _trainer.SmoothedWinRate(dStats.wins, dStats.starts);
                            row["LastDistanceBucketNormPos"] = dStats.starts > 0 ? dStats.lastNorm : NeutralNormPosition;
                            var gdKey = (horseId, going, bucket);
                            if (!_goingDistanceStats.TryGetValue(gdKey, out var gdStats))
                                gdStats = (0, 0, 0f, 0f, 0);
                            row["GoingDistanceStarts"] = gdStats.starts;
                            row["GoingDistanceWinRate"] = _trainer.SmoothedWinRate(gdStats.wins, gdStats.starts);
                            row["GoingDistanceAvgNorm"] = gdStats.completedStarts > 0 ? gdStats.sumNorm / gdStats.completedStarts : NeutralNormPosition;
                            row["LastGoingDistanceNormPos"] = gdStats.starts > 0 ? gdStats.lastNorm : NeutralNormPosition;
                            foreach (var window in PerformanceWindows)
                            {
                                int count = Math.Min(window, history.Count);
                                if (count > 0)
                                {
                                    var recent = history.GetRange(history.Count - count, count);

                                    var goingRecent = recent.Where(h => h.Going == going).ToList();
                                    row[$"GoingWinRateLast{window}"] = _trainer.SmoothedWinRate(goingRecent.Count(h => h.Finish == 1), goingRecent.Count);
                                    var goingCompleted = goingRecent.Where(h => h.Completed).ToList();
                                    row[$"GoingAvgNormLast{window}"] = goingCompleted.Count > 0
                                        ? goingCompleted.Average(h => h.NormFinish)
                                        : NeutralNormPosition;
                                    var surfaceRecent = recent.Where(h => h.Surface == surface).ToList();
                                    row[$"SurfaceWinRateLast{window}"] = _trainer.SmoothedWinRate(surfaceRecent.Count(h => h.Finish == 1), surfaceRecent.Count);
                                    var surfaceCompleted = surfaceRecent.Where(h => h.Completed).ToList();
                                    row[$"SurfaceAvgNormLast{window}"] = surfaceCompleted.Count > 0
                                        ? surfaceCompleted.Average(h => h.NormFinish)
                                        : NeutralNormPosition;
                                    var courseRecent = recent.Where(h => h.CourseId == courseId).ToList();
                                    row[$"CourseWinRateLast{window}"] = _trainer.SmoothedWinRate(courseRecent.Count(h => h.Finish == 1), courseRecent.Count);
                                    var courseCompleted = courseRecent.Where(h => h.Completed).ToList();
                                    row[$"CourseAvgNormLast{window}"] = courseCompleted.Count > 0
                                        ? courseCompleted.Average(h => h.NormFinish)
                                        : NeutralNormPosition;

                                    var bucketRecent = recent.Where(h => h.Bucket == bucket).ToList();
                                    row[$"DistanceBucketWinRateLast{window}"] = _trainer.SmoothedWinRate(bucketRecent.Count(h => h.Finish == 1), bucketRecent.Count);
                                    var bucketCompleted = bucketRecent.Where(h => h.Completed).ToList();
                                    row[$"DistanceBucketAvgNormLast{window}"] = bucketCompleted.Count > 0
                                        ? bucketCompleted.Average(h => h.NormFinish)
                                        : NeutralNormPosition;
                                }
                                else
                                {
                                    row[$"GoingWinRateLast{window}"] = _trainer.SmoothedWinRate(0, 0);
                                    row[$"GoingAvgNormLast{window}"] = NeutralNormPosition;
                                    row[$"SurfaceWinRateLast{window}"] = _trainer.SmoothedWinRate(0, 0);
                                    row[$"SurfaceAvgNormLast{window}"] = NeutralNormPosition;
                                    row[$"CourseWinRateLast{window}"] = _trainer.SmoothedWinRate(0, 0);
                                    row[$"CourseAvgNormLast{window}"] = NeutralNormPosition;
                                    row[$"DistanceBucketWinRateLast{window}"] = _trainer.SmoothedWinRate(0, 0);
                                    row[$"DistanceBucketAvgNormLast{window}"] = NeutralNormPosition;
                                }
                            }
                            // Preferred distance deviation
                            _horseDistanceAll.TryGetValue(horseId, out var allDist);
                            _horseDistanceWins.TryGetValue(horseId, out var winDist);
                            double avgDist = allDist.count > 0 ? allDist.sum / allDist.count : distanceYards;
                            row["DistanceRatioFromAverage"] = avgDist > 0 ? distanceYards / (float)avgDist : 1f;
                            if (_horseLastDistance.TryGetValue(horseId, out var lastDist))
                                row["DistanceChangeFromLast"] = distanceYards - lastDist;
                            else
                                row["DistanceChangeFromLast"] = 0f;
                            double pref = winDist.count > 0 ? winDist.sum / winDist.count : (allDist.count > 0 ? allDist.sum / allDist.count : distanceYards);
                            row["DistanceFromPreferred"] = (float)Math.Abs(distanceYards - pref);

                            // Trainer statistics
                            if (trainerId.HasValue)
                            {
                                if (!_trainerSurfaceStats.TryGetValue(trainerId.Value, out var tsDict))
                                {
                                    tsDict = new();
                                    _trainerSurfaceStats[trainerId.Value] = tsDict;
                                }
                                if (!tsDict.TryGetValue(surface, out var tsStats))
                                    tsStats = (0, 0, 0f, 0f, 0);
                                row["TrainerSurfaceWinRate"] = _trainer.SmoothedWinRate(tsStats.wins, tsStats.starts);
                                row["TrainerSurfaceAvgNorm"] = tsStats.completedStarts > 0 ? tsStats.sumNorm / tsStats.completedStarts : 0f;
                                row["LastTrainerSurfaceNormPos"] = tsStats.lastNorm;

                                if (!_trainerGoingStats.TryGetValue(trainerId.Value, out var tgDict))
                                {
                                    tgDict = new();
                                    _trainerGoingStats[trainerId.Value] = tgDict;
                                }
                                if (!tgDict.TryGetValue(going, out var tgStats))
                                    tgStats = (0, 0, 0f, 0f, 0);
                                row["TrainerGoingWinRate"] = _trainer.SmoothedWinRate(tgStats.wins, tgStats.starts);
                                row["TrainerGoingAvgNorm"] = tgStats.completedStarts > 0 ? tgStats.sumNorm / tgStats.completedStarts : 0f;
                                row["LastTrainerGoingNormPos"] = tgStats.lastNorm;

                                if (!_trainerDistanceStats.TryGetValue(trainerId.Value, out var tdDict))
                                {
                                    tdDict = new();
                                    _trainerDistanceStats[trainerId.Value] = tdDict;
                                }
                                if (!tdDict.TryGetValue(bucket, out var tdStats))
                                    tdStats = (0, 0, 0f, 0f, 0);
                                row["TrainerDistanceBucketWinRate"] = _trainer.SmoothedWinRate(tdStats.wins, tdStats.starts);
                                row["TrainerDistanceBucketAvgNorm"] = tdStats.completedStarts > 0 ? tdStats.sumNorm / tdStats.completedStarts : 0f;
                                row["LastTrainerDistanceBucketNormPos"] = tdStats.lastNorm;
                                if (!_trainerStats.TryGetValue(trainerId.Value, out var trainerStat))
                                    trainerStat = new RollingStat();
                                while (trainerStat.Recent.Count > 0 &&
                                                        (date - trainerStat.Recent.Peek().date).TotalDays > TrainerJockeyRecentDays)
                                    trainerStat.Recent.Dequeue();

                                var tRecent = trainerStat.Recent.ToList();
                                int tCount = Math.Min(tRecent.Count, TrainerJockeyRecentStarts);
                                int tWinsRecent = tRecent.Skip(tRecent.Count - tCount).Count(r => r.win);
                                row[$"TrainerWinRateLast{TrainerJockeyRecentStarts}"] = _trainer.SmoothedWinRate(tWinsRecent, tCount);
                                row["TrainerWinRateRecentDays"] = _trainer.SmoothedWinRate(tRecent.Count(r => r.win), tRecent.Count);
                                row["TrainerWinRate"] = _trainer.SmoothedWinRate(trainerStat.Wins, trainerStat.Starts);
                            }
                            else
                            {
                                row["TrainerWinRate"] = 0f;
                                row[$"TrainerWinRateLast{TrainerJockeyRecentStarts}"] = 0f;
                                row["TrainerWinRateRecentDays"] = 0f;
                                row["TrainerSurfaceWinRate"] = 0f;
                                row["TrainerSurfaceAvgNorm"] = 0f;
                                row["LastTrainerSurfaceNormPos"] = 0f;
                                row["TrainerGoingWinRate"] = 0f;
                                row["TrainerGoingAvgNorm"] = 0f;
                                row["LastTrainerGoingNormPos"] = 0f;
                                row["TrainerDistanceBucketWinRate"] = 0f;
                                row["TrainerDistanceBucketAvgNorm"] = 0f;
                                row["LastTrainerDistanceBucketNormPos"] = 0f;
                            }
                            if (jockeyId.HasValue)
                            {
                                if (!_jockeySurfaceStats.TryGetValue(jockeyId.Value, out var jsDict))
                                {
                                    jsDict = new();
                                    _jockeySurfaceStats[jockeyId.Value] = jsDict;
                                }
                                if (!jsDict.TryGetValue(surface, out var jsStats))
                                    jsStats = (0, 0, 0f, 0f, 0);
                                row["JockeySurfaceStarts"] = jsStats.starts;
                                row["JockeySurfaceWinRate"] = _trainer.SmoothedWinRate(jsStats.wins, jsStats.starts);
                                row["JockeySurfaceAvgNorm"] = jsStats.completedStarts > 0 ? jsStats.sumNorm / jsStats.completedStarts : NeutralNormPosition;
                                row["LastJockeySurfaceNormPos"] = jsStats.starts > 0 ? jsStats.lastNorm : NeutralNormPosition;

                                if (!_jockeyGoingStats.TryGetValue(jockeyId.Value, out var jgDict))
                                {
                                    jgDict = new();
                                    _jockeyGoingStats[jockeyId.Value] = jgDict;
                                }
                                if (!jgDict.TryGetValue(going, out var jgStats))
                                    jgStats = (0, 0, 0f, 0f, 0);
                                row["JockeyGoingStarts"] = jgStats.starts;
                                row["JockeyGoingWinRate"] = _trainer.SmoothedWinRate(jgStats.wins, jgStats.starts);
                                row["JockeyGoingAvgNorm"] = jgStats.completedStarts > 0 ? jgStats.sumNorm / jgStats.completedStarts : NeutralNormPosition;
                                row["LastJockeyGoingNormPos"] = jgStats.starts > 0 ? jgStats.lastNorm : NeutralNormPosition;

                                if (!_jockeyDistanceStats.TryGetValue(jockeyId.Value, out var jdDict))
                                {
                                    jdDict = new();
                                    _jockeyDistanceStats[jockeyId.Value] = jdDict;
                                }
                                if (!jdDict.TryGetValue(bucket, out var jdStats))
                                    jdStats = (0, 0, 0f, 0f, 0);
                                row["JockeyDistanceBucketStarts"] = jdStats.starts;
                                row["JockeyDistanceBucketWinRate"] = _trainer.SmoothedWinRate(jdStats.wins, jdStats.starts);
                                row["JockeyDistanceBucketAvgNorm"] = jdStats.completedStarts > 0 ? jdStats.sumNorm / jdStats.completedStarts : NeutralNormPosition;
                                row["LastJockeyDistanceBucketNormPos"] = jdStats.starts > 0 ? jdStats.lastNorm : NeutralNormPosition;
                                var jockeyGoingDistanceKey = (jockeyId.Value, going, bucket);
                                if (!_jockeyGoingDistanceStats.TryGetValue(jockeyGoingDistanceKey, out var jockeyGoingDistanceStat))
                                    jockeyGoingDistanceStat = (0, 0, 0f, 0f, 0);
                                row["JockeyGoingDistanceStarts"] = jockeyGoingDistanceStat.starts;
                                row["JockeyGoingDistanceWinRate"] = _trainer.SmoothedWinRate(jockeyGoingDistanceStat.wins, jockeyGoingDistanceStat.starts);
                                row["JockeyGoingDistanceAvgNorm"] = jockeyGoingDistanceStat.completedStarts > 0
                                    ? jockeyGoingDistanceStat.sumNorm / jockeyGoingDistanceStat.completedStarts
                                    : NeutralNormPosition;
                                row["LastJockeyGoingDistanceNormPos"] = jockeyGoingDistanceStat.starts > 0
                                    ? jockeyGoingDistanceStat.lastNorm
                                    : NeutralNormPosition;
                                if (!_jockeyStats.TryGetValue(jockeyId.Value, out var jockeyStat))
                                    jockeyStat = new RollingStat();

                                while (jockeyStat.Recent.Count > 0 &&
                                       (date - jockeyStat.Recent.Peek().date).TotalDays > TrainerJockeyRecentDays)
                                    jockeyStat.Recent.Dequeue();

                                var jRecent = jockeyStat.Recent.ToList();
                                int jCount = Math.Min(jRecent.Count, TrainerJockeyRecentStarts);
                                int jWinsRecent = jRecent.Skip(jRecent.Count - jCount).Count(r => r.win);
                                row[$"JockeyWinRateLast{TrainerJockeyRecentStarts}"] = _trainer.SmoothedWinRate(jWinsRecent, jCount);
                                row["JockeyWinRateRecentDays"] = _trainer.SmoothedWinRate(jRecent.Count(r => r.win), jRecent.Count);
                                row["JockeyWinRate"] = _trainer.SmoothedWinRate(jockeyStat.Wins, jockeyStat.Starts);
                            }
                            else
                            {
                                row["JockeyWinRate"] = 0f;
                                row[$"JockeyWinRateLast{TrainerJockeyRecentStarts}"] = 0f;
                                row["JockeyWinRateRecentDays"] = 0f;
                                row["JockeySurfaceStarts"] = 0;
                                row["JockeySurfaceWinRate"] = 0f;
                                row["JockeySurfaceAvgNorm"] = NeutralNormPosition;
                                row["LastJockeySurfaceNormPos"] = NeutralNormPosition;
                                row["JockeyGoingStarts"] = 0;
                                row["JockeyGoingWinRate"] = 0f;
                                row["JockeyGoingAvgNorm"] = NeutralNormPosition;
                                row["LastJockeyGoingNormPos"] = NeutralNormPosition;
                                row["JockeyDistanceBucketStarts"] = 0;
                                row["JockeyDistanceBucketWinRate"] = 0f;
                                row["JockeyDistanceBucketAvgNorm"] = NeutralNormPosition;
                                row["LastJockeyDistanceBucketNormPos"] = NeutralNormPosition;
                                row["JockeyGoingDistanceStarts"] = 0;
                                row["JockeyGoingDistanceWinRate"] = 0f;
                                row["JockeyGoingDistanceAvgNorm"] = NeutralNormPosition;
                                row["LastJockeyGoingDistanceNormPos"] = NeutralNormPosition;
                            }
                            if (trainerId.HasValue)
                            {
                                var tcKey = (trainerId.Value, courseId);
                                _trainerCourseStats.TryGetValue(tcKey, out var tcStat);
                                row["TrainerCourseWinRate"] = _trainer.SmoothedWinRate(tcStat.wins, tcStat.starts);
                            }
                            else
                            {
                                row["TrainerCourseWinRate"] = 0f;
                            }
                            if (jockeyId.HasValue)
                            {
                                var jcKey = (jockeyId.Value, courseId);
                                if (!_jockeyCourseStats.TryGetValue(jcKey, out var jcStat))
                                {
                                    jcStat = (0, 0);
                                }
                                row["JockeyCourseStarts"] = jcStat.starts;
                                row["JockeyCourseWinRate"] = _trainer.SmoothedWinRate(jcStat.wins, jcStat.starts);
                            }
                            else
                            {
                                row["JockeyCourseStarts"] = 0;
                                row["JockeyCourseWinRate"] = 0f;
                            }
                            if (trainerId.HasValue && jockeyId.HasValue)
                            {
                                var pairKey = (trainerId.Value, jockeyId.Value);
                                if (!_trainerJockeyStats.TryGetValue(pairKey, out var pairStat))
                                    pairStat = (0, 0);
                                row["TrainerJockeyWinRate"] = _trainer.SmoothedWinRate(pairStat.wins, pairStat.starts);
                                var trainerJockeySurfaceKey = (trainerId.Value, jockeyId.Value, surface);
                                if (!_trainerJockeySurfaceStats.TryGetValue(trainerJockeySurfaceKey, out var pairSurfaceStat))
                                    pairSurfaceStat = (0, 0);
                                row["TrainerJockeySurfaceWinRate"] =
                                    _trainer.SmoothedWinRate(pairSurfaceStat.wins, pairSurfaceStat.starts);
                            }
                            else
                            {
                                row["TrainerJockeyWinRate"] = 0f;
                                row["TrainerJockeySurfaceWinRate"] = 0f;
                            }
                            if (marketAdjustedEnabled)
                            {
                                AddMarketAdjustedConnectionFeatures(
                                    row,
                                    trainerId,
                                    jockeyId,
                                    date,
                                    courseId,
                                    going,
                                    bucket,
                                    classVal);
                            }
                            float normFinish = (finish.HasValue && runnerCount > 1)
                                ? (runnerCount - finish.Value) / (float)(runnerCount - 1)
                                : 0f;
                            // The result of the current race is captured for the
                            // next run's features. A winner has no beaten-length
                            // text, so treat it as 0 lengths known rather than
                            // missing; every other non-finisher stays unknown.
                            bool beatenLengthsKnown = RowBool(row, "DistanceBeatenKnown") ||
                                                      (finish.HasValue && finish.Value == 1);
                            float beatenLengths = beatenLengthsKnown
                                ? RowFloat(row, "DistanceBeatenLengths")
                                : 0f;
                            float? performanceRating = tripAdjustedEnabled
                                ? ComputeTripAdjustedPerformanceRating(
                                    finish,
                                    runnerCount,
                                    normFinish,
                                    beatenLengths,
                                    beatenLengthsKnown,
                                    distanceYards,
                                    sectionalResult.HasSectional,
                                    sectionalResult.Last3FPercentile,
                                    sectionalResult.FinishSpeedPct,
                                    sectionalResult.ClosingPositionNorm,
                                    paceInfo.TroubleInRunning,
                                    paceInfo.JumpError,
                                    paceInfo.SlowStart,
                                    paceInfo.Keen,
                                    paceInfo.Position,
                                    paceInfo.HeldUp,
                                    contestedRacePace,
                                    goingOrdinal,
                                    classVal,
                                    weightMissing,
                                    weight - raceStat.AvgWeight,
                                    drawMissing,
                                    RowFloat(row, "DrawBias"))
                                : null;

                            bool marketProbabilityKnown = marketUsable &&
                                                          pricedRunners == rowCount &&
                                                          float.IsFinite(marketProbabilities[rowIndex]) &&
                                                          marketProbabilities[rowIndex] > 0f &&
                                                          marketProbabilities[rowIndex] <= 1f;
                            float marketProbability = marketProbabilityKnown
                                ? marketProbabilities[rowIndex]
                                : 0f;
                            updates.Add(new RunnerUpdate(
                                horseId,
                                date,
                                finish,
                                normFinish,
                                finish.HasValue && finish.Value == 1,
                                going,
                                surface,
                                courseId,
                                bucket,
                                classVal,
                                ageRes,
                                speedMissing ? (float?)null : runnerSpeed,
                                speedMissing ? (float?)null : speedDiff,
                                beatenLengths,
                                beatenLengthsKnown,
                                age,
                                ratingMissing ? null : rating,
                                weightMissing ? (float?)null : weight,
                                distanceYards,
                                draw,
                                !drawMissing,
                                trainerId,
                                jockeyId,
                                marketProbabilityKnown,
                                marketProbability,
                                paceInfo,
                                RowString(row, "Headgear"),
                                RowString(row, "Medication"),
                                sectionalResult.HasSectional,
                                sectionalResult.FinishSpeedPct,
                                sectionalResult.Last3FPercentile,
                                sectionalResult.Last3FSeconds,
                                sectionalResult.EarlyPositionNorm,
                                sectionalResult.ClosingPositionNorm,
                                sectionalResult.PaceStyle,
                                pedigreeInfo.SireKey,
                                pedigreeInfo.DamKey,
                                pedigreeInfo.DamSireKey,
                                performanceRating,
                                goingOrdinal.HasValue ? (float?)goingOrdinal.Value : null,
                                RowNullableFloat(row, "WeatherGoingIndex")));
                        }
                    }
                var updates = new List<RunnerUpdate>(rows.Count);
                if (!includeRace)
                {
                    // Historical state replay only advances rolling state; none
                    // of this race's feature vectors are ever read back, so skip
                    // the expensive per-runner feature dictionary construction.
                    ProcessRowsForStateOnly(
                        rows,
                        updates,
                        raceStat,
                        marketProbabilities,
                        marketUsable,
                        pricedRunners,
                        contestedRacePace);
                }
                else
                {
                    ProcessRows(updates);
                }

                if (_activeFeatureBlocks.HasFlag(FeatureBlocks.MarketMovement))
                {
                    PriceMovementFeatures.AddFeatures(
                        rows,
                        marketPrices,
                        marketProbabilities,
                        marketRanks,
                        openingPrices,
                        openingRankRelative,
                        openingUsable,
                        marketSourceCode);
                }

                Action? deferredCommit = null;
                if (updateState)
                {
                    deferredCommit = () =>
                    {
                        ApplyUpdates(updates);
                        UpdateMeetingState();
                    };
                }

                if (!includeRace)
                {
                    if (updateState)
                    {
                        if (deferCommit)
                        {
                            return deferredCommit;
                        }

                        deferredCommit!.Invoke();
                    }
                    return null;
                }

                // Relative features are only needed for encoded races, not for
                // races that merely advance the rolling state.
                AddRaceRelativeFeatures(
                    rows,
                    marketProbabilities,
                    marketRanks,
                    marketUsable,
                    rowCount,
                    paceFeaturesEnabled,
                    _activeFeatureBlocks);

                float raceAvgSpeed = rows
                                        .Select(r => r.ContainsKey("AvgSpeedLast5") && r["AvgSpeedLast5"] != null ? Convert.ToSingle(r["AvgSpeedLast5"]) : 0f)
                                        .DefaultIfEmpty(0f)
                                        .Average();
                float raceAvgWinRate = rows
                    .Select(r => r.ContainsKey("WinRateLast5") && r["WinRateLast5"] != null ? Convert.ToSingle(r["WinRateLast5"]) : 0f)
                    .DefaultIfEmpty(0f)
                    .Average();

                foreach (var raceRow in rows)
                {
                    raceRow["RaceAvgSpeedLast5"] = raceAvgSpeed;
                    raceRow["RaceAvgWinRateLast5"] = raceAvgWinRate;
                }

                if (updateState && deferredCommit is not null && !deferCommit)
                {
                    // Features were computed above from the state as it existed
                    // before this race. Apply the state changes only after every
                    // runner has been encoded, so a result can never leak into its
                    // own features (and no second feature pass is needed). When
                    // called with deferCommit the caller applies the returned
                    // commit after every race at the same scheduled off time has
                    // been featurised.
                    deferredCommit.Invoke();
                    deferredCommit = null;
                }

                foreach (var raceRow in rows)
                {
                    TrimRunnerRow(raceRow, _identifierKeys);
                }

                return deferredCommit;
            }

            /// <summary>
            /// Fast path for chronological history that only advances rolling
            /// state (includeRace=false). It extracts exactly the result/context
            /// fields needed to build <see cref="RunnerUpdate"/> values and skips
            /// writing the hundreds of per-runner feature columns, which speeds
            /// up live-state warm-up on a full history database.
            /// </summary>
            private void ProcessRowsForStateOnly(
                List<Dictionary<string, object?>> rows,
                List<RunnerUpdate> updates,
                RaceStats raceStat,
                float[] marketProbabilities,
                bool marketUsable,
                int pricedRunners,
                bool contestedRacePace)
            {
                bool sectionalsEnabled = IsBlockEnabled(FeatureBlocks.Sectionals);
                bool breedingEnabled = IsBlockEnabled(FeatureBlocks.Breeding);
                bool tripAdjustedEnabled = IsBlockEnabled(FeatureBlocks.TripAdjustedPerformance);
                int rowCount = rows.Count;

                for (int rowIndex = 0; rowIndex < rowCount; rowIndex++)
                {
                    var row = rows[rowIndex];
                    int horseId = PreparedDataset.GetRequiredInt32(row, "HorseId");
                    DateTime date = row["RaceDate"] is DateTime raceDateValue ? raceDateValue : default;
                    var paceInfo = ReadRunStyleInfo(row);
                    short? finish = row["FinishPos"] != null
                        ? (short?)Convert.ToInt16(row["FinishPos"])
                        : null;
                    int runnerCount = row.TryGetValue("RunnerCount", out var runnerCountObj) &&
                                      PreparedDataset.TryConvertToInt32(runnerCountObj, out var runnerValue)
                        ? runnerValue
                        : raceStat.RunnerCount;
                    int? trainerId = row.TryGetValue("TrainerId", out var tObj) &&
                                     PreparedDataset.TryConvertToInt32(tObj, out var trainerValue)
                        ? trainerValue
                        : (int?)null;
                    int? jockeyId = row.TryGetValue("JockeyId", out var jObj) &&
                                    PreparedDataset.TryConvertToInt32(jObj, out var jockeyValue)
                        ? jockeyValue
                        : (int?)null;

                    bool drawMissing = row["Draw"] == null;
                    int draw = 0;
                    if (!drawMissing && !PreparedDataset.TryConvertToInt32(row["Draw"], out draw))
                    {
                        drawMissing = true;
                    }

                    bool weightMissing = row["WeightLbs"] == null;
                    float weight = weightMissing ? 0f : Convert.ToSingle(row["WeightLbs"]);
                    bool ratingMissing = !(row.TryGetValue("OfficialRating", out var ratingObj) &&
                                           ratingObj != null);
                    float rating = ratingMissing ? raceStat.AvgRating : Convert.ToSingle(ratingObj);
                    int age = row.TryGetValue("Age", out var ageObj) &&
                              PreparedDataset.TryConvertToInt32(ageObj, out var ageValue)
                        ? ageValue
                        : 0;
                    int classVal = row.TryGetValue("Class", out var classObj) &&
                                   PreparedDataset.TryConvertToInt32(classObj, out var classValue)
                        ? classValue
                        : 0;

                    string going = FeatureText.NormalizeGoing(row["Going"] as string);
                    var goingOrdinal = WeatherFeatureCalculator.GoingIndex(going);
                    string surface = FeatureText.NormalizeSurface(row["Surface"] as string);
                    int courseId = row.TryGetValue("CourseId", out var courseObj) &&
                                   PreparedDataset.TryConvertToInt32(courseObj, out var courseIdValue)
                        ? courseIdValue
                        : 0;
                    string ageRes = FeatureText.NormalizeAgeRestriction(row["AgeRestriction"] as string);
                    int distanceYards = row.TryGetValue("DistanceYards", out var distanceObj) &&
                                        PreparedDataset.TryConvertToInt32(distanceObj, out var distanceValue)
                        ? distanceValue
                        : 0;
                    int winningMs = row.TryGetValue("WinningTimeMs", out var winningObj) &&
                                    PreparedDataset.TryConvertToInt32(winningObj, out var winningValue)
                        ? winningValue
                        : 0;
                    bool speedMissing = winningMs <= 0;
                    float raceSpeed = speedMissing ? 0f : distanceYards / (float)winningMs;
                    float runnerSpeed = 0f;
                    if (!speedMissing)
                    {
                        float beaten = row["DistanceBeatenLengths"] != null
                            ? Convert.ToSingle(row["DistanceBeatenLengths"])
                            : 0f;
                        float runnerTime = winningMs + beaten * MsPerLength;
                        runnerSpeed = runnerTime > 0f ? distanceYards / runnerTime : 0f;
                    }

                    float speedDiff = runnerSpeed - raceSpeed;
                    string bucket = DistanceBucket(distanceYards);
                    var sectionalResult = (sectionalsEnabled || tripAdjustedEnabled)
                        ? ReadSectionalResultInfo(row)
                        : SectionalResultInfo.Empty;
                    var pedigreeInfo = breedingEnabled
                        ? ReadPedigreeInfo(row)
                        : RunnerPedigreeInfo.Empty;
                    float normFinish = (finish.HasValue && runnerCount > 1)
                        ? (runnerCount - finish.Value) / (float)(runnerCount - 1)
                        : 0f;
                    bool beatenLengthsKnown = RowBool(row, "DistanceBeatenKnown") ||
                                              (finish.HasValue && finish.Value == 1);
                    float beatenLengths = beatenLengthsKnown
                        ? RowFloat(row, "DistanceBeatenLengths")
                        : 0f;
                    float? performanceRating = null;
                    if (tripAdjustedEnabled)
                    {
                        float drawBias = 0f;
                        if (!drawMissing)
                        {
                            var drawKey = (courseId, bucket, draw);
                            _drawStats.TryGetValue(drawKey, out var drawStat);
                            var baseKey = (courseId, bucket);
                            _drawBaselineStats.TryGetValue(baseKey, out var baseStat);
                            drawBias = _trainer.SmoothedWinRate(drawStat.wins, drawStat.starts) -
                                       _trainer.SmoothedWinRate(baseStat.wins, baseStat.starts);
                        }

                        performanceRating = ComputeTripAdjustedPerformanceRating(
                            finish,
                            runnerCount,
                            normFinish,
                            beatenLengths,
                            beatenLengthsKnown,
                            distanceYards,
                            sectionalResult.HasSectional,
                            sectionalResult.Last3FPercentile,
                            sectionalResult.FinishSpeedPct,
                            sectionalResult.ClosingPositionNorm,
                            paceInfo.TroubleInRunning,
                            paceInfo.JumpError,
                            paceInfo.SlowStart,
                            paceInfo.Keen,
                            paceInfo.Position,
                            paceInfo.HeldUp,
                            contestedRacePace,
                            goingOrdinal,
                            classVal,
                            weightMissing,
                            weight - raceStat.AvgWeight,
                            drawMissing,
                            drawBias);
                    }

                    bool marketProbabilityKnown = marketUsable &&
                                                  pricedRunners == rowCount &&
                                                  float.IsFinite(marketProbabilities[rowIndex]) &&
                                                  marketProbabilities[rowIndex] > 0f &&
                                                  marketProbabilities[rowIndex] <= 1f;
                    float marketProbability = marketProbabilityKnown
                        ? marketProbabilities[rowIndex]
                        : 0f;
                    updates.Add(new RunnerUpdate(
                        horseId,
                        date,
                        finish,
                        normFinish,
                        finish.HasValue && finish.Value == 1,
                        going,
                        surface,
                        courseId,
                        bucket,
                        classVal,
                        ageRes,
                        speedMissing ? (float?)null : runnerSpeed,
                        speedMissing ? (float?)null : speedDiff,
                        beatenLengths,
                        beatenLengthsKnown,
                        age,
                        ratingMissing ? null : rating,
                        weightMissing ? (float?)null : weight,
                        distanceYards,
                        draw,
                        !drawMissing,
                        trainerId,
                        jockeyId,
                        marketProbabilityKnown,
                        marketProbability,
                        paceInfo,
                        RowString(row, "Headgear"),
                        RowString(row, "Medication"),
                        sectionalResult.HasSectional,
                        sectionalResult.FinishSpeedPct,
                        sectionalResult.Last3FPercentile,
                        sectionalResult.Last3FSeconds,
                        sectionalResult.EarlyPositionNorm,
                        sectionalResult.ClosingPositionNorm,
                        sectionalResult.PaceStyle,
                        pedigreeInfo.SireKey,
                        pedigreeInfo.DamKey,
                        pedigreeInfo.DamSireKey,
                        performanceRating,
                        goingOrdinal.HasValue ? (float?)goingOrdinal.Value : null,
                        RowNullableFloat(row, "WeatherGoingIndex")));
                }
            }

            /// <summary>
            /// Adds features that describe a runner relative to the rest of its
            /// race. A pointwise MLP otherwise has to learn comparisons such as
            /// "is this the favourite?" or "is this the best recent form in the
            /// field?" from absolute values, which is much harder.
            /// </summary>
            private static void AddRaceRelativeFeatures(
                List<Dictionary<string, object?>> rows,
                float[] marketProbabilities,
                int[] marketRanks,
                bool marketUsable,
                int rowCount,
                bool enablePaceFeatures,
                FeatureBlocks activeFeatureBlocks)
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    rows[i]["MarketProbRank"] = marketUsable && marketRanks[i] > 0 ? marketRanks[i] : 0;
                    rows[i]["IsFavourite"] = marketUsable && marketRanks[i] == 1;
                    rows[i]["MarketProbGapToNext"] = 0f;
                    rows[i]["MarketProbGapToLeader"] = 0f;
                }

                if (marketUsable && rowCount > 0)
                {
                    var priced = Enumerable.Range(0, rows.Count)
                        .Where(i => marketProbabilities[i] > 0f)
                        .OrderByDescending(i => marketProbabilities[i])
                        .ToList();

                    // Gaps are between distinct probability groups: tied
                    // runners share the same gap to the next distinct price.
                    for (int rank = 0; rank < priced.Count;)
                    {
                        int groupEnd = rank;
                        while (groupEnd + 1 < priced.Count &&
                               marketProbabilities[priced[groupEnd + 1]] ==
                               marketProbabilities[priced[rank]])
                        {
                            groupEnd++;
                        }

                        float probability = marketProbabilities[priced[rank]];
                        float gapToNext = groupEnd + 1 < priced.Count
                            ? probability - marketProbabilities[priced[groupEnd + 1]]
                            : 0f;
                        float gapToLeader = probability - marketProbabilities[priced[0]];
                        for (int k = rank; k <= groupEnd; k++)
                        {
                            int index = priced[k];
                            rows[index]["MarketProbGapToNext"] = Math.Max(0f, gapToNext);
                            rows[index]["MarketProbGapToLeader"] = Math.Max(0f, gapToLeader);
                        }

                        rank = groupEnd + 1;
                    }
                }

                if (enablePaceFeatures)
                {
                    AddFieldFormFeatures(rows);
                    AddPaceFieldFeatures(rows);
                    AddPaceScenarioFeatures(rows);
                }

                AddRankRelative(rows, "WinRateLast5", "WinRateLast5RankRelative");
                AddRankRelative(rows, "AvgNormPosLast5", "AvgNormPosLast5RankRelative");
                if (enablePaceFeatures)
                {
                    AddRankRelative(rows, "FrontRunRateLast5", "FrontRunRateRankRelative");
                    AddRankRelative(rows, "ProminentRateLast5", "ProminentRateRankRelative");
                    AddRankRelative(rows, "HeldUpRateLast5", "HeldUpRateRankRelative");
                    AddRankRelative(rows, "AvgPaceScoreLast5", "AvgPaceScoreRankRelative");
                }
                AddRankRelative(rows, "JockeyWinRate", "JockeyWinRateRankRelative");
                AddRankRelative(rows, "JockeyGoingDistanceWinRate", "JockeyGoingDistanceWinRateRankRelative");
                AddRankRelative(rows, "CareerStarts", "CareerStartsRankRelative");
                AddRankRelative(rows, "AvgSpeedLast5", "AvgSpeedLast5RankRelative");
                AddRankRelative(rows, "OfficialRating", "OfficialRatingRankRelative");
                AddRankRelative(rows, "ClassWinRate", "ClassWinRateRankRelative");
                AddRankRelative(rows, "GoingWinRate", "GoingWinRateRankRelative");
                AddRankRelative(rows, "DistanceBucketWinRate", "DistanceBucketWinRateRankRelative");
                AddRankRelative(rows, "RecentImprovement", "RecentImprovementRankRelative");

                if (activeFeatureBlocks.HasFlag(FeatureBlocks.Sectionals))
                {
                    AddSectionalFieldFeatures(rows);
                    AddRankRelative(rows, "SectionalAvgFinishSpeedPctLast5", "SectionalFinishSpeedRankRelative");
                    AddRankRelative(rows, "SectionalAvgLast3FPercentileLast5", "SectionalLast3FPercentileRankRelative");
                    AddRankRelative(rows, "SectionalAvgClosingRankNormLast5", "SectionalClosingRankRankRelative");
                }
                if (activeFeatureBlocks.HasFlag(FeatureBlocks.Breeding))
                {
                    AddPedigreeFieldFeatures(rows);
                    AddRankRelative(rows, "PedigreeSireWinRate", "PedigreeSireWinRateRankRelative");
                    AddRankRelative(rows, "PedigreeDamWinRate", "PedigreeDamWinRateRankRelative");
                }
                if (activeFeatureBlocks.HasFlag(FeatureBlocks.BeatenLengths))
                {
                    AddBeatenLengthsFieldFeatures(rows);
                }
                if (activeFeatureBlocks.HasFlag(FeatureBlocks.OverseasForm))
                {
                    AddOverseasFieldFeatures(rows);
                }

                // Positive values mean the market ranks the runner worse than
                // the form figures do (a potential value signal); negative
                // values mean the market likes it more than the form does.
                AddRankDifference(rows, "MarketProbRankRelative", "WinRateLast5RankRelative", "MarketRankMinusWinRateRank");
                AddRankDifference(rows, "MarketProbRankRelative", "AvgNormPosLast5RankRelative", "MarketRankMinusAvgNormRank");
                AddRankDifference(rows, "MarketProbRankRelative", "ClassWinRateRankRelative", "MarketRankMinusClassRank");
                if (enablePaceFeatures)
                {
                    AddRankDifference(rows, "MarketProbRankRelative", "FrontRunRateRankRelative", "MarketRankMinusFrontRunRank");
                    AddRankDifference(rows, "MarketProbRankRelative", "ProminentRateRankRelative", "MarketRankMinusProminentRank");
                }
            }

            private static void AddFieldFormFeatures(List<Dictionary<string, object?>> rows)
            {
                int count = rows.Count;
                var speeds = new List<float>(count);
                var winRates = new List<float>(count);
                var normPositions = new List<float>(count);

                foreach (var row in rows)
                {
                    if (RowBool(row, "HasSpeedHistory"))
                    {
                        speeds.Add(RowFloat(row, "AvgSpeedLast5"));
                    }

                    winRates.Add(RowFloat(row, "WinRateLast5"));
                    normPositions.Add(RowFloat(row, "AvgNormPosLast5", NeutralNormPosition));
                }

                float maxSpeed = speeds.Count > 0 ? speeds.Max() : 0f;
                float minSpeed = speeds.Count > 0 ? speeds.Min() : 0f;
                float meanSpeed = speeds.Count > 0 ? speeds.Average() : 0f;
                float maxWinRate = winRates.Count > 0 ? winRates.Max() : 0f;
                float minWinRate = winRates.Count > 0 ? winRates.Min() : 0f;
                float meanWinRate = winRates.Count > 0 ? winRates.Average() : 0f;
                float maxNorm = normPositions.Count > 0 ? normPositions.Max() : NeutralNormPosition;
                float minNorm = normPositions.Count > 0 ? normPositions.Min() : NeutralNormPosition;
                float meanNorm = normPositions.Count > 0 ? normPositions.Average() : NeutralNormPosition;

                foreach (var row in rows)
                {
                    row["FieldMaxAvgSpeedLast5"] = maxSpeed;
                    row["FieldMinAvgSpeedLast5"] = minSpeed;
                    row["FieldMeanAvgSpeedLast5"] = meanSpeed;
                    row["FieldMaxWinRateLast5"] = maxWinRate;
                    row["FieldMinWinRateLast5"] = minWinRate;
                    row["FieldMeanWinRateLast5"] = meanWinRate;
                    row["FieldMaxAvgNormPosLast5"] = maxNorm;
                    row["FieldMinAvgNormPosLast5"] = minNorm;
                    row["FieldMeanAvgNormPosLast5"] = meanNorm;
                    row["KnownSpeedRunnerCount"] = speeds.Count;

                    row["OwnAvgSpeedMinusFieldMean"] = RowBool(row, "HasSpeedHistory")
                        ? RowFloat(row, "AvgSpeedLast5") - meanSpeed
                        : 0f;
                    row["OwnWinRateMinusFieldMean"] = RowFloat(row, "WinRateLast5") - meanWinRate;
                    row["OwnAvgNormPosMinusFieldMean"] =
                        RowFloat(row, "AvgNormPosLast5", NeutralNormPosition) - meanNorm;
                }
            }

            private static void AddPaceFieldFeatures(List<Dictionary<string, object?>> rows)
            {
                int count = rows.Count;
                var front = new float[count];
                var prominent = new float[count];
                var heldUp = new float[count];
                var known = new bool[count];

                for (int i = 0; i < count; i++)
                {
                    known[i] = RowFloat(rows[i], "PaceStartsLast5") > 0f;
                    front[i] = RowFloat(rows[i], "FrontRunRateLast5", FrontRunPrior);
                    prominent[i] = RowFloat(rows[i], "ProminentRateLast5", ProminentPrior);
                    heldUp[i] = RowFloat(rows[i], "HeldUpRateLast5", HeldUpPrior);
                }

                var knownIndices = Enumerable.Range(0, count).Where(i => known[i]).ToList();
                int frontCount = knownIndices.Count(i => front[i] >= FrontRunnerThreshold);
                int prominentCount = knownIndices.Count(i => prominent[i] >= ProminentRunnerThreshold);
                int heldUpCount = knownIndices.Count(i => heldUp[i] >= 0.5f);
                float frontSum = knownIndices.Sum(i => front[i]);
                float prominentSum = knownIndices.Sum(i => prominent[i]);
                float heldUpSum = knownIndices.Sum(i => heldUp[i]);
                float maxFront = knownIndices.Count > 0 ? knownIndices.Max(i => front[i]) : 0f;
                float minFront = knownIndices.Count > 0 ? knownIndices.Min(i => front[i]) : 0f;
                float meanFront = knownIndices.Count > 0 ? frontSum / knownIndices.Count : 0f;
                float maxProminent = knownIndices.Count > 0 ? knownIndices.Max(i => prominent[i]) : 0f;
                float minProminent = knownIndices.Count > 0 ? knownIndices.Min(i => prominent[i]) : 0f;
                float meanProminent = knownIndices.Count > 0 ? prominentSum / knownIndices.Count : 0f;
                float maxHeldUp = knownIndices.Count > 0 ? knownIndices.Max(i => heldUp[i]) : 0f;
                float minHeldUp = knownIndices.Count > 0 ? knownIndices.Min(i => heldUp[i]) : 0f;
                float meanHeldUp = knownIndices.Count > 0 ? heldUpSum / knownIndices.Count : 0f;

                for (int i = 0; i < count; i++)
                {
                    bool ownKnown = known[i];
                    float ownFront = front[i];

                    rows[i]["FrontRunnerCount"] = frontCount;
                    rows[i]["ProminentRunnerCount"] = prominentCount;
                    rows[i]["HeldUpRunnerCount"] = heldUpCount;
                    rows[i]["KnownPaceRunnerCount"] = knownIndices.Count;
                    rows[i]["UnknownPaceRunnerCount"] = count - knownIndices.Count;
                    rows[i]["LoneSpeedFlag"] = frontCount == 1;
                    rows[i]["FieldPaceContention"] = knownIndices.Count > 0
                        ? (float)frontCount / knownIndices.Count
                        : 0f;
                    rows[i]["FieldFrontRunSum"] = frontSum;
                    rows[i]["FieldMaxFrontRunRate"] = maxFront;
                    rows[i]["FieldMinFrontRunRate"] = minFront;
                    rows[i]["FieldAvgFrontRunRate"] = meanFront;
                    rows[i]["FieldProminentSum"] = prominentSum;
                    rows[i]["FieldMaxProminentRate"] = maxProminent;
                    rows[i]["FieldMinProminentRate"] = minProminent;
                    rows[i]["FieldAvgProminentRate"] = meanProminent;
                    rows[i]["FieldHeldUpSum"] = heldUpSum;
                    rows[i]["FieldMaxHeldUpRate"] = maxHeldUp;
                    rows[i]["FieldMinHeldUpRate"] = minHeldUp;
                    rows[i]["FieldAvgHeldUpRate"] = meanHeldUp;
                    rows[i]["PacePressure"] = ownKnown ? frontSum - ownFront : frontSum;
                    rows[i]["OwnFrontRunMinusFieldMean"] = ownKnown ? ownFront - meanFront : 0f;
                    rows[i]["IsFrontRunner"] = ownKnown && ownFront >= FrontRunnerThreshold;
                    rows[i]["IsLoneFrontRunner"] = ownKnown &&
                                                   ownFront >= FrontRunnerThreshold &&
                                                   frontCount == 1;
                }
            }

            /// <summary>
            /// Explicit interactions between a runner's own pace profile and
            /// the projected race shape. An MLP can represent products of its
            /// inputs only indirectly; giving it the pace-fit products directly
            /// makes lone-speed, contested-lead and closer-in-a-fast-race
            /// scenarios easier to learn. All inputs come from prior runs plus
            /// pre-race field/draw/distance context, and runners with no pace
            /// history receive the neutral zero vector.
            /// </summary>
            private static void AddPaceScenarioFeatures(List<Dictionary<string, object?>> rows)
            {
                foreach (var row in rows)
                {
                    bool ownKnown = RowFloat(row, "PaceStartsLast5") > 0f;
                    if (!ownKnown)
                    {
                        row["PaceScenarioFrontRunLoneSpeed"] = 0f;
                        row["PaceScenarioFrontRunContested"] = 0f;
                        row["PaceScenarioFrontRunPressure"] = 0f;
                        row["PaceScenarioFrontRunDrawBias"] = 0f;
                        row["PaceScenarioFrontRunDistanceChange"] = 0f;
                        row["PaceScenarioFrontRunKeen"] = 0f;
                        row["PaceScenarioProminentPressure"] = 0f;
                        row["PaceScenarioProminentContested"] = 0f;
                        row["PaceScenarioHeldUpPressure"] = 0f;
                        row["PaceScenarioHeldUpContested"] = 0f;
                        row["PaceScenarioHeldUpLoneSpeed"] = 0f;
                        continue;
                    }

                    float ownFront = RowFloat(row, "FrontRunRateLast5", FrontRunPrior);
                    float ownProminent = RowFloat(row, "ProminentRateLast5", ProminentPrior);
                    float ownHeldUp = RowFloat(row, "HeldUpRateLast5", HeldUpPrior);
                    float ownKeen = RowFloat(row, "KeenRateLast5", KeenPrior);
                    float frontCount = RowFloat(row, "FrontRunnerCount");
                    float otherFrontCount = Math.Max(0f, frontCount - 1f);
                    bool loneFrontExists = Math.Abs(frontCount - 1f) < 0.001f;
                    float pacePressure = RowFloat(row, "PacePressure");
                    float drawBias = RowFloat(row, "DrawBias");
                    float distanceChangeFurlongs = RowFloat(row, "DistanceChangeFromLast") / YardsPerFurlong;
                    bool isFrontRunner = ownFront >= FrontRunnerThreshold;

                    row["PaceScenarioFrontRunLoneSpeed"] =
                        isFrontRunner && loneFrontExists ? ownFront : 0f;
                    row["PaceScenarioFrontRunContested"] =
                        isFrontRunner ? ownFront * otherFrontCount : 0f;
                    row["PaceScenarioFrontRunPressure"] =
                        isFrontRunner ? ownFront * pacePressure : 0f;
                    row["PaceScenarioFrontRunDrawBias"] =
                        isFrontRunner ? ownFront * drawBias : 0f;
                    row["PaceScenarioFrontRunDistanceChange"] =
                        isFrontRunner ? ownFront * distanceChangeFurlongs : 0f;
                    row["PaceScenarioFrontRunKeen"] =
                        isFrontRunner ? ownFront * ownKeen : 0f;
                    row["PaceScenarioProminentPressure"] =
                        isFrontRunner ? 0f : ownProminent * pacePressure;
                    row["PaceScenarioProminentContested"] =
                        isFrontRunner ? 0f : ownProminent * otherFrontCount;
                    row["PaceScenarioHeldUpPressure"] = ownHeldUp * pacePressure;
                    row["PaceScenarioHeldUpContested"] = ownHeldUp * otherFrontCount;
                    row["PaceScenarioHeldUpLoneSpeed"] = ownHeldUp * (loneFrontExists ? 1f : 0f);
                }
            }

            private static void AddSectionalFieldFeatures(List<Dictionary<string, object?>> rows)
            {
                var known = rows.Where(row => RowBool(row, "SectionalHasHistory")).ToList();
                int knownCount = known.Count;

                var finishSpeeds = known.Select(row => RowFloat(row, "SectionalAvgFinishSpeedPctLast5")).ToList();
                var percentiles = known.Select(row => RowFloat(row, "SectionalAvgLast3FPercentileLast5", 0.5f)).ToList();
                var closingRanks = known.Select(row => RowFloat(row, "SectionalAvgClosingRankNormLast5", 0.5f)).ToList();
                var paceStyles = known.Select(row => RowFloat(row, "SectionalAvgPaceStyleLast5")).ToList();

                float finishSpeedMean = finishSpeeds.Count > 0 ? finishSpeeds.Average() : 0f;
                float finishSpeedMax = finishSpeeds.Count > 0 ? finishSpeeds.Max() : 0f;
                float finishSpeedMin = finishSpeeds.Count > 0 ? finishSpeeds.Min() : 0f;
                float percentileMean = percentiles.Count > 0 ? percentiles.Average() : 0.5f;
                float percentileMax = percentiles.Count > 0 ? percentiles.Max() : 0.5f;
                float percentileMin = percentiles.Count > 0 ? percentiles.Min() : 0.5f;
                float closingMean = closingRanks.Count > 0 ? closingRanks.Average() : 0.5f;
                float paceStyleMean = paceStyles.Count > 0 ? paceStyles.Average() : 0f;

                foreach (var row in rows)
                {
                    bool ownKnown = RowBool(row, "SectionalHasHistory");
                    float ownFinishSpeed = RowFloat(row, "SectionalAvgFinishSpeedPctLast5");
                    float ownPercentile = RowFloat(row, "SectionalAvgLast3FPercentileLast5", 0.5f);
                    float ownClosing = RowFloat(row, "SectionalAvgClosingRankNormLast5", 0.5f);
                    float ownPaceStyle = RowFloat(row, "SectionalAvgPaceStyleLast5");

                    row["SectionalFieldKnownCount"] = knownCount;
                    row["SectionalFieldAvgFinishSpeedPct"] = finishSpeedMean;
                    row["SectionalFieldMaxFinishSpeedPct"] = finishSpeedMax;
                    row["SectionalFieldMinFinishSpeedPct"] = finishSpeedMin;
                    row["SectionalFieldAvgLast3FPercentile"] = percentileMean;
                    row["SectionalFieldMaxLast3FPercentile"] = percentileMax;
                    row["SectionalFieldMinLast3FPercentile"] = percentileMin;
                    row["SectionalFieldAvgClosingRankNorm"] = closingMean;
                    row["SectionalFieldAvgPaceStyle"] = paceStyleMean;
                    row["SectionalOwnFinishSpeedMinusFieldMean"] = ownKnown
                        ? ownFinishSpeed - finishSpeedMean
                        : 0f;
                    row["SectionalOwnLast3FPercentileMinusFieldMean"] = ownKnown
                        ? ownPercentile - percentileMean
                        : 0f;
                    row["SectionalOwnClosingRankMinusFieldMean"] = ownKnown
                        ? ownClosing - closingMean
                        : 0f;
                    row["SectionalOwnPaceStyleMinusFieldMean"] = ownKnown
                        ? ownPaceStyle - paceStyleMean
                        : 0f;
                }
            }

            private static void AddPedigreeFieldFeatures(List<Dictionary<string, object?>> rows)
            {
                var known = rows.Where(row => RowBool(row, "PedigreeKnown")).ToList();
                int knownCount = known.Count;

                var sireRates = known
                    .Select(row => RowNullableFloat(row, "PedigreeSireWinRate"))
                    .Where(value => value.HasValue)
                    .Select(value => value!.Value)
                    .ToList();
                var damRates = known
                    .Select(row => RowNullableFloat(row, "PedigreeDamWinRate"))
                    .Where(value => value.HasValue)
                    .Select(value => value!.Value)
                    .ToList();

                float sireMean = sireRates.Count > 0
                    ? sireRates.Average()
                    : 0f;
                float damMean = damRates.Count > 0
                    ? damRates.Average()
                    : 0f;

                foreach (var row in rows)
                {
                    float? ownSire = RowNullableFloat(row, "PedigreeSireWinRate");
                    float? ownDam = RowNullableFloat(row, "PedigreeDamWinRate");
                    row["PedigreeFieldKnownCount"] = knownCount;
                    row["PedigreeFieldSireWinRateMean"] = sireMean;
                    row["PedigreeFieldDamWinRateMean"] = damMean;
                    row["PedigreeOwnSireWinRateMinusFieldMean"] = ownSire.HasValue
                        ? ownSire.Value - sireMean
                        : 0f;
                    row["PedigreeOwnDamWinRateMinusFieldMean"] = ownDam.HasValue
                        ? ownDam.Value - damMean
                        : 0f;
                }
            }

            private static void AddRankDifference(
                List<Dictionary<string, object?>> rows,
                string leftKey,
                string rightKey,
                string destinationKey)
            {
                foreach (var row in rows)
                {
                    if (row.TryGetValue("MarketProbMissing", out var marketMissing) &&
                        marketMissing is bool isMissing &&
                        isMissing)
                    {
                        row[destinationKey] = 0f;
                        continue;
                    }

                    if (!row.TryGetValue(leftKey, out var leftValue) ||
                        !row.TryGetValue(rightKey, out var rightValue) ||
                        leftValue is null ||
                        rightValue is null)
                    {
                        row[destinationKey] = 0f;
                        continue;
                    }

                    try
                    {
                        row[destinationKey] = Convert.ToSingle(leftValue, CultureInfo.InvariantCulture) -
                                             Convert.ToSingle(rightValue, CultureInfo.InvariantCulture);
                    }
                    catch
                    {
                        row[destinationKey] = 0f;
                    }
                }
            }

            private static void AddRankRelative(
                List<Dictionary<string, object?>> rows,
                string sourceKey,
                string destinationKey)
            {
                int count = rows.Count;
                for (int i = 0; i < count; i++)
                {
                    rows[i][destinationKey] = NeutralNormPosition;
                }

                var values = new List<(int Index, float Value)>(count);
                for (int i = 0; i < count; i++)
                {
                    if (!rows[i].TryGetValue(sourceKey, out var raw) || raw is null)
                    {
                        continue;
                    }

                    try
                    {
                        float value = Convert.ToSingle(raw, CultureInfo.InvariantCulture);
                        if (float.IsFinite(value))
                        {
                            values.Add((i, value));
                        }
                    }
                    catch
                    {
                        // Leave the neutral value in place.
                    }
                }

                if (values.Count <= 1)
                {
                    return;
                }

                // Stable ordering only for determinism; tied values receive
                // the average rank of their group rather than arbitrary
                // row-order ranks (rows are shuffled before this pass).
                values.Sort((left, right) =>
                {
                    int comparison = right.Value.CompareTo(left.Value);
                    return comparison != 0 ? comparison : left.Index.CompareTo(right.Index);
                });
                int n = values.Count;
                for (int rank = 0; rank < n;)
                {
                    int groupEnd = rank;
                    while (groupEnd + 1 < n &&
                           values[groupEnd + 1].Value == values[rank].Value)
                    {
                        groupEnd++;
                    }

                    float averageRank = (rank + 1 + groupEnd + 1) / 2f;
                    for (int k = rank; k <= groupEnd; k++)
                    {
                        rows[values[k].Index][destinationKey] = averageRank / n;
                    }

                    rank = groupEnd + 1;
                }
            }

            /// <summary>
            /// Form-context features that the flat rolling averages miss:
            /// non-finishers are currently encoded as "last", a long layoff means
            /// different things for different horses, and a jockey/trainer change
            /// is a signal in its own right.
            /// </summary>
            private void AddFormContextFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history,
                float daysSinceLastRace,
                int? jockeyId,
                int? trainerId,
                string going,
                int courseId,
                string bucket,
                int distanceYards,
                int classVal)
            {
                bool hasHistory = history.Count > 0;
                bool hasCompletedHistory = history.Any(h => h.Completed);
                row["FormHasCompletedHistory"] = hasCompletedHistory;
                row["FormCompletedStarts"] = history.Count(h => h.Completed);
                row["FormLastRunNonFinisher"] = hasHistory && !history[^1].Completed;
                row["FormLastRunWasWin"] = hasHistory && history[^1].Won;
                row["FormLastRunPlaced"] = hasHistory &&
                    history[^1].Finish.HasValue &&
                    history[^1].Finish!.Value <= 3;

                int last5 = Math.Min(5, history.Count);
                int last10 = Math.Min(10, history.Count);
                int nonFinishes5 = last5 > 0
                    ? history.Skip(history.Count - last5).Count(h => !h.Completed)
                    : 0;
                int nonFinishes10 = last10 > 0
                    ? history.Skip(history.Count - last10).Count(h => !h.Completed)
                    : 0;
                row["FormNonFinishRateLast5"] = last5 > 0 ? (float)nonFinishes5 / last5 : 0f;
                row["FormNonFinishRateLast10"] = last10 > 0 ? (float)nonFinishes10 / last10 : 0f;

                var completedRecent = history
                    .Where(h => h.Completed)
                    .TakeLast(5)
                    .ToList();
                row["FormAvgNormPosCompletedLast5"] = completedRecent.Count > 0
                    ? completedRecent.Sum(h => h.NormFinish) / completedRecent.Count
                    : NeutralNormPosition;

                if (history.Count >= 2)
                {
                    double totalGap = 0d;
                    int gapCount = 0;
                    for (int i = 1; i < history.Count; i++)
                    {
                        double gap = (history[i].Date - history[i - 1].Date).TotalDays;
                        if (gap > 0d)
                        {
                            totalGap += gap;
                            gapCount++;
                        }
                    }

                    float averageGap = gapCount > 0 ? (float)(totalGap / gapCount) : 0f;
                    row["FormAvgDaysBetweenRuns"] = averageGap;
                    row["FormLayoffVsTypical"] = averageGap > 0f
                        ? Math.Clamp(daysSinceLastRace / averageGap, 0f, 10f)
                        : 1f;
                }
                else
                {
                    row["FormAvgDaysBetweenRuns"] = 0f;
                    row["FormLayoffVsTypical"] = 1f;
                }

                row["FormIsSecondCareerStart"] = history.Count == 1;

                int lastJockeyId = hasHistory ? history[^1].JockeyId : 0;
                bool jockeyChanged = jockeyId.HasValue &&
                    lastJockeyId > 0 &&
                    jockeyId.Value != lastJockeyId;
                row["FormJockeyChanged"] = jockeyChanged;
                float currentJockeyRate = jockeyId.HasValue &&
                    _jockeyStats.TryGetValue(jockeyId.Value, out var currentJockeyStat)
                        ? _trainer.SmoothedWinRate(currentJockeyStat.Wins, currentJockeyStat.Starts)
                        : 0.5f;
                float previousJockeyRate = lastJockeyId > 0 &&
                    _jockeyStats.TryGetValue(lastJockeyId, out var previousJockeyStat)
                        ? _trainer.SmoothedWinRate(previousJockeyStat.Wins, previousJockeyStat.Starts)
                        : 0.5f;
                row["FormJockeyWinRateDelta"] = jockeyChanged
                    ? currentJockeyRate - previousJockeyRate
                    : 0f;

                int lastTrainerId = hasHistory ? history[^1].TrainerId : 0;
                bool trainerChanged = trainerId.HasValue &&
                    lastTrainerId > 0 &&
                    trainerId.Value != lastTrainerId;
                row["FormTrainerChanged"] = trainerChanged;
                float currentTrainerRate = trainerId.HasValue &&
                    _trainerStats.TryGetValue(trainerId.Value, out var currentTrainerStat)
                        ? _trainer.SmoothedWinRate(currentTrainerStat.Wins, currentTrainerStat.Starts)
                        : 0.5f;
                float previousTrainerRate = lastTrainerId > 0 &&
                    _trainerStats.TryGetValue(lastTrainerId, out var previousTrainerStat)
                        ? _trainer.SmoothedWinRate(previousTrainerStat.Wins, previousTrainerStat.Starts)
                        : 0.5f;
                row["FormTrainerWinRateDelta"] = trainerChanged
                    ? currentTrainerRate - previousTrainerRate
                    : 0f;

                row["FormLastRunSameGoing"] = hasHistory && history[^1].Going == going;
                row["FormLastRunSameCourse"] = hasHistory && history[^1].CourseId == courseId;
                row["FormLastRunSameDistance"] = hasHistory && history[^1].DistanceYards == distanceYards;

                int lastClass = hasHistory ? history[^1].RaceClass : 0;
                row["FormClassDrop"] = hasHistory && classVal > 0 && lastClass > 0 && classVal > lastClass;
                row["FormClassRise"] = hasHistory && classVal > 0 && lastClass > 0 && classVal < lastClass;

                var wonClasses = history
                    .Where(h => h.Won && h.RaceClass > 0)
                    .Select(h => h.RaceClass)
                    .ToList();
                int bestClassWon = wonClasses.Count > 0 ? wonClasses.Min() : 0;
                row["FormBestClassWon"] = bestClassWon;
                row["FormClassVsBestWon"] = bestClassWon > 0 && classVal > 0
                    ? classVal - bestClassWon
                    : 0;
            }

            /// <summary>
            /// Rolling beaten-length statistics built only from prior runs.
            /// The current race's margin is post-race information and is used
            /// solely to advance history, so it can never leak into its own
            /// feature vector. Winners enter history as 0 lengths beaten.
            /// </summary>
            private const double JockeyStylePriorStarts = 20d;
            private const double JockeyStyleRecentPriorStarts = 10d;
            private const double TrainerIntentPriorStarts = 10d;

            private static float ShrunkBinaryRate(
                int events,
                int starts,
                double priorRate,
                double priorStarts)
            {
                return (float)((events + priorRate * priorStarts) / (starts + priorStarts));
            }

            private static string NormalizeEquipmentIntentText(string? value)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return string.Empty;
                }

                string normalized = FeatureText.NormalizeHeadgear(value);
                return normalized == "unknown" ? string.Empty : normalized;
            }

            private void AddJockeyEquipmentIntentFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history,
                int? trainerId,
                int? jockeyId)
            {
                JockeyStyleTracker? jockey = null;
                if (jockeyId.HasValue && jockeyId.Value > 0)
                {
                    _jockeyStyleStats.TryGetValue(jockeyId.Value, out jockey);
                }

                int jockeyStarts = jockey?.Starts ?? 0;
                row["JockeyStyleHasHistory"] = jockeyStarts > 0;
                row["JockeyStyleStarts"] = jockeyStarts;
                float frontRate = ShrunkBinaryRate(
                    jockey?.FrontRuns ?? 0, jockeyStarts, 0.10, JockeyStylePriorStarts);
                float prominentRate = ShrunkBinaryRate(
                    jockey?.ProminentRuns ?? 0, jockeyStarts, 0.25, JockeyStylePriorStarts);
                float heldUpRate = ShrunkBinaryRate(
                    jockey?.HeldUpRuns ?? 0, jockeyStarts, 0.12, JockeyStylePriorStarts);
                row["JockeyStyleFrontRunRate"] = frontRate;
                row["JockeyStyleProminentRate"] = prominentRate;
                row["JockeyStyleHeldUpRate"] = heldUpRate;
                row["JockeyStyleKeenRate"] = ShrunkBinaryRate(
                    jockey?.KeenRuns ?? 0, jockeyStarts, 0.06, JockeyStylePriorStarts);
                row["JockeyStyleSlowStartRate"] = ShrunkBinaryRate(
                    jockey?.SlowStartRuns ?? 0, jockeyStarts, 0.05, JockeyStylePriorStarts);
                int positionStarts = jockey?.PositionStarts ?? 0;
                row["JockeyStyleAvgPaceScore"] = (float)(
                    ((jockey?.SumPaceScore ?? 0d) + 0.5d * JockeyStylePriorStarts) /
                    (positionStarts + JockeyStylePriorStarts));

                int recentCount = 0;
                int recentFront = 0;
                int recentHeldUp = 0;
                if (jockey is not null)
                {
                    foreach (var ride in jockey.Recent)
                    {
                        recentCount++;
                        if (ride.front) recentFront++;
                        if (ride.heldUp) recentHeldUp++;
                    }
                }
                row["JockeyStyleRecentFrontRunRate"] = ShrunkBinaryRate(
                    recentFront, recentCount, 0.10, JockeyStyleRecentPriorStarts);
                row["JockeyStyleRecentHeldUpRate"] = ShrunkBinaryRate(
                    recentHeldUp, recentCount, 0.12, JockeyStyleRecentPriorStarts);

                float horseFront = RowFloat(row, "FrontRunRateLast5", 0.10f);
                float horseHeldUp = RowFloat(row, "HeldUpRateLast5", 0.12f);
                float horsePaceScore = RowFloat(row, "AvgPaceScoreLast5", 0.5f);
                float jockeyPaceScore = Convert.ToSingle(row["JockeyStyleAvgPaceScore"]);
                row["JockeyStyleFrontRunInteraction"] = frontRate * horseFront;
                row["JockeyStyleHeldUpInteraction"] = heldUpRate * horseHeldUp;
                row["JockeyStylePaceMismatch"] = Math.Abs(jockeyPaceScore - horsePaceScore);

                string currentHeadgear = NormalizeEquipmentIntentText(RowString(row, "Headgear"));
                bool currentNonEmpty = currentHeadgear.Length > 0;
                bool hasHistory = history.Count > 0;
                string priorHeadgear = hasHistory
                    ? NormalizeEquipmentIntentText(history[^1].Headgear)
                    : string.Empty;
                bool priorNonEmpty = priorHeadgear.Length > 0;
                bool added = hasHistory && currentNonEmpty && !priorNonEmpty;
                bool removed = hasHistory && !currentNonEmpty && priorNonEmpty;
                bool changed = added || removed ||
                    (hasHistory && currentNonEmpty && priorNonEmpty &&
                     !string.Equals(currentHeadgear, priorHeadgear, StringComparison.OrdinalIgnoreCase));
                bool returning = false;
                if (currentNonEmpty && history.Count > 1)
                {
                    for (int i = 0; i < history.Count - 1; i++)
                    {
                        if (string.Equals(
                                NormalizeEquipmentIntentText(history[i].Headgear),
                                currentHeadgear,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            returning = true;
                            break;
                        }
                    }
                }

                row["EquipmentIntentCurrentNonEmpty"] = currentNonEmpty;
                row["EquipmentIntentChangedFromLast"] = changed;
                row["EquipmentIntentAddedFromLast"] = added;
                row["EquipmentIntentRemovedFromLast"] = removed;
                row["EquipmentIntentReturning"] = returning;

                TrainerIntentStats? trainer = null;
                if (trainerId.HasValue && trainerId.Value > 0)
                {
                    _trainerIntentStats.TryGetValue(trainerId.Value, out trainer);
                }
                int layoffStarts = trainer?.Layoff60Starts ?? 0;
                row["EquipmentIntentTrainerLayoff60Starts"] = layoffStarts;
                row["EquipmentIntentTrainerLayoff60WinRate"] = ShrunkBinaryRate(
                    trainer?.Layoff60Wins ?? 0, layoffStarts, 0.10, TrainerIntentPriorStarts);
                row["EquipmentIntentTrainerLayoff60PlaceRate"] = ShrunkBinaryRate(
                    trainer?.Layoff60Placed ?? 0, layoffStarts, 0.30, TrainerIntentPriorStarts);
                int headgearStarts = trainer?.FirstHeadgearStarts ?? 0;
                row["EquipmentIntentTrainerFirstHeadgearStarts"] = headgearStarts;
                row["EquipmentIntentTrainerFirstHeadgearWinRate"] = ShrunkBinaryRate(
                    trainer?.FirstHeadgearWins ?? 0, headgearStarts, 0.10, TrainerIntentPriorStarts);
                row["EquipmentIntentTrainerFirstHeadgearPlaceRate"] = ShrunkBinaryRate(
                    trainer?.FirstHeadgearPlaced ?? 0, headgearStarts, 0.30, TrainerIntentPriorStarts);

                bool jockeyRetained = hasHistory &&
                                      jockeyId.HasValue &&
                                      jockeyId.Value > 0 &&
                                      history[^1].JockeyId == jockeyId.Value;
                row["JockeyIntentRetainedFromLast"] = jockeyRetained;
                row["JockeyIntentChangedFromLast"] = hasHistory && !jockeyRetained;
            }

            private const double CourseGoingPriorStarts = 5d;
            private const double CourseGoingSlopePriorWeight = 10d;

            private void AddCourseGoingResponseFeatures(
                Dictionary<string, object?> row,
                int courseId,
                string surface,
                int? officialGoingIndex,
                float? weatherGoingIndex)
            {
                bool currentKnown = officialGoingIndex.HasValue &&
                                    weatherGoingIndex.HasValue &&
                                    float.IsFinite(weatherGoingIndex.Value);
                row["CourseGoingResponseCurrentMissing"] = currentKnown ? 0f : 1f;

                CourseGoingStats? stats = null;
                if (courseId > 0 && !string.IsNullOrEmpty(surface))
                {
                    _courseGoingStats.TryGetValue((courseId, surface), out stats);
                }
                int count = stats?.Count ?? 0;
                row["CourseGoingResponseHasHistory"] = count > 0;
                row["CourseGoingResponseStarts"] = count;
                if (stats is null || count == 0)
                {
                    row["CourseGoingResponseMeanResidual"] = 0f;
                    row["CourseGoingResponseRecent3Residual"] = 0f;
                    row["CourseGoingResponseResidualStdDev"] = 0f;
                    row["CourseGoingResponseLastResidual"] = 0f;
                    row["CourseGoingResponseSurprise"] = 0f;
                    row["CourseGoingResponseSlope"] = 1f;
                    row["CourseGoingResponsePredictedGoing"] = currentKnown
                        ? weatherGoingIndex!.Value
                        : 0f;
                    row["CourseGoingResponseSlopeSurprise"] = 0f;
                    return;
                }

                double shrunkMeanResidual = stats.SumResidual / (count + CourseGoingPriorStarts);
                float recentMean = stats.RecentResiduals.Count > 0
                    ? (float)stats.RecentResiduals.Average()
                    : 0f;
                double meanResidual = stats.SumResidual / count;
                double variance = Math.Max(
                    0d,
                    stats.SumResidualSq / count - meanResidual * meanResidual);
                float stdDev = (float)Math.Sqrt(variance);

                double meanX = stats.SumX / count;
                double meanY = stats.SumY / count;
                double varianceX = stats.SumXX - stats.SumX * stats.SumX / count;
                double covariance = stats.SumXY - stats.SumX * stats.SumY / count;
                double rawSlope = 1d;
                if (count >= 2 && varianceX > 1e-6)
                {
                    rawSlope = Math.Clamp(covariance / varianceX, 0d, 2d);
                }
                double slope = (count * rawSlope + CourseGoingSlopePriorWeight) /
                               (count + CourseGoingSlopePriorWeight);
                double intercept = meanY - slope * meanX;
                float predictedGoing = currentKnown
                    ? (float)Math.Clamp(intercept + slope * weatherGoingIndex!.Value, 0d, 5d)
                    : 0f;
                float currentDelta = currentKnown
                    ? officialGoingIndex!.Value - weatherGoingIndex!.Value
                    : 0f;

                row["CourseGoingResponseMeanResidual"] = (float)shrunkMeanResidual;
                row["CourseGoingResponseRecent3Residual"] = recentMean;
                row["CourseGoingResponseResidualStdDev"] = stdDev;
                row["CourseGoingResponseLastResidual"] = stats.LastResidual;
                row["CourseGoingResponseSurprise"] = currentKnown
                    ? (float)(currentDelta - shrunkMeanResidual)
                    : 0f;
                row["CourseGoingResponseSlope"] = (float)slope;
                row["CourseGoingResponsePredictedGoing"] = predictedGoing;
                row["CourseGoingResponseSlopeSurprise"] = currentKnown
                    ? officialGoingIndex!.Value - predictedGoing
                    : 0f;
            }

            private const double CollateralPriorStarts = 10d;

            private static void AddCollateralFormFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history,
                float todayFieldRating)
            {
                var accumulators = history
                    .Where(entry => entry.Collateral != null)
                    .Select(entry => entry.Collateral!)
                    .ToList();
                int count = accumulators.Count;

                row["CollateralFormHasHistory"] = count > 0;
                row["CollateralFormStarts"] = count;
                if (count == 0)
                {
                    row["CollateralFormLastRaceFieldRating"] = 0f;
                    row["CollateralFormLastRaceFieldRatingVsToday"] = 0f;
                    row["CollateralFormLastRaceOpponentCount"] = 0;
                    row["CollateralFormLastRaceOpponentNextStarts"] = 0;
                    row["CollateralFormLastRaceCoverage"] = 0f;
                    WriteCollateralMetrics(row, "LastRace", Array.Empty<CollateralAccumulator>(), includePlace: true);
                    WriteCollateralMetrics(row, "Last3", Array.Empty<CollateralAccumulator>(), includePlace: true);
                    WriteCollateralMetrics(row, "Last5", Array.Empty<CollateralAccumulator>(), includePlace: false);
                    row["CollateralFormLast5RaceFieldRating"] = 0f;
                    return;
                }

                var last = accumulators[^1];
                int opponents = last.OpponentsCount;
                row["CollateralFormLastRaceFieldRating"] = last.FieldRatingMean;
                row["CollateralFormLastRaceFieldRatingVsToday"] =
                    last.FieldRatingMean > 0f && todayFieldRating > 0f
                        ? last.FieldRatingMean - todayFieldRating
                        : 0f;
                row["CollateralFormLastRaceOpponentCount"] = opponents;
                row["CollateralFormLastRaceOpponentNextStarts"] = last.NextStartsKnown;
                row["CollateralFormLastRaceCoverage"] = opponents > 0
                    ? Math.Min(1f, last.NextStartsKnown / (float)opponents)
                    : 0f;

                WriteCollateralMetrics(
                    row,
                    "LastRace",
                    new[] { last },
                    includePlace: true);
                var recent3 = accumulators.Skip(Math.Max(0, count - 3)).ToList();
                var recent5 = accumulators.Skip(Math.Max(0, count - 5)).ToList();
                WriteCollateralMetrics(row, "Last3", recent3, includePlace: true);
                WriteCollateralMetrics(row, "Last5", recent5, includePlace: false);

                var knownFieldRatings = recent5
                    .Where(accumulator => accumulator.FieldRatingMean > 0f)
                    .Select(accumulator => accumulator.FieldRatingMean)
                    .ToList();
                row["CollateralFormLast5RaceFieldRating"] = knownFieldRatings.Count > 0
                    ? knownFieldRatings.Average()
                    : 0f;
            }

            private static void WriteCollateralMetrics(
                Dictionary<string, object?> row,
                string suffix,
                IEnumerable<CollateralAccumulator> accumulators,
                bool includePlace)
            {
                int nextStarts = 0;
                int nextWins = 0;
                int nextPlaced = 0;
                int ratingKnown = 0;
                double sumNorm = 0d;
                double sumRatingDelta = 0d;
                foreach (var accumulator in accumulators)
                {
                    nextStarts += accumulator.NextStartsKnown;
                    nextWins += accumulator.NextWins;
                    nextPlaced += accumulator.NextPlaced;
                    ratingKnown += accumulator.NextRatingKnown;
                    sumNorm += accumulator.SumNextNorm;
                    sumRatingDelta += accumulator.SumNextRatingDelta;
                }

                row[$"CollateralForm{suffix}OpponentNextWinRate"] =
                    (float)((nextWins + 1d) / (nextStarts + CollateralPriorStarts));
                if (includePlace)
                {
                    row[$"CollateralForm{suffix}OpponentNextPlaceRate"] =
                        (float)((nextPlaced + 3d) / (nextStarts + CollateralPriorStarts));
                }
                row[$"CollateralForm{suffix}OpponentNextAvgNorm"] =
                    (float)((sumNorm + 5d) / (nextStarts + CollateralPriorStarts));
                row[$"CollateralForm{suffix}OpponentRatingDelta"] =
                    (float)(sumRatingDelta / (ratingKnown + CollateralPriorStarts));
            }

            private static void AddTripAdjustedPerformanceFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history)
            {
                var rated = history
                    .Where(entry => entry.PerformanceRating.HasValue)
                    .Select(entry => entry.PerformanceRating!.Value)
                    .ToList();
                int count = rated.Count;

                row["TripAdjustedPerformanceHasHistory"] = count > 0;
                row["TripAdjustedPerformanceStarts"] = count;
                if (count == 0)
                {
                    row["TripAdjustedPerformanceLast"] = NeutralPerformanceRating;
                    row["TripAdjustedPerformanceAvgLast3"] = NeutralPerformanceRating;
                    row["TripAdjustedPerformanceAvgLast5"] = NeutralPerformanceRating;
                    row["TripAdjustedPerformanceAvgLast10"] = NeutralPerformanceRating;
                    row["TripAdjustedPerformanceBestLast3"] = NeutralPerformanceRating;
                    row["TripAdjustedPerformanceBestLast5"] = NeutralPerformanceRating;
                    row["TripAdjustedPerformanceWorstLast5"] = NeutralPerformanceRating;
                    row["TripAdjustedPerformanceTrendLast5"] = 0f;
                    row["TripAdjustedPerformanceConsistencyLast5"] = NeutralPerformanceRating;
                    row["TripAdjustedPerformanceLastMinusAvgLast5"] = 0f;
                    return;
                }

                var recent3 = rated.Skip(Math.Max(0, count - 3)).ToList();
                var recent5 = rated.Skip(Math.Max(0, count - 5)).ToList();
                var recent10 = rated.Skip(Math.Max(0, count - 10)).ToList();
                float last = rated[^1];
                float avg3 = recent3.Average();
                float avg5 = recent5.Average();
                float avg10 = recent10.Average();

                float trend = 0f;
                if (recent5.Count > 1)
                {
                    float xMean = (recent5.Count - 1) / 2f;
                    float yMean = avg5;
                    float numerator = 0f;
                    float denominator = 0f;
                    for (int i = 0; i < recent5.Count; i++)
                    {
                        float x = i;
                        float y = recent5[i];
                        numerator += (x - xMean) * (y - yMean);
                        denominator += (x - xMean) * (x - xMean);
                    }
                    trend = denominator != 0f ? numerator / denominator : 0f;
                }

                float variance = 0f;
                foreach (float value in recent5)
                {
                    float diff = value - avg5;
                    variance += diff * diff;
                }
                float stdDev = (float)Math.Sqrt(variance / recent5.Count);
                float consistency = Math.Clamp(1f - 2f * stdDev, 0f, 1f);

                row["TripAdjustedPerformanceLast"] = last;
                row["TripAdjustedPerformanceAvgLast3"] = avg3;
                row["TripAdjustedPerformanceAvgLast5"] = avg5;
                row["TripAdjustedPerformanceAvgLast10"] = avg10;
                row["TripAdjustedPerformanceBestLast3"] = recent3.Max();
                row["TripAdjustedPerformanceBestLast5"] = recent5.Max();
                row["TripAdjustedPerformanceWorstLast5"] = recent5.Min();
                row["TripAdjustedPerformanceTrendLast5"] = trend;
                row["TripAdjustedPerformanceConsistencyLast5"] = consistency;
                row["TripAdjustedPerformanceLastMinusAvgLast5"] = last - avg5;
            }

            private static void AddBeatenLengthsHistoryFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history)
            {
                var known = history.Where(h => h.BeatenLengthsKnown).ToList();
                row["BeatenLengthsHasHistory"] = known.Count > 0;
                row["BeatenLengthsStarts"] = known.Count;

                if (known.Count == 0)
                {
                    row["BeatenLengthsLast"] = 0f;
                    row["BeatenLengthsAvgLast3"] = 0f;
                    row["BeatenLengthsAvgLast5"] = 0f;
                    row["BeatenLengthsBestLast5"] = 0f;
                    row["BeatenLengthsWorstLast5"] = 0f;
                    row["BeatenLengthsTrendLast5"] = 0f;
                    row["BeatenLengthsLastPerFurlong"] = 0f;
                    row["BeatenLengthsAvgPerFurlongLast5"] = 0f;
                    return;
                }

                var last3 = known.TakeLast(3).ToList();
                var last5 = known.TakeLast(5).ToList();
                row["BeatenLengthsLast"] = known[^1].BeatenLengths;
                row["BeatenLengthsAvgLast3"] = last3.Average(h => h.BeatenLengths);
                row["BeatenLengthsAvgLast5"] = last5.Average(h => h.BeatenLengths);
                row["BeatenLengthsBestLast5"] = last5.Min(h => h.BeatenLengths);
                row["BeatenLengthsWorstLast5"] = last5.Max(h => h.BeatenLengths);
                row["BeatenLengthsLastPerFurlong"] = BeatenLengthsPerFurlong(known[^1]);
                row["BeatenLengthsAvgPerFurlongLast5"] = last5.Average(BeatenLengthsPerFurlong);

                // Older half minus newer half: positive means the margins are
                // shrinking, so the horse is improving on this measure.
                int half = Math.Max(1, last5.Count / 2);
                float olderAverage = last5.Take(half).Average(h => h.BeatenLengths);
                float newerAverage = last5.Skip(last5.Count - half).Average(h => h.BeatenLengths);
                row["BeatenLengthsTrendLast5"] = olderAverage - newerAverage;
            }

            private static float BeatenLengthsPerFurlong(HistoryEntry entry)
            {
                if (!entry.BeatenLengthsKnown)
                {
                    return 0f;
                }

                float furlongs = entry.DistanceYards > 0
                    ? entry.DistanceYards / YardsPerFurlong
                    : 0f;
                return furlongs > 0f
                    ? entry.BeatenLengths / furlongs
                    : entry.BeatenLengths;
            }

            private static void AddBeatenLengthsFieldFeatures(List<Dictionary<string, object?>> rows)
            {
                var known = rows
                    .Where(row => RowBool(row, "BeatenLengthsHasHistory"))
                    .ToList();
                int knownCount = known.Count;
                float fieldMean = knownCount > 0
                    ? known.Average(row => RowFloat(row, "BeatenLengthsAvgLast5"))
                    : 0f;

                // Rank convention matches the other RankRelative features:
                // position / runners, so the best margin (fewest lengths) gets
                // the smallest value and runners without history stay neutral.
                foreach (var row in rows)
                {
                    row["BeatenLengthsAvgLast5RankRelative"] = NeutralNormPosition;
                }

                var order = Enumerable.Range(0, rows.Count)
                    .Where(i => RowBool(rows[i], "BeatenLengthsHasHistory"))
                    .OrderBy(i => RowFloat(rows[i], "BeatenLengthsAvgLast5"))
                    .ThenBy(i => i)
                    .ToList();
                for (int rank = 0; rank < order.Count;)
                {
                    int groupEnd = rank;
                    float value = RowFloat(rows[order[rank]], "BeatenLengthsAvgLast5");
                    while (groupEnd + 1 < order.Count &&
                           RowFloat(rows[order[groupEnd + 1]], "BeatenLengthsAvgLast5") == value)
                    {
                        groupEnd++;
                    }

                    float averageRank = (rank + 1 + groupEnd + 1) / 2f;
                    for (int k = rank; k <= groupEnd; k++)
                    {
                        rows[order[k]]["BeatenLengthsAvgLast5RankRelative"] =
                            averageRank / order.Count;
                    }

                    rank = groupEnd + 1;
                }

                foreach (var row in rows)
                {
                    row["BeatenLengthsFieldKnownCount"] = knownCount;
                    row["BeatenLengthsFieldAvgLast5"] = fieldMean;
                    row["BeatenLengthsOwnMinusFieldMean"] =
                        RowBool(row, "BeatenLengthsHasHistory")
                            ? RowFloat(row, "BeatenLengthsAvgLast5") - fieldMean
                            : 0f;
                }
            }

            private static void AddOverseasFieldFeatures(List<Dictionary<string, object?>> rows)
            {
                var knownIndices = new List<int>();
                for (int i = 0; i < rows.Count; i++)
                {
                    if (RowBool(rows[i], "OverseasHasHistory"))
                    {
                        knownIndices.Add(i);
                    }
                }

                float fieldMean = knownIndices.Count > 0
                    ? knownIndices.Average(i => RowFloat(rows[i], "OverseasAvgNormPos", NeutralNormPosition))
                    : NeutralNormPosition;
                foreach (var row in rows)
                {
                    row["OverseasFieldKnownCount"] = knownIndices.Count;
                    row["OverseasAvgNormPosRankRelative"] = NeutralNormPosition;
                    row["OverseasAvgNormPosMinusFieldMean"] = 0f;
                }

                if (knownIndices.Count == 0)
                {
                    return;
                }

                var ordered = knownIndices
                    .OrderByDescending(i => RowFloat(rows[i], "OverseasAvgNormPos", NeutralNormPosition))
                    .ThenBy(i => i)
                    .ToList();
                for (int rank = 0; rank < ordered.Count;)
                {
                    int groupEnd = rank;
                    float value = RowFloat(rows[ordered[rank]], "OverseasAvgNormPos", NeutralNormPosition);
                    while (groupEnd + 1 < ordered.Count &&
                           RowFloat(rows[ordered[groupEnd + 1]], "OverseasAvgNormPos", NeutralNormPosition) == value)
                    {
                        groupEnd++;
                    }

                    float averageRank = (rank + 1 + groupEnd + 1) / 2f;
                    for (int k = rank; k <= groupEnd; k++)
                    {
                        var row = rows[ordered[k]];
                        row["OverseasAvgNormPosRankRelative"] = averageRank / ordered.Count;
                        row["OverseasAvgNormPosMinusFieldMean"] =
                            RowFloat(row, "OverseasAvgNormPos", NeutralNormPosition) - fieldMean;
                    }

                    rank = groupEnd + 1;
                }
            }

            private static void AddTrackGeometryFeatures(
                Dictionary<string, object?> row,
                string courseName,
                string title,
                DateTime raceDate)
            {
                bool known = CourseGeometryCatalog.TryGet(courseName, out var geometry);
                row["TrackGeometryKnown"] = known;
                row["TrackGeometryLeftHanded"] = known && geometry.LeftHanded;
                row["TrackGeometryRightHanded"] = known && geometry.RightHanded;
                row["TrackGeometryStraight"] = known && geometry.StraightCourse;
                row["TrackGeometryRunInNormalized"] = known
                    ? Math.Clamp(geometry.RunInYards / 300.0, 0.0, 1.0)
                    : 0.0;
                row["TrackGeometryFestivalRace"] =
                    CourseGeometryCatalog.LooksLikeFestivalRace(title);
                row["TrackGeometryFestivalMeeting"] =
                    known && geometry.FestivalMonths.Contains(raceDate.Month);
            }

            private void AddDeepFormFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history,
                int horseId,
                List<Dictionary<string, object?>> rows,
                float daysSinceLastRace)
            {
                bool secondUpAfterLayoff = false;
                if (history.Count >= 2)
                {
                    double gap = (history[^1].Date - history[^2].Date).TotalDays;
                    secondUpAfterLayoff = gap >= 60d;
                }
                row["DeepFormSecondUpAfterLayoff"] = secondUpAfterLayoff;

                float peakSpeed = history
                    .Where(h => h.Speed.HasValue)
                    .Select(h => h.Speed!.Value)
                    .DefaultIfEmpty(0f)
                    .Max();
                var recent = history
                    .Where(h => h.Speed.HasValue && h.Speed.Value > 0f)
                    .TakeLast(5)
                    .Select(h => h.Speed!.Value)
                    .ToList();
                float recentAverage = recent.Count > 0
                    ? recent.Average()
                    : 0f;
                float lastSpeed = history.Count > 0
                    ? history[^1].Speed.GetValueOrDefault()
                    : 0f;
                // PeakSpeedRatio and LastRunSpeedRatio are retired from new
                // training schemas, but stay in the live feature row so older
                // persisted artifacts can still be scored.
                row["DeepFormPeakSpeedRatio"] = peakSpeed > 0f
                    ? recentAverage / peakSpeed
                    : 0f;
                row["DeepFormLastRunSpeedRatio"] = peakSpeed > 0f
                    ? lastSpeed / peakSpeed
                    : 0f;
                row["DeepFormBounceFlag"] = history.Count >= 2 &&
                    peakSpeed > 0f &&
                    lastSpeed >= peakSpeed * 0.98f &&
                    daysSinceLastRace <= 28f;

                int starts = 0;
                int wins = 0;
                float sumNorm = 0f;
                var seenOpponents = new HashSet<int>();
                foreach (var opponentRow in rows)
                {
                    if (!PreparedDataset.TryGetRequiredInt32(
                            opponentRow,
                            "HorseId",
                            out var opponentId) ||
                        opponentId == horseId ||
                        !seenOpponents.Add(opponentId))
                    {
                        continue;
                    }

                    if (_headToHead.TryGetValue((horseId, opponentId), out var h2h))
                    {
                        starts += h2h.starts;
                        wins += h2h.wins;
                        sumNorm += h2h.sumNorm;
                    }
                }

                // Retired from new training schemas, retained in the live row
                // for compatibility with older persisted artifacts.
                row["DeepFormH2HStarts"] = starts;
                row["DeepFormH2HWins"] = wins;
                row["DeepFormH2HWinRate"] = _trainer.SmoothedWinRate(wins, starts);
                row["DeepFormH2HNormPos"] = starts > 0
                    ? sumNorm / starts
                    : NeutralNormPosition;
            }

            private void UpdateHeadToHead(
                int horseId,
                int opponentId,
                bool won,
                float normFinish)
            {
                var key = (horseId, opponentId);
                _headToHead.TryGetValue(key, out var stats);
                stats.starts++;
                if (won)
                {
                    stats.wins++;
                }
                // Retired H2H feature keeps its legacy all-starts semantics.
                stats.sumNorm += normFinish;
                _headToHead[key] = stats;
            }

            private static void AddRollingPaceFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history)
            {
                bool hasPaceHistory = history.Any(h => h.RunStyle.HasPosition);
                row["HasPaceHistory"] = hasPaceHistory;

                foreach (var window in PaceWindows)
                {
                    int count = Math.Min(window, history.Count);
                    if (count <= 0)
                    {
                        row[$"FrontRunRateLast{window}"] = FrontRunPrior;
                        row[$"ProminentRateLast{window}"] = ProminentPrior;
                        row[$"ChasedRateLast{window}"] = ChasedPrior;
                        row[$"MidfieldRateLast{window}"] = MidfieldPrior;
                        row[$"HeldUpRateLast{window}"] = HeldUpPrior;
                        row[$"RearRateLast{window}"] = RearPrior;
                        row[$"KeenRateLast{window}"] = KeenPrior;
                        row[$"SlowStartRateLast{window}"] = SlowStartPrior;
                        row[$"AvgPaceScoreLast{window}"] = 0.5f;
                        row[$"PaceStartsLast{window}"] = 0;
                        continue;
                    }

                    var recent = history.GetRange(history.Count - count, count);
                    var known = recent.Where(h => h.RunStyle.HasPosition).ToList();
                    int starts = known.Count;
                    int led = known.Count(h => h.RunStyle.Position == EarlyPosition.Led);
                    int prominent = known.Count(h =>
                        h.RunStyle.Position == EarlyPosition.Led ||
                        h.RunStyle.Position == EarlyPosition.Pressed);
                    int chased = known.Count(h => h.RunStyle.Position == EarlyPosition.Chased);
                    int midfield = known.Count(h => h.RunStyle.Position == EarlyPosition.Midfield);
                    int rear = known.Count(h => h.RunStyle.Position == EarlyPosition.Rear);
                    int heldUp = known.Count(h => h.RunStyle.HeldUp);
                    int keen = known.Count(h => h.RunStyle.Keen);
                    int slowStart = known.Count(h => h.RunStyle.SlowStart);

                    row[$"FrontRunRateLast{window}"] = PaceRate(led, starts, FrontRunPrior);
                    row[$"ProminentRateLast{window}"] = PaceRate(prominent, starts, ProminentPrior);
                    row[$"ChasedRateLast{window}"] = PaceRate(chased, starts, ChasedPrior);
                    row[$"MidfieldRateLast{window}"] = PaceRate(midfield, starts, MidfieldPrior);
                    row[$"HeldUpRateLast{window}"] = PaceRate(heldUp, starts, HeldUpPrior);
                    row[$"RearRateLast{window}"] = PaceRate(rear, starts, RearPrior);
                    row[$"KeenRateLast{window}"] = PaceRate(keen, starts, KeenPrior);
                    row[$"SlowStartRateLast{window}"] = PaceRate(slowStart, starts, SlowStartPrior);
                    row[$"AvgPaceScoreLast{window}"] = starts > 0
                        ? known.Sum(h => h.RunStyle.PaceScore) / starts
                        : 0.5f;
                    row[$"PaceStartsLast{window}"] = starts;
                }
            }

            private static float PaceRate(int successes, int starts, float prior)
                => (successes + prior * PacePriorStarts) / (starts + PacePriorStarts);

            /// <summary>
            /// Rolling trouble / jumping-error rates from prior classified
            /// comments. A horse's current race comment is only committed to
            /// state after features are written, so it cannot leak into its own
            /// feature vector. Only runs with a classified comment enter the
            /// denominator; commentless runs are not counted as trouble-free.
            /// </summary>
            private static void AddRollingTroubleFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history)
            {
                bool hasHistory = history.Any(h => h.RunStyle.HasComment);
                row["TroubleHasHistory"] = hasHistory;

                bool lastClassified = history.Count > 0 && history[^1].RunStyle.HasComment;
                bool lastTrouble = lastClassified && history[^1].RunStyle.TroubleInRunning;
                bool lastJumpError = lastClassified && history[^1].RunStyle.JumpError;
                row["TroubleLastRun"] = lastTrouble;
                row["TroubleJumpErrorLastRun"] = lastJumpError;
                row["TroubleHardLuckLastRun"] =
                    lastTrouble && IsHardLuck(history[^1]);

                foreach (var window in TroubleWindows)
                {
                    int count = Math.Min(window, history.Count);
                    var recent = count > 0
                        ? history.GetRange(history.Count - count, count)
                        : new List<HistoryEntry>();
                    var classified = recent.Where(h => h.RunStyle.HasComment).ToList();
                    int starts = classified.Count;
                    int trouble = classified.Count(h => h.RunStyle.TroubleInRunning);
                    int jumpErrors = classified.Count(h => h.RunStyle.JumpError);
                    int hardLuck = classified.Count(h =>
                        h.RunStyle.TroubleInRunning && IsHardLuck(h));

                    row[$"TroubleStartsLast{window}"] = starts;
                    row[$"TroubleRateLast{window}"] =
                        SmoothedTroubleRate(trouble, starts, TroublePriorRate);
                    row[$"TroubleJumpErrorRateLast{window}"] =
                        SmoothedTroubleRate(jumpErrors, starts, JumpErrorPriorRate);
                    if (window == 5)
                    {
                        row["TroubleHardLuckRateLast5"] =
                            SmoothedTroubleRate(hardLuck, starts, HardLuckPriorRate);
                    }
                }
            }

            private static bool IsHardLuck(HistoryEntry entry)
                => !entry.Won && entry.Finish.HasValue &&
                   entry.Finish.Value > 1 && entry.Finish.Value <= 3;

            private static float SmoothedTroubleRate(int events, int starts, float priorRate)
                => (events + priorRate * TroublePriorStarts) / (starts + TroublePriorStarts);

            private static RunStyleInfo ReadRunStyleInfo(Dictionary<string, object?> row)
            {
                if (row.TryGetValue("EarlyPosition", out var positionValue) &&
                    positionValue is not null &&
                    PreparedDataset.TryConvertToInt32(positionValue, out var position) &&
                    position >= 0 &&
                    position <= 5)
                {
                    return new RunStyleInfo(
                        (EarlyPosition)position,
                        RowBool(row, "HeldUp"),
                        RowBool(row, "Keen"),
                        RowBool(row, "SlowStart"),
                        RowBool(row, "RunStyleTroubleInRunning"),
                        RowBool(row, "RunStyleJumpError"),
                        HasComment: true);
                }

                if (row.TryGetValue("Comment", out var commentValue) && commentValue is string comment)
                {
                    return RunStyleParser.Parse(comment);
                }

                return RunStyleInfo.Unknown;
            }

            private static bool RowBool(Dictionary<string, object?> row, string key)
            {
                if (!row.TryGetValue(key, out var value) || value is null)
                {
                    return false;
                }

                if (value is bool boolean)
                {
                    return boolean;
                }

                return PreparedDataset.TryConvertToInt32(value, out var numeric) && numeric != 0;
            }

            private static string RowString(Dictionary<string, object?> row, string key)
            {
                if (!row.TryGetValue(key, out var value) || value is null)
                {
                    return string.Empty;
                }

                return value.ToString()?.Trim() ?? string.Empty;
            }

            private static float RowFloat(Dictionary<string, object?> row, string key, float fallback = 0f)
            {
                if (!row.TryGetValue(key, out var value) || value is null)
                {
                    return fallback;
                }

                try
                {
                    return Convert.ToSingle(value, CultureInfo.InvariantCulture);
                }
                catch
                {
                    return fallback;
                }
            }

            private static float? RowNullableFloat(Dictionary<string, object?> row, string key)
            {
                if (!row.TryGetValue(key, out var value) || value is null)
                {
                    return null;
                }

                try
                {
                    float parsed = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                    return float.IsFinite(parsed) ? parsed : (float?)null;
                }
                catch
                {
                    return null;
                }
            }

            private static SectionalResultInfo ReadSectionalResultInfo(Dictionary<string, object?> row)
            {
                int sectionCount = (int)RowFloat(row, "CurrentSectionalCount");
                if (sectionCount <= 0)
                {
                    return SectionalResultInfo.Empty;
                }

                float? finishSpeedPct = RowNullableFloat(row, "CurrentSectionalFinishSpeedPct");
                float? last3FPercentile = RowNullableFloat(row, "CurrentSectionalLast3FPercentile");
                float? last3FSeconds = RowNullableFloat(row, "CurrentSectionalLast3FSeconds");
                if (!finishSpeedPct.HasValue && !last3FPercentile.HasValue && !last3FSeconds.HasValue)
                {
                    return SectionalResultInfo.Empty;
                }

                return new SectionalResultInfo(
                    true,
                    finishSpeedPct ?? 0f,
                    last3FPercentile ?? 0.5f,
                    last3FSeconds ?? 0f,
                    RowNullableFloat(row, "CurrentSectionalEarlyPositionNorm") ?? 0.5f,
                    RowNullableFloat(row, "CurrentSectionalClosingPositionNorm") ?? 0.5f,
                    RowNullableFloat(row, "CurrentSectionalPaceStyle") ?? 0f);
            }

            private static RunnerPedigreeInfo ReadPedigreeInfo(Dictionary<string, object?> row)
            {
                string sireKey = NormalizePedigreeKey(RowString(row, "SireName"));
                string damNameKey = NormalizePedigreeKey(RowString(row, "DamName"));
                string damSireKey = NormalizePedigreeKey(RowString(row, "DamSireName"));
                string damKey = string.IsNullOrEmpty(damNameKey)
                    ? string.Empty
                    : damNameKey + "|" + damSireKey;

                return new RunnerPedigreeInfo(sireKey, damKey, damSireKey);
            }

            private static string NormalizePedigreeKey(string? value)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return string.Empty;
                }

                var normalized = FeatureText.NormalizeHorseName(value);
                if (string.IsNullOrEmpty(normalized))
                {
                    return string.Empty;
                }

                var builder = new System.Text.StringBuilder(normalized.Length);
                foreach (char character in normalized)
                {
                    if (char.IsLetterOrDigit(character) || character == ' ')
                    {
                        builder.Append(character);
                    }
                }

                return builder.ToString().Trim();
            }

            private static void AddSectionalHistoryFeatures(
                Dictionary<string, object?> row,
                List<HistoryEntry> history)
            {
                var sectionalHistory = history.Where(entry => entry.HasSectional).ToList();
                int count = sectionalHistory.Count;

                row["SectionalHasHistory"] = count > 0;
                row["SectionalStarts"] = count;
                if (count == 0)
                {
                    row["SectionalLastFinishSpeedPct"] = 0f;
                    row["SectionalAvgFinishSpeedPctLast3"] = 0f;
                    row["SectionalAvgFinishSpeedPctLast5"] = 0f;
                    row["SectionalBestFinishSpeedPctLast5"] = 0f;
                    row["SectionalFinishSpeedTrendLast5"] = 0f;
                    row["SectionalLast3FSecondsLast"] = 0f;
                    row["SectionalAvgLast3FSecondsLast5"] = 0f;
                    row["SectionalLast3FPercentileLast"] = 0.5f;
                    row["SectionalAvgLast3FPercentileLast3"] = 0.5f;
                    row["SectionalAvgLast3FPercentileLast5"] = 0.5f;
                    row["SectionalBestLast3FPercentileLast5"] = 0.5f;
                    row["SectionalClosingRankNormLast"] = 0.5f;
                    row["SectionalAvgClosingRankNormLast5"] = 0.5f;
                    row["SectionalEarlyRankNormLast"] = 0.5f;
                    row["SectionalAvgEarlyRankNormLast5"] = 0.5f;
                    row["SectionalPaceStyleLast"] = 0f;
                    row["SectionalAvgPaceStyleLast5"] = 0f;

                    // Null sources are skipped by AddRankRelative, so unknown
                    // sectional histories stay neutral rather than being ranked
                    // as the worst in the field.
                    row["SectionalFinishSpeedRankRelative"] = null;
                    row["SectionalLast3FPercentileRankRelative"] = null;
                    row["SectionalClosingRankRankRelative"] = null;
                    return;
                }

                var last = sectionalHistory[^1];
                var recent3 = sectionalHistory.Skip(Math.Max(0, count - 3)).ToList();
                var recent5 = sectionalHistory.Skip(Math.Max(0, count - 5)).ToList();
                float avgFinishSpeed5 = recent5.Average(entry => entry.SectionalFinishSpeedPct);
                float avgPercentile5 = recent5.Average(entry => entry.SectionalLast3FPercentile);

                row["SectionalLastFinishSpeedPct"] = last.SectionalFinishSpeedPct;
                row["SectionalAvgFinishSpeedPctLast3"] = recent3.Average(entry => entry.SectionalFinishSpeedPct);
                row["SectionalAvgFinishSpeedPctLast5"] = avgFinishSpeed5;
                row["SectionalBestFinishSpeedPctLast5"] = recent5.Max(entry => entry.SectionalFinishSpeedPct);
                row["SectionalFinishSpeedTrendLast5"] = last.SectionalFinishSpeedPct - avgFinishSpeed5;
                row["SectionalLast3FSecondsLast"] = last.SectionalLast3FSeconds;
                row["SectionalAvgLast3FSecondsLast5"] = recent5.Average(entry => entry.SectionalLast3FSeconds);
                row["SectionalLast3FPercentileLast"] = last.SectionalLast3FPercentile;
                row["SectionalAvgLast3FPercentileLast3"] = recent3.Average(entry => entry.SectionalLast3FPercentile);
                row["SectionalAvgLast3FPercentileLast5"] = avgPercentile5;
                row["SectionalBestLast3FPercentileLast5"] = recent5.Max(entry => entry.SectionalLast3FPercentile);
                row["SectionalClosingRankNormLast"] = last.SectionalClosingPositionNorm;
                row["SectionalAvgClosingRankNormLast5"] = recent5.Average(entry => entry.SectionalClosingPositionNorm);
                row["SectionalEarlyRankNormLast"] = last.SectionalEarlyPositionNorm;
                row["SectionalAvgEarlyRankNormLast5"] = recent5.Average(entry => entry.SectionalEarlyPositionNorm);
                row["SectionalPaceStyleLast"] = last.SectionalPaceStyle;
                row["SectionalAvgPaceStyleLast5"] = recent5.Average(entry => entry.SectionalPaceStyle);
            }

            private void AddPedigreeFeatures(
                Dictionary<string, object?> row,
                RunnerPedigreeInfo pedigree,
                string surface,
                string going,
                string bucket)
            {
                bool hasSire = !string.IsNullOrEmpty(pedigree.SireKey);
                bool hasDam = !string.IsNullOrEmpty(pedigree.DamKey);
                bool hasDamSire = !string.IsNullOrEmpty(pedigree.DamSireKey);
                row["PedigreeKnown"] = hasSire || hasDam;

                _sireStats.TryGetValue(pedigree.SireKey, out var sireStat);
                _sireSurfaceStats.TryGetValue((pedigree.SireKey, surface), out var sireSurfaceStat);
                _sireGoingStats.TryGetValue((pedigree.SireKey, going), out var sireGoingStat);
                _sireDistanceStats.TryGetValue((pedigree.SireKey, bucket), out var sireDistanceStat);
                _damStats.TryGetValue(pedigree.DamKey, out var damStat);
                _damSireStats.TryGetValue(pedigree.DamSireKey, out var damSireStat);

                if (hasSire)
                {
                    row["PedigreeSireStarts"] = sireStat.starts;
                    row["PedigreeSireWinRate"] = _trainer.SmoothedWinRate(sireStat.wins, sireStat.starts);
                    row["PedigreeSireAvgNormPos"] = sireStat.completedStarts > 0
                        ? sireStat.sumNorm / sireStat.completedStarts
                        : NeutralNormPosition;
                    row["PedigreeSireLastNormPos"] = sireStat.starts > 0
                        ? sireStat.lastNorm
                        : NeutralNormPosition;
                    row["PedigreeSireSurfaceStarts"] = sireSurfaceStat.starts;
                    row["PedigreeSireSurfaceWinRate"] = _trainer.SmoothedWinRate(
                        sireSurfaceStat.wins,
                        sireSurfaceStat.starts);
                    row["PedigreeSireGoingStarts"] = sireGoingStat.starts;
                    row["PedigreeSireGoingWinRate"] = _trainer.SmoothedWinRate(
                        sireGoingStat.wins,
                        sireGoingStat.starts);
                    row["PedigreeSireDistanceStarts"] = sireDistanceStat.starts;
                    row["PedigreeSireDistanceWinRate"] = _trainer.SmoothedWinRate(
                        sireDistanceStat.wins,
                        sireDistanceStat.starts);
                }
                else
                {
                    row["PedigreeSireStarts"] = 0;
                    row["PedigreeSireWinRate"] = null;
                    row["PedigreeSireAvgNormPos"] = NeutralNormPosition;
                    row["PedigreeSireLastNormPos"] = NeutralNormPosition;
                    row["PedigreeSireSurfaceStarts"] = 0;
                    row["PedigreeSireSurfaceWinRate"] = 0f;
                    row["PedigreeSireGoingStarts"] = 0;
                    row["PedigreeSireGoingWinRate"] = 0f;
                    row["PedigreeSireDistanceStarts"] = 0;
                    row["PedigreeSireDistanceWinRate"] = 0f;
                }

                if (hasDam)
                {
                    row["PedigreeDamStarts"] = damStat.starts;
                    row["PedigreeDamWinRate"] = _trainer.SmoothedWinRate(damStat.wins, damStat.starts);
                    row["PedigreeDamAvgNormPos"] = damStat.completedStarts > 0
                        ? damStat.sumNorm / damStat.completedStarts
                        : NeutralNormPosition;
                    row["PedigreeDamLastNormPos"] = damStat.starts > 0
                        ? damStat.lastNorm
                        : NeutralNormPosition;
                }
                else
                {
                    row["PedigreeDamStarts"] = 0;
                    row["PedigreeDamWinRate"] = null;
                    row["PedigreeDamAvgNormPos"] = NeutralNormPosition;
                    row["PedigreeDamLastNormPos"] = NeutralNormPosition;
                }

                if (hasDamSire)
                {
                    row["PedigreeDamSireStarts"] = damSireStat.starts;
                    row["PedigreeDamSireWinRate"] = _trainer.SmoothedWinRate(
                        damSireStat.wins,
                        damSireStat.starts);
                    row["PedigreeDamSireAvgNormPos"] = damSireStat.completedStarts > 0
                        ? damSireStat.sumNorm / damSireStat.completedStarts
                        : NeutralNormPosition;
                }
                else
                {
                    row["PedigreeDamSireStarts"] = 0;
                    row["PedigreeDamSireWinRate"] = 0f;
                    row["PedigreeDamSireAvgNormPos"] = NeutralNormPosition;
                }
            }

            private static void AddPedigreeStat(
                Dictionary<string, (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> stats,
                string key,
                bool won,
                float normFinish,
                bool completed)
            {
                if (string.IsNullOrEmpty(key))
                {
                    return;
                }

                float completedNormFinish = completed ? normFinish : 0f;
                stats.TryGetValue(key, out var stat);
                stat.starts++;
                if (completed) stat.completedStarts++;
                stat.sumNorm += completedNormFinish;
                if (won)
                {
                    stat.wins++;
                }
                stat.lastNorm = normFinish;
                stats[key] = stat;
            }

            private static void AddPedigreeStat(
                Dictionary<(string key, string bucket), (int starts, int wins, float sumNorm, float lastNorm, int completedStarts)> stats,
                string key,
                string bucket,
                bool won,
                float normFinish,
                bool completed)
            {
                if (string.IsNullOrEmpty(key))
                {
                    return;
                }

                float completedNormFinish = completed ? normFinish : 0f;
                stats.TryGetValue((key, bucket), out var stat);
                stat.starts++;
                if (completed) stat.completedStarts++;
                stat.sumNorm += completedNormFinish;
                if (won)
                {
                    stat.wins++;
                }
                stat.lastNorm = normFinish;
                stats[(key, bucket)] = stat;
            }

            private const int MarketSkillShortDays = 90;
            private const int MarketSkillYearDays = 365;
            private const int MarketSkillThreeYearDays = 1095;
            // Gamma-Poisson style prior in expected-win units: a runner with
            // no history has A/E 1.0, and small samples shrink toward 1.0.
            private const double MarketSkillPriorExpectedWins = 10d;
            // ROI is shrunk toward zero with this many pseudo-starts.
            private const double MarketSkillRoiPriorStarts = 20d;

            private readonly record struct MarketSkillSnapshot(
                MarketSkillTotals Short,
                MarketSkillTotals Medium,
                MarketSkillTotals Long);

            private struct MarketSkillTotals
            {
                public int Starts;
                public double ExpectedWins;
                public double ActualWins;
                public double Profit;

                public void Add(float expected, bool won, double profit)
                {
                    Starts++;
                    ExpectedWins += expected;
                    if (won)
                    {
                        ActualWins += 1d;
                    }
                    Profit += profit;
                }

                public void Add(float expected, bool won) => Add(expected, won, 0d);

                public void Subtract(float expected, bool won, double profit)
                {
                    Starts--;
                    ExpectedWins -= expected;
                    if (won)
                    {
                        ActualWins -= 1d;
                    }
                    Profit -= profit;
                }
            }

            /// <summary>
            /// Rolling market-skill totals for one connection. Entries are
            /// stored once and shared by the 90/365/1095-day windows; each
            /// window advances its own head pointer and running totals, so
            /// pruning is amortised O(1) and memory is one entry per start.
            /// </summary>
            private sealed class MarketSkillHistory
            {
                private readonly record struct Entry(
                    DateTime Date,
                    float Expected,
                    bool Won,
                    double Profit);

                private readonly List<Entry> _entries = new();
                private int _head90;
                private int _head365;
                private int _head1095;
                private MarketSkillTotals _short;
                private MarketSkillTotals _medium;
                private MarketSkillTotals _long;

                public void Add(DateTime date, float expected, bool won)
                {
                    if (!float.IsFinite(expected) || expected <= 0f || expected > 1f)
                    {
                        return;
                    }

                    double profit = won ? (1d / expected) - 1d : -1d;
                    var entry = new Entry(date, expected, won, profit);
                    _entries.Add(entry);
                    _short.Add(expected, won, profit);
                    _medium.Add(expected, won, profit);
                    _long.Add(expected, won, profit);
                }

                public MarketSkillSnapshot Snapshot(DateTime date)
                {
                    Advance(ref _head90, ref _short, date, MarketSkillShortDays);
                    Advance(ref _head365, ref _medium, date, MarketSkillYearDays);
                    Advance(ref _head1095, ref _long, date, MarketSkillThreeYearDays);
                    CompactIfNeeded();
                    return new MarketSkillSnapshot(_short, _medium, _long);
                }

                private void Advance(
                    ref int head,
                    ref MarketSkillTotals totals,
                    DateTime date,
                    int windowDays)
                {
                    while (head < _entries.Count)
                    {
                        var entry = _entries[head];
                        if ((date - entry.Date).TotalDays <= windowDays)
                        {
                            break;
                        }

                        totals.Subtract(entry.Expected, entry.Won, entry.Profit);
                        head++;
                    }
                }

                private void CompactIfNeeded()
                {
                    int remove = _head1095;
                    if (remove < 1024 || remove * 2 < _entries.Count)
                    {
                        return;
                    }

                    _entries.RemoveRange(0, remove);
                    _head90 -= remove;
                    _head365 -= remove;
                    _head1095 = 0;
                }
            }

            private void AddMarketAdjustedConnectionFeatures(
                Dictionary<string, object?> row,
                int? trainerId,
                int? jockeyId,
                DateTime date,
                int courseId,
                string going,
                string bucket,
                int classVal)
            {
                var trainerSnapshot = default(MarketSkillSnapshot);
                if (trainerId.HasValue &&
                    _trainerMarketSkill.TryGetValue(trainerId.Value, out var trainerHistory))
                {
                    trainerSnapshot = trainerHistory.Snapshot(date);
                }
                WriteMarketSkillWindowFeatures(row, "MarketAdjustedTrainer", trainerSnapshot);

                var jockeySnapshot = default(MarketSkillSnapshot);
                if (jockeyId.HasValue &&
                    _jockeyMarketSkill.TryGetValue(jockeyId.Value, out var jockeyHistory))
                {
                    jockeySnapshot = jockeyHistory.Snapshot(date);
                }
                WriteMarketSkillWindowFeatures(row, "MarketAdjustedJockey", jockeySnapshot);

                var pairSnapshot = default(MarketSkillSnapshot);
                if (trainerId.HasValue &&
                    jockeyId.HasValue &&
                    _trainerJockeyMarketSkill.TryGetValue(
                        (trainerId.Value, jockeyId.Value),
                        out var pairHistory))
                {
                    pairSnapshot = pairHistory.Snapshot(date);
                }
                WriteMarketSkillWindowFeatures(row, "MarketAdjustedTrainerJockey", pairSnapshot);

                MarketSkillTotals trainerCourse = default;
                MarketSkillTotals trainerGoing = default;
                MarketSkillTotals trainerDistance = default;
                MarketSkillTotals trainerClass = default;
                if (trainerId.HasValue)
                {
                    int tid = trainerId.Value;
                    if (courseId > 0)
                    {
                        _trainerMarketCourseStats.TryGetValue((tid, courseId), out trainerCourse);
                    }
                    if (!string.IsNullOrEmpty(going))
                    {
                        _trainerMarketGoingStats.TryGetValue((tid, going), out trainerGoing);
                    }
                    if (!string.IsNullOrEmpty(bucket))
                    {
                        _trainerMarketDistanceStats.TryGetValue((tid, bucket), out trainerDistance);
                    }
                    if (classVal > 0)
                    {
                        _trainerMarketClassStats.TryGetValue((tid, classVal), out trainerClass);
                    }
                }
                row["MarketAdjustedTrainerCourseAe"] = ShrunkMarketAe(trainerCourse);
                row["MarketAdjustedTrainerGoingAe"] = ShrunkMarketAe(trainerGoing);
                row["MarketAdjustedTrainerDistanceAe"] = ShrunkMarketAe(trainerDistance);
                row["MarketAdjustedTrainerClassAe"] = ShrunkMarketAe(trainerClass);

                MarketSkillTotals jockeyCourse = default;
                MarketSkillTotals jockeyGoing = default;
                MarketSkillTotals jockeyDistance = default;
                MarketSkillTotals jockeyClass = default;
                if (jockeyId.HasValue)
                {
                    int jid = jockeyId.Value;
                    if (courseId > 0)
                    {
                        _jockeyMarketCourseStats.TryGetValue((jid, courseId), out jockeyCourse);
                    }
                    if (!string.IsNullOrEmpty(going))
                    {
                        _jockeyMarketGoingStats.TryGetValue((jid, going), out jockeyGoing);
                    }
                    if (!string.IsNullOrEmpty(bucket))
                    {
                        _jockeyMarketDistanceStats.TryGetValue((jid, bucket), out jockeyDistance);
                    }
                    if (classVal > 0)
                    {
                        _jockeyMarketClassStats.TryGetValue((jid, classVal), out jockeyClass);
                    }
                }
                row["MarketAdjustedJockeyCourseAe"] = ShrunkMarketAe(jockeyCourse);
                row["MarketAdjustedJockeyGoingAe"] = ShrunkMarketAe(jockeyGoing);
                row["MarketAdjustedJockeyDistanceAe"] = ShrunkMarketAe(jockeyDistance);
                row["MarketAdjustedJockeyClassAe"] = ShrunkMarketAe(jockeyClass);
            }

            private static void WriteMarketSkillWindowFeatures(
                Dictionary<string, object?> row,
                string prefix,
                MarketSkillSnapshot snapshot)
            {
                WriteMarketSkillWindow(row, prefix, "90d", snapshot.Short);
                WriteMarketSkillWindow(row, prefix, "365d", snapshot.Medium);
                WriteMarketSkillWindow(row, prefix, "1095d", snapshot.Long);
            }

            private static void WriteMarketSkillWindow(
                Dictionary<string, object?> row,
                string prefix,
                string suffix,
                MarketSkillTotals totals)
            {
                row[$"{prefix}Ae{suffix}"] = ShrunkMarketAe(totals);
                row[$"{prefix}WinsAboveExpected{suffix}"] = ShrunkMarketWinsAboveExpected(totals);
                row[$"{prefix}Roi{suffix}"] = ShrunkMarketRoi(totals);
                row[$"{prefix}Starts{suffix}"] = totals.Starts;
            }

            private static float ShrunkMarketAe(MarketSkillTotals totals)
            {
                double denominator = totals.ExpectedWins + MarketSkillPriorExpectedWins;
                return denominator > 0d
                    ? (float)((totals.ActualWins + MarketSkillPriorExpectedWins) / denominator)
                    : 1f;
            }

            private static float ShrunkMarketWinsAboveExpected(MarketSkillTotals totals)
            {
                double denominator = totals.ExpectedWins + MarketSkillPriorExpectedWins;
                return denominator > 0d
                    ? (float)(totals.ExpectedWins * (totals.ActualWins - totals.ExpectedWins) / denominator)
                    : 0f;
            }

            private static float ShrunkMarketRoi(MarketSkillTotals totals)
            {
                double denominator = totals.Starts + MarketSkillRoiPriorStarts;
                return denominator > 0d
                    ? (float)(totals.Profit / denominator)
                    : 0f;
            }

            private static void AddMarketSkillSegment<TKey>(
                Dictionary<TKey, MarketSkillTotals> stats,
                TKey key,
                float expected,
                bool won)
                where TKey : notnull
            {
                stats.TryGetValue(key, out var totals);
                totals.Add(expected, won);
                stats[key] = totals;
            }

            /// <summary>
            /// Applies the post-race state changes that were captured while the
            /// features were computed. Keeping this separate means the feature loop
            /// runs once per race instead of twice, and no row snapshot/restore is
            /// needed to prevent the current result leaking into its own features.
            /// </summary>
            private void ApplyUpdates(List<RunnerUpdate> updates)
            {
                bool marketAdjustedEnabled = IsBlockEnabled(FeatureBlocks.MarketAdjustedConnections);
                bool breedingEnabled = IsBlockEnabled(FeatureBlocks.Breeding);
                bool deepFormEnabled = IsBlockEnabled(FeatureBlocks.DeepForm);
                bool raceContextEnabled = IsBlockEnabled(FeatureBlocks.RaceContext);
                bool collateralFormEnabled = IsBlockEnabled(FeatureBlocks.CollateralForm);
                bool courseGoingResponseEnabled = IsBlockEnabled(FeatureBlocks.CourseGoingResponse);
                bool jockeyEquipmentEnabled = IsBlockEnabled(FeatureBlocks.JockeyEquipmentIntent);
                double raceFieldRatingSum = 0d;
                int raceFieldRatingCount = 0;
                if (collateralFormEnabled)
                {
                    foreach (var ratingUpdate in updates)
                    {
                        if (ratingUpdate.Rating.HasValue)
                        {
                            raceFieldRatingSum += ratingUpdate.Rating.Value;
                            raceFieldRatingCount++;
                        }
                    }
                }
                float raceFieldRatingMean = raceFieldRatingCount > 0
                    ? (float)(raceFieldRatingSum / raceFieldRatingCount)
                    : 0f;
                var raceCollateralAccumulators = collateralFormEnabled
                    ? new Dictionary<int, CollateralAccumulator>(updates.Count)
                    : null;

                foreach (var update in updates)
                {
                    int horseId = update.HorseId;
                    DateTime date = update.Date;
                    short? finish = update.Finish;
                    float normFinish = update.NormFinish;
                    // Non-finishers keep their start/win-loss in `starts`/`wins`
                    // but contribute nothing to completed-position averages.
                    float completedNormFinish = finish.HasValue ? normFinish : 0f;
                    bool won = update.Won;
                    int classVal = update.ClassVal;
                    string going = update.Going;
                    string surface = update.Surface;
                    int courseId = update.CourseId;
                    string bucket = update.Bucket;
                    int distanceYards = update.DistanceYards;
                    int? trainerId = update.TrainerId;
                    int? jockeyId = update.JockeyId;

                    // Consume any collateral links waiting for this horse's
                    // next run. Each rival's next start updates the accumulator
                    // of the earlier race in which it opposed the current
                    // runner; links are removed immediately afterwards.
                    if (_pendingCollateralUpdates.TryGetValue(horseId, out var pendingCollateral))
                    {
                        foreach (var pending in pendingCollateral)
                        {
                            pending.Target.RecordOpponentNextRun(
                                finish,
                                normFinish,
                                update.Rating,
                                pending.OpponentRatingAtRace);
                        }
                        _pendingCollateralUpdates.Remove(horseId);
                    }

                    // Update market-adjusted connection skill only for races
                    // where the complete field had a coherent pre-off market
                    // price. Partial books would bias expected wins because
                    // their probabilities sum to one over only the priced
                    // subset.
                    if (marketAdjustedEnabled && update.MarketProbabilityKnown)
                    {
                        float expected = update.MarketProbability;
                        if (trainerId.HasValue)
                        {
                            int tid = trainerId.Value;
                            if (!_trainerMarketSkill.TryGetValue(tid, out var trainerSkill))
                            {
                                trainerSkill = new MarketSkillHistory();
                                _trainerMarketSkill[tid] = trainerSkill;
                            }
                            trainerSkill.Add(date, expected, won);
                            if (courseId > 0)
                            {
                                AddMarketSkillSegment(
                                    _trainerMarketCourseStats,
                                    (tid, courseId),
                                    expected,
                                    won);
                            }
                            if (!string.IsNullOrEmpty(going))
                            {
                                AddMarketSkillSegment(
                                    _trainerMarketGoingStats,
                                    (tid, going),
                                    expected,
                                    won);
                            }
                            if (!string.IsNullOrEmpty(bucket))
                            {
                                AddMarketSkillSegment(
                                    _trainerMarketDistanceStats,
                                    (tid, bucket),
                                    expected,
                                    won);
                            }
                            if (classVal > 0)
                            {
                                AddMarketSkillSegment(
                                    _trainerMarketClassStats,
                                    (tid, classVal),
                                    expected,
                                    won);
                            }
                        }

                        if (jockeyId.HasValue)
                        {
                            int jid = jockeyId.Value;
                            if (!_jockeyMarketSkill.TryGetValue(jid, out var jockeySkill))
                            {
                                jockeySkill = new MarketSkillHistory();
                                _jockeyMarketSkill[jid] = jockeySkill;
                            }
                            jockeySkill.Add(date, expected, won);
                            if (courseId > 0)
                            {
                                AddMarketSkillSegment(
                                    _jockeyMarketCourseStats,
                                    (jid, courseId),
                                    expected,
                                    won);
                            }
                            if (!string.IsNullOrEmpty(going))
                            {
                                AddMarketSkillSegment(
                                    _jockeyMarketGoingStats,
                                    (jid, going),
                                    expected,
                                    won);
                            }
                            if (!string.IsNullOrEmpty(bucket))
                            {
                                AddMarketSkillSegment(
                                    _jockeyMarketDistanceStats,
                                    (jid, bucket),
                                    expected,
                                    won);
                            }
                            if (classVal > 0)
                            {
                                AddMarketSkillSegment(
                                    _jockeyMarketClassStats,
                                    (jid, classVal),
                                    expected,
                                    won);
                            }
                        }

                        if (trainerId.HasValue && jockeyId.HasValue)
                        {
                            var pairSkillKey = (trainerId.Value, jockeyId.Value);
                            if (!_trainerJockeyMarketSkill.TryGetValue(pairSkillKey, out var pairSkill))
                            {
                                pairSkill = new MarketSkillHistory();
                                _trainerJockeyMarketSkill[pairSkillKey] = pairSkill;
                            }
                            pairSkill.Add(date, expected, won);
                        }
                    }

                    var horseClassKey = (horseId, classVal);
                    _horseClassStats.TryGetValue(horseClassKey, out var horseClassStat);
                    horseClassStat.starts++; if (finish.HasValue) horseClassStat.completedStarts++;
                    horseClassStat.sumNorm += completedNormFinish;
                    if (won) horseClassStat.wins++;
                    horseClassStat.lastNorm = normFinish;
                    _horseClassStats[horseClassKey] = horseClassStat;

                    if (trainerId.HasValue)
                    {
                        var trainerClassKey = (trainerId.Value, classVal);
                        _trainerClassStats.TryGetValue(trainerClassKey, out var trainerClassStat);
                        trainerClassStat.starts++; if (finish.HasValue) trainerClassStat.completedStarts++;
                        trainerClassStat.sumNorm += completedNormFinish;
                        if (won) trainerClassStat.wins++;
                        trainerClassStat.lastNorm = normFinish;
                        _trainerClassStats[trainerClassKey] = trainerClassStat;
                    }

                    if (jockeyId.HasValue)
                    {
                        var jockeyClassKey = (jockeyId.Value, classVal);
                        _jockeyClassStats.TryGetValue(jockeyClassKey, out var jockeyClassStat);
                        jockeyClassStat.starts++; if (finish.HasValue) jockeyClassStat.completedStarts++;
                        jockeyClassStat.sumNorm += completedNormFinish;
                        if (won) jockeyClassStat.wins++;
                        jockeyClassStat.lastNorm = normFinish;
                        _jockeyClassStats[jockeyClassKey] = jockeyClassStat;
                    }

                    if (!_horseHistory.TryGetValue(horseId, out var history))
                    {
                        history = new List<HistoryEntry>();
                        _horseHistory[horseId] = history;
                    }

                    if (jockeyEquipmentEnabled)
                    {
                        if (jockeyId.HasValue && jockeyId.Value > 0 && update.RunStyle.HasComment)
                        {
                            if (!_jockeyStyleStats.TryGetValue(jockeyId.Value, out var jockeyStyle))
                            {
                                jockeyStyle = new JockeyStyleTracker();
                                _jockeyStyleStats[jockeyId.Value] = jockeyStyle;
                            }
                            jockeyStyle.Add(update.RunStyle);
                        }

                        if (trainerId.HasValue && trainerId.Value > 0 && history.Count > 0)
                        {
                            bool firstHeadgear =
                                !string.IsNullOrWhiteSpace(update.Headgear) &&
                                string.IsNullOrWhiteSpace(history[^1].Headgear);
                            bool layoff60 = (date - history[^1].Date).TotalDays >= 60d;
                            if (firstHeadgear || layoff60)
                            {
                                if (!_trainerIntentStats.TryGetValue(trainerId.Value, out var trainerIntent))
                                {
                                    trainerIntent = new TrainerIntentStats();
                                    _trainerIntentStats[trainerId.Value] = trainerIntent;
                                }
                                bool placed = finish.HasValue && finish.Value >= 1 && finish.Value <= 3;
                                trainerIntent.Add(
                                    firstHeadgear,
                                    layoff60,
                                    won,
                                    placed,
                                    completedNormFinish);
                            }
                        }
                    }

                    CollateralAccumulator? collateral = null;
                    if (collateralFormEnabled)
                    {
                        collateral = new CollateralAccumulator
                        {
                            OpponentsCount = Math.Max(0, updates.Count - 1),
                            FieldRatingMean = raceFieldRatingMean
                        };
                        raceCollateralAccumulators![horseId] = collateral;
                    }

                    history.Add(new HistoryEntry(
                        date,
                        normFinish,
                        finish,
                        going,
                        surface,
                        courseId,
                        bucket,
                        classVal,
                        update.Speed,
                        update.SpeedDiff,
                        update.BeatenLengths,
                        update.BeatenLengthsKnown,
                        update.Age,
                        won,
                        update.Rating,
                        update.Weight,
                        update.RunStyle,
                        finish.HasValue,
                        jockeyId ?? 0,
                        trainerId ?? 0,
                        distanceYards,
                        update.Headgear,
                        update.Medication,
                        update.HasSectional,
                        update.SectionalFinishSpeedPct,
                        update.SectionalLast3FPercentile,
                        update.SectionalLast3FSeconds,
                        update.SectionalEarlyPositionNorm,
                        update.SectionalClosingPositionNorm,
                        update.SectionalPaceStyle,
                        update.PerformanceRating,
                        collateral));
                    if (history.Count > HistoryLength)
                    {
                        history.RemoveAt(0);
                    }

                    if (!_surfaceStats.TryGetValue(horseId, out var surfaceDict))
                    {
                        surfaceDict = new();
                        _surfaceStats[horseId] = surfaceDict;
                    }
                    if (!surfaceDict.TryGetValue(surface, out var surfaceStats))
                    {
                        surfaceStats = (0, 0, 0f, 0f, 0);
                    }
                    surfaceStats.starts++; if (finish.HasValue) surfaceStats.completedStarts++;
                    surfaceStats.sumNorm += completedNormFinish;
                    if (won) surfaceStats.wins++;
                    surfaceStats.lastNorm = normFinish;
                    surfaceDict[surface] = surfaceStats;

                    if (!_goingStats.TryGetValue(horseId, out var goingDict))
                    {
                        goingDict = new();
                        _goingStats[horseId] = goingDict;
                    }
                    if (!goingDict.TryGetValue(going, out var goingStats))
                    {
                        goingStats = (0, 0, 0f, 0f, 0);
                    }
                    goingStats.starts++; if (finish.HasValue) goingStats.completedStarts++;
                    goingStats.sumNorm += completedNormFinish;
                    if (won) goingStats.wins++;
                    goingStats.lastNorm = normFinish;
                    goingDict[going] = goingStats;

                    string goingCourseKey = going + "_" + courseId;
                    if (!_goingCourseStats.TryGetValue(horseId, out var goingCourseDict))
                    {
                        goingCourseDict = new();
                        _goingCourseStats[horseId] = goingCourseDict;
                    }
                    if (!goingCourseDict.TryGetValue(goingCourseKey, out var goingCourseStats))
                    {
                        goingCourseStats = (0, 0, 0f, 0f, 0);
                    }
                    goingCourseStats.starts++; if (finish.HasValue) goingCourseStats.completedStarts++;
                    goingCourseStats.sumNorm += completedNormFinish;
                    if (won) goingCourseStats.wins++;
                    goingCourseStats.lastNorm = normFinish;
                    goingCourseDict[goingCourseKey] = goingCourseStats;

                    if (!_courseStats.TryGetValue(horseId, out var courseDict))
                    {
                        courseDict = new();
                        _courseStats[horseId] = courseDict;
                    }
                    if (!courseDict.TryGetValue(courseId, out var courseStats))
                    {
                        courseStats = (0, 0, 0f, 0f, 0);
                    }
                    courseStats.starts++; if (finish.HasValue) courseStats.completedStarts++;
                    courseStats.sumNorm += completedNormFinish;
                    if (won) courseStats.wins++;
                    courseStats.lastNorm = normFinish;
                    courseDict[courseId] = courseStats;

                    if (!_ageStats.TryGetValue(horseId, out var ageDict))
                    {
                        ageDict = new();
                        _ageStats[horseId] = ageDict;
                    }
                    if (!ageDict.TryGetValue(update.AgeRestriction, out var ageStats))
                    {
                        ageStats = (0, 0, 0f, 0f, 0);
                    }
                    ageStats.starts++; if (finish.HasValue) ageStats.completedStarts++;
                    ageStats.sumNorm += completedNormFinish;
                    if (won) ageStats.wins++;
                    ageStats.lastNorm = normFinish;
                    ageDict[update.AgeRestriction] = ageStats;

                    if (!_distanceBucketStats.TryGetValue(horseId, out var distanceBucketDict))
                    {
                        distanceBucketDict = new();
                        _distanceBucketStats[horseId] = distanceBucketDict;
                    }
                    if (!distanceBucketDict.TryGetValue(bucket, out var distanceBucketStats))
                    {
                        distanceBucketStats = (0, 0, 0f, 0f, 0);
                    }
                    distanceBucketStats.starts++; if (finish.HasValue) distanceBucketStats.completedStarts++;
                    distanceBucketStats.sumNorm += completedNormFinish;
                    if (won) distanceBucketStats.wins++;
                    distanceBucketStats.lastNorm = normFinish;
                    distanceBucketDict[bucket] = distanceBucketStats;

                    var goingDistanceKey = (horseId, going, bucket);
                    _goingDistanceStats.TryGetValue(goingDistanceKey, out var goingDistanceStats);
                    goingDistanceStats.starts++; if (finish.HasValue) goingDistanceStats.completedStarts++;
                    goingDistanceStats.sumNorm += completedNormFinish;
                    if (won) goingDistanceStats.wins++;
                    goingDistanceStats.lastNorm = normFinish;
                    _goingDistanceStats[goingDistanceKey] = goingDistanceStats;

                    // Only known draws enter draw-bias pools (including the
                    // baselines); missing draws previously contaminated a
                    // pooled draw-0 bucket.
                    if (update.DrawKnown)
                    {
                        var drawKey = (courseId, bucket, update.Draw);
                        _drawStats.TryGetValue(drawKey, out var drawStats);
                        drawStats.starts++;
                        if (won) drawStats.wins++;
                        _drawStats[drawKey] = drawStats;

                        var drawBaselineKey = (courseId, bucket);
                        _drawBaselineStats.TryGetValue(drawBaselineKey, out var drawBaselineStats);
                        drawBaselineStats.starts++;
                        if (won) drawBaselineStats.wins++;
                        _drawBaselineStats[drawBaselineKey] = drawBaselineStats;

                        if (raceContextEnabled)
                        {
                            var drawGoingKey = (courseId, bucket, going, update.Draw);
                            _drawGoingStats.TryGetValue(drawGoingKey, out var drawGoingStats);
                            drawGoingStats.starts++;
                            if (won) drawGoingStats.wins++;
                            _drawGoingStats[drawGoingKey] = drawGoingStats;

                            var drawGoingBaselineKey = (courseId, bucket, going);
                            _drawGoingBaselineStats.TryGetValue(drawGoingBaselineKey, out var drawGoingBaselineStats);
                            drawGoingBaselineStats.starts++;
                            if (won) drawGoingBaselineStats.wins++;
                            _drawGoingBaselineStats[drawGoingBaselineKey] = drawGoingBaselineStats;
                        }
                    }

                    _horseDistanceAll.TryGetValue(horseId, out var allDistances);
                    allDistances.sum += distanceYards;
                    allDistances.count++;
                    _horseDistanceAll[horseId] = allDistances;
                    _horseLastDistance[horseId] = distanceYards;

                    _horseDistanceWins.TryGetValue(horseId, out var winningDistances);
                    if (won)
                    {
                        winningDistances.sum += distanceYards;
                        winningDistances.count++;
                    }
                    _horseDistanceWins[horseId] = winningDistances;

                    // Sire/dam progeny statistics are updated only after the
                    // race, exactly like trainer and jockey form. The current
                    // runner's pedigree identifies which family pools to
                    // advance; it is never read back into the same race.
                    if (breedingEnabled)
                    {
                        if (!string.IsNullOrEmpty(update.SireKey))
                        {
                            AddPedigreeStat(_sireStats, update.SireKey, won, normFinish, finish.HasValue);
                            AddPedigreeStat(_sireSurfaceStats, update.SireKey, surface, won, normFinish, finish.HasValue);
                            AddPedigreeStat(_sireGoingStats, update.SireKey, going, won, normFinish, finish.HasValue);
                            AddPedigreeStat(_sireDistanceStats, update.SireKey, bucket, won, normFinish, finish.HasValue);
                        }
                        if (!string.IsNullOrEmpty(update.DamKey))
                        {
                            AddPedigreeStat(_damStats, update.DamKey, won, normFinish, finish.HasValue);
                        }
                        if (!string.IsNullOrEmpty(update.DamSireKey))
                        {
                            AddPedigreeStat(_damSireStats, update.DamSireKey, won, normFinish, finish.HasValue);
                        }
                    }

                    if (trainerId.HasValue)
                    {
                        if (!_trainerSurfaceStats.TryGetValue(trainerId.Value, out var trainerSurfaceDict))
                        {
                            trainerSurfaceDict = new();
                            _trainerSurfaceStats[trainerId.Value] = trainerSurfaceDict;
                        }
                        if (!trainerSurfaceDict.TryGetValue(surface, out var trainerSurfaceStats))
                        {
                            trainerSurfaceStats = (0, 0, 0f, 0f, 0);
                        }
                        trainerSurfaceStats.starts++; if (finish.HasValue) trainerSurfaceStats.completedStarts++;
                        trainerSurfaceStats.sumNorm += completedNormFinish;
                        if (won) trainerSurfaceStats.wins++;
                        trainerSurfaceStats.lastNorm = normFinish;
                        trainerSurfaceDict[surface] = trainerSurfaceStats;

                        if (!_trainerGoingStats.TryGetValue(trainerId.Value, out var trainerGoingDict))
                        {
                            trainerGoingDict = new();
                            _trainerGoingStats[trainerId.Value] = trainerGoingDict;
                        }
                        if (!trainerGoingDict.TryGetValue(going, out var trainerGoingStats))
                        {
                            trainerGoingStats = (0, 0, 0f, 0f, 0);
                        }
                        trainerGoingStats.starts++; if (finish.HasValue) trainerGoingStats.completedStarts++;
                        trainerGoingStats.sumNorm += completedNormFinish;
                        if (won) trainerGoingStats.wins++;
                        trainerGoingStats.lastNorm = normFinish;
                        trainerGoingDict[going] = trainerGoingStats;

                        if (!_trainerDistanceStats.TryGetValue(trainerId.Value, out var trainerDistanceDict))
                        {
                            trainerDistanceDict = new();
                            _trainerDistanceStats[trainerId.Value] = trainerDistanceDict;
                        }
                        if (!trainerDistanceDict.TryGetValue(bucket, out var trainerDistanceStats))
                        {
                            trainerDistanceStats = (0, 0, 0f, 0f, 0);
                        }
                        trainerDistanceStats.starts++; if (finish.HasValue) trainerDistanceStats.completedStarts++;
                        trainerDistanceStats.sumNorm += completedNormFinish;
                        if (won) trainerDistanceStats.wins++;
                        trainerDistanceStats.lastNorm = normFinish;
                        trainerDistanceDict[bucket] = trainerDistanceStats;

                        var trainerCourseKey = (trainerId.Value, courseId);
                        _trainerCourseStats.TryGetValue(trainerCourseKey, out var trainerCourseStats);
                        trainerCourseStats.starts++;
                        if (won) trainerCourseStats.wins++;
                        _trainerCourseStats[trainerCourseKey] = trainerCourseStats;

                        if (!_trainerStats.TryGetValue(trainerId.Value, out var trainerStat))
                        {
                            trainerStat = new RollingStat();
                        }
                        while (trainerStat.Recent.Count > 0 &&
                               (date - trainerStat.Recent.Peek().date).TotalDays > TrainerJockeyRecentDays)
                        {
                            trainerStat.Recent.Dequeue();
                        }
                        trainerStat.Starts++;
                        if (won) trainerStat.Wins++;
                        trainerStat.Recent.Enqueue((date, won));
                        while (trainerStat.Recent.Count > TrainerJockeyRecentStarts)
                        {
                            trainerStat.Recent.Dequeue();
                        }
                        _trainerStats[trainerId.Value] = trainerStat;
                    }

                    if (jockeyId.HasValue)
                    {
                        if (!_jockeySurfaceStats.TryGetValue(jockeyId.Value, out var jockeySurfaceDict))
                        {
                            jockeySurfaceDict = new();
                            _jockeySurfaceStats[jockeyId.Value] = jockeySurfaceDict;
                        }
                        if (!jockeySurfaceDict.TryGetValue(surface, out var jockeySurfaceStats))
                        {
                            jockeySurfaceStats = (0, 0, 0f, 0f, 0);
                        }
                        jockeySurfaceStats.starts++; if (finish.HasValue) jockeySurfaceStats.completedStarts++;
                        jockeySurfaceStats.sumNorm += completedNormFinish;
                        if (won) jockeySurfaceStats.wins++;
                        jockeySurfaceStats.lastNorm = normFinish;
                        jockeySurfaceDict[surface] = jockeySurfaceStats;

                        if (!_jockeyGoingStats.TryGetValue(jockeyId.Value, out var jockeyGoingDict))
                        {
                            jockeyGoingDict = new();
                            _jockeyGoingStats[jockeyId.Value] = jockeyGoingDict;
                        }
                        if (!jockeyGoingDict.TryGetValue(going, out var jockeyGoingStats))
                        {
                            jockeyGoingStats = (0, 0, 0f, 0f, 0);
                        }
                        jockeyGoingStats.starts++; if (finish.HasValue) jockeyGoingStats.completedStarts++;
                        jockeyGoingStats.sumNorm += completedNormFinish;
                        if (won) jockeyGoingStats.wins++;
                        jockeyGoingStats.lastNorm = normFinish;
                        jockeyGoingDict[going] = jockeyGoingStats;

                        if (!_jockeyDistanceStats.TryGetValue(jockeyId.Value, out var jockeyDistanceDict))
                        {
                            jockeyDistanceDict = new();
                            _jockeyDistanceStats[jockeyId.Value] = jockeyDistanceDict;
                        }
                        if (!jockeyDistanceDict.TryGetValue(bucket, out var jockeyDistanceStats))
                        {
                            jockeyDistanceStats = (0, 0, 0f, 0f, 0);
                        }
                        jockeyDistanceStats.starts++; if (finish.HasValue) jockeyDistanceStats.completedStarts++;
                        jockeyDistanceStats.sumNorm += completedNormFinish;
                        if (won) jockeyDistanceStats.wins++;
                        jockeyDistanceStats.lastNorm = normFinish;
                        jockeyDistanceDict[bucket] = jockeyDistanceStats;

                        var jockeyGoingDistanceKey = (jockeyId.Value, going, bucket);
                        _jockeyGoingDistanceStats.TryGetValue(jockeyGoingDistanceKey, out var jockeyGoingDistanceStats);
                        jockeyGoingDistanceStats.starts++; if (finish.HasValue) jockeyGoingDistanceStats.completedStarts++;
                        jockeyGoingDistanceStats.sumNorm += completedNormFinish;
                        if (won) jockeyGoingDistanceStats.wins++;
                        jockeyGoingDistanceStats.lastNorm = normFinish;
                        _jockeyGoingDistanceStats[jockeyGoingDistanceKey] = jockeyGoingDistanceStats;

                        var jockeyCourseKey = (jockeyId.Value, courseId);
                        _jockeyCourseStats.TryGetValue(jockeyCourseKey, out var jockeyCourseStats);
                        jockeyCourseStats.starts++;
                        if (won) jockeyCourseStats.wins++;
                        _jockeyCourseStats[jockeyCourseKey] = jockeyCourseStats;

                        if (!_jockeyStats.TryGetValue(jockeyId.Value, out var jockeyStat))
                        {
                            jockeyStat = new RollingStat();
                        }
                        while (jockeyStat.Recent.Count > 0 &&
                               (date - jockeyStat.Recent.Peek().date).TotalDays > TrainerJockeyRecentDays)
                        {
                            jockeyStat.Recent.Dequeue();
                        }
                        jockeyStat.Starts++;
                        if (won) jockeyStat.Wins++;
                        jockeyStat.Recent.Enqueue((date, won));
                        while (jockeyStat.Recent.Count > TrainerJockeyRecentStarts)
                        {
                            jockeyStat.Recent.Dequeue();
                        }
                        _jockeyStats[jockeyId.Value] = jockeyStat;
                    }

                    if (trainerId.HasValue && jockeyId.HasValue)
                    {
                        var pairKey = (trainerId.Value, jockeyId.Value);
                        _trainerJockeyStats.TryGetValue(pairKey, out var pairStats);
                        pairStats.starts++;
                        if (won) pairStats.wins++;
                        _trainerJockeyStats[pairKey] = pairStats;

                        var pairSurfaceKey = (trainerId.Value, jockeyId.Value, surface);
                        _trainerJockeySurfaceStats.TryGetValue(pairSurfaceKey, out var pairSurfaceStats);
                        pairSurfaceStats.starts++;
                        if (won) pairSurfaceStats.wins++;
                        _trainerJockeySurfaceStats[pairSurfaceKey] = pairSurfaceStats;
                    }
                }

                if (courseGoingResponseEnabled && updates.Count > 0)
                {
                    var race = updates[0];
                    if (race.CourseId > 0 &&
                        !string.IsNullOrEmpty(race.Surface) &&
                        race.OfficialGoingIndex.HasValue &&
                        race.WeatherGoingIndex.HasValue &&
                        float.IsFinite(race.WeatherGoingIndex.Value))
                    {
                        var goingKey = (race.CourseId, race.Surface);
                        if (!_courseGoingStats.TryGetValue(goingKey, out var goingStats))
                        {
                            goingStats = new CourseGoingStats();
                            _courseGoingStats[goingKey] = goingStats;
                        }
                        goingStats.Add(
                            race.WeatherGoingIndex.Value,
                            race.OfficialGoingIndex.Value);
                    }
                }

                if (collateralFormEnabled && updates.Count > 1)
                {
                    // Register one next-run link for every ordered pair of
                    // rivals in this race. The link is held against the rival
                    // and consumed only when that rival next runs.
                    foreach (var target in updates)
                    {
                        var targetAccumulator = raceCollateralAccumulators![target.HorseId];
                        foreach (var opponent in updates)
                        {
                            if (opponent.HorseId == target.HorseId)
                            {
                                continue;
                            }

                            if (!_pendingCollateralUpdates.TryGetValue(
                                    opponent.HorseId,
                                    out var links))
                            {
                                links = new List<PendingCollateralUpdate>();
                                _pendingCollateralUpdates[opponent.HorseId] = links;
                            }

                            links.Add(new PendingCollateralUpdate(
                                targetAccumulator,
                                opponent.Rating));
                        }
                    }
                }

                if (deepFormEnabled)
                {
                    for (int i = 0; i < updates.Count; i++)
                    {
                        var left = updates[i];
                        for (int j = i + 1; j < updates.Count; j++)
                        {
                            var right = updates[j];
                            UpdateHeadToHead(left.HorseId, right.HorseId, left.Won, left.NormFinish);
                            UpdateHeadToHead(right.HorseId, left.HorseId, right.Won, right.NormFinish);
                        }
                    }
                }
            }

            private static bool TryGetTimeOfDay(Dictionary<string, object?> row, out TimeSpan timeOfDay)
            {
                // Only the scheduled off time is known before the race. ActualOff
                // is a post-off timestamp and must not feed pre-race features.
                if (TryReadTimeValue(row, "ScheduledOff", out timeOfDay))
                {
                    return true;
                }

                timeOfDay = default;
                return false;
            }

            public static bool TryReadTimeValue(Dictionary<string, object?> row, string key, out TimeSpan time)
            {
                if (!row.TryGetValue(key, out var value) || value is null)
                {
                    time = default;
                    return false;
                }

                switch (value)
                {
                    case TimeSpan ts:
                        time = ts;
                        return true;
                    case DateTime dt:
                        time = dt.TimeOfDay;
                        return true;
                    case DateTimeOffset dto:
                        time = dto.TimeOfDay;
                        return true;
                    case string s when TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out var parsed):
                        time = parsed;
                        return true;
                    default:
                        time = default;
                        return false;
                }
            }
            private static string DistanceBucket(int yards)
                => yards < 1760 ? "Sprint" : yards < 2640 ? "Middle" : "Long";
            private static string NormalizeHorseNameForLookup(string horseName)
            {
                if (string.IsNullOrWhiteSpace(horseName))
                {
                    return string.Empty;
                }

                var trimmed = horseName.Trim();
                var withoutBracketed = HorseNameBracketTextRegex.Replace(trimmed, " ");
                var collapsed = HorseNameWhitespaceRegex.Replace(withoutBracketed, " ").Trim();

                return string.IsNullOrEmpty(collapsed) ? trimmed : collapsed;
            }
            private int ResolveHorseId(SqlConnection conn, string horseName)
            {
                const string sql = "SELECT TOP (1) HorseId FROM Horse WHERE Name = @Name ORDER BY HorseId";
                var normalizedName = NormalizeHorseNameForLookup(horseName);
                var existing = conn.QuerySingleOrDefault<int?>(sql, new { Name = normalizedName });
                if (existing.HasValue)
                {
                    return existing.Value;
                }

                var syntheticSeed = string.IsNullOrWhiteSpace(normalizedName) ? horseName : normalizedName;
                return GenerateSyntheticId("horse:" + syntheticSeed);
            }

            private RaceStats ComputeRaceStats(List<Dictionary<string, object?>> rows)
            {
                int cnt = rows.Count;
                var drawValues = rows.Where(r => r["Draw"] != null).Select(r => Convert.ToSingle(r["Draw"])).ToList();
                float avgDraw = drawValues.Count > 0 ? drawValues.Average() : 0f;
                var weightValues = rows.Where(r => r["WeightLbs"] != null).Select(r => Convert.ToSingle(r["WeightLbs"])).ToList();
                float avgWeight = weightValues.Count > 0 ? weightValues.Average() : 0f;
                float minWeight = weightValues.Count > 0 ? weightValues.Min() : 0f;
                float maxWeight = weightValues.Count > 0 ? weightValues.Max() : 0f;
                var saddleclothValues = rows.Where(r => r.TryGetValue("SaddleclothNumber", out var scObj) && scObj != null).Select(r => Convert.ToSingle(r["SaddleclothNumber"])).ToList();
                float avgSaddlecloth = saddleclothValues.Count > 0 ? saddleclothValues.Average() : 0f;
                float minSaddlecloth = saddleclothValues.Count > 0 ? saddleclothValues.Min() : 0f;
                float maxSaddlecloth = saddleclothValues.Count > 0 ? saddleclothValues.Max() : 0f;
                float avgAge = rows.Where(r => r["Age"] != null).Select(r => Convert.ToSingle(r["Age"])).DefaultIfEmpty(0f).Average();
                var ratingValues = rows.Where(r => r.TryGetValue("OfficialRating", out var orObj) && orObj != null).Select(r => Convert.ToSingle(r["OfficialRating"])).ToList();
                float avgRating = ratingValues.DefaultIfEmpty(0f).Average();
                float stdRating = 0f;
                if (ratingValues.Count > 0)
                {
                    float variance = ratingValues.Select(r => (r - avgRating) * (r - avgRating)).Average();
                    stdRating = (float)Math.Sqrt(variance);
                }
                // Field strength: the average official rating measures the
                // class of the race, while the top three capture how much
                // quality is concentrated at the head of the field.
                float minRating = ratingValues.Count > 0 ? ratingValues.Min() : 0f;
                float maxRating = ratingValues.Count > 0 ? ratingValues.Max() : 0f;
                float top3RatingMean = ratingValues.Count > 0
                    ? ratingValues.OrderByDescending(r => r).Take(3).Average()
                    : 0f;
                float purse = rows.Select(r => r.TryGetValue("Purse", out var pObj) && pObj != null ? Convert.ToSingle(pObj) : 0f).FirstOrDefault();
                float avgSaddle = saddleclothValues.Count > 0 ? saddleclothValues.Average() : 0f;
                float minSaddle = saddleclothValues.Count > 0 ? saddleclothValues.Min() : 0f;
                float maxSaddle = saddleclothValues.Count > 0 ? saddleclothValues.Max() : 0f;

                return new RaceStats(
                    cnt,
                    avgDraw,
                    avgWeight,
                    minWeight,
                    maxWeight,
                    avgAge,
                    avgRating,
                    stdRating,
                    minRating,
                    maxRating,
                    top3RatingMean,
                    ratingValues.Count,
                    purse,
                    saddleclothValues.Count > 0,
                    avgSaddle,
                    minSaddle,
                    maxSaddle,
                    weightValues.Count > 0);
            }

            private readonly record struct RaceStats(
                       int RunnerCount,
                       float AvgDraw,
                       float AvgWeight,
                       float MinWeight,
                       float MaxWeight,
                       float AvgAge,
                       float AvgRating,
                       float StdRating,
                       float MinRating,
                       float MaxRating,
                       float Top3RatingMean,
                       int KnownRatingCount,
                       float TotalPurse,
                       bool HasSaddleclothStats,
                       float AvgSaddlecloth,
                       float MinSaddlecloth,
                       float MaxSaddlecloth,
                       bool HasWeightStats);
        }
    }
}

