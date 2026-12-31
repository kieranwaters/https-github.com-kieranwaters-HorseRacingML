using Dapper;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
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
    public partial class HyperparameterTrainer
    {
        private static readonly DateTime BaseDate = new DateTime(2005, 1, 1);
        private const int PastRaceCount = 5;
        // Maximum history to keep per horse; must cover largest window
        private const int HistoryLength = 120;
        // Windows (in races) for which performance metrics will be generated
        private static readonly int[] PerformanceWindows =
            { 1, 3, 5, 10, 15, 20, 25, 30, 50, 100 };
        private const int TrainerJockeyRecentStarts = 50;
        private const int TrainerJockeyRecentDays = 180;
        private const float TypicalRestDays = 30f;
        private const float MsPerLength = 200f;
        private const float YardsPerFurlong = 220f;
        private static readonly int[] PaceWindows = { 1, 3, 5, 10 };
        private const int PacePriorStarts = 3;
        private const float FrontRunPrior = 0.10f;
        private const float ProminentPrior = 0.25f;
        private const float ChasedPrior = 0.16f;
        private const float MidfieldPrior = 0.16f;
        private const float HeldUpPrior = 0.12f;
        private const float RearPrior = 0.16f;
        private const float KeenPrior = 0.06f;
        private const float SlowStartPrior = 0.05f;
        private const float TroublePriorRate = 0.05f;
        private const float JumpErrorPriorRate = 0.03f;
        private const float HardLuckPriorRate = 0.02f;
        private const int TroublePriorStarts = 3;
        private static readonly int[] TroubleWindows = { 5, 10 };
        private const float FrontRunnerThreshold = 0.40f;
        private const float ProminentRunnerThreshold = 0.50f;
        // Normalised finish position runs from 0 (last) to 1 (winner), so 0.5
        // is the neutral "no information" value. Encoding missing history as 0
        // made a debutant look like a horse that had finished last every time.
        private const float NeutralNormPosition = 0.5f;
        private static readonly HashSet<string> LiveIdentifierKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "HorseName",
            "HorseId",
            "TrainerName",
            "TrainerId",
            "JockeyName",
            "JockeyId",
            "SaddleclothNumber",
            "Draw",
            "SelectionId"
        };
        private static readonly Regex HorseNameBracketTextRegex =
            new Regex("\\s*\\([^\\)]*\\)|\\s*\\[[^\\]]*\\]", RegexOptions.Compiled);
        private static readonly Regex HorseNameWhitespaceRegex = new Regex("\\s+", RegexOptions.Compiled);

        private class RollingStat
        {
            public int Starts;
            public int Wins;
            public Queue<(DateTime date, bool win)> Recent = new();
        }

        /// <summary>
        /// Tracks the strength of one horse's past race: the opposing field
        /// rating at the time, plus the next-start results of each rival as
        /// they occur. Rival updates are pushed by pending links after the
        /// rival's next race, so no future information is visible before then.
        /// </summary>
        private sealed class CollateralAccumulator
        {
            public int OpponentsCount;
            public float FieldRatingMean;
            public int NextStartsKnown;
            public int NextWins;
            public int NextPlaced;
            public double SumNextNorm;
            public int NextRatingKnown;
            public double SumNextRatingDelta;

            public void RecordOpponentNextRun(
                short? finish,
                float normFinish,
                float? nextRating,
                float? ratingAtRace)
            {
                NextStartsKnown++;
                if (finish.HasValue)
                {
                    if (finish.Value == 1)
                    {
                        NextWins++;
                    }
                    if (finish.Value >= 1 && finish.Value <= 3)
                    {
                        NextPlaced++;
                    }
                    SumNextNorm += normFinish;
                }

                if (nextRating.HasValue && ratingAtRace.HasValue)
                {
                    NextRatingKnown++;
                    SumNextRatingDelta += nextRating.Value - ratingAtRace.Value;
                }
            }
        }

        /// <summary>
        /// Prior observations of official going versus weather-implied going
        /// for one course/surface. Settlement is committed after each race and
        /// read by later races only.
        /// </summary>
        private sealed class CourseGoingStats
        {
            public int Count;
            public double SumX;
            public double SumY;
            public double SumXX;
            public double SumXY;
            public double SumResidual;
            public double SumResidualSq;
            public float LastResidual;
            public readonly Queue<float> RecentResiduals = new();

            public void Add(float weatherGoing, float officialGoing)
            {
                float residual = officialGoing - weatherGoing;
                Count++;
                SumX += weatherGoing;
                SumY += officialGoing;
                SumXX += (double)weatherGoing * weatherGoing;
                SumXY += (double)weatherGoing * officialGoing;
                SumResidual += residual;
                SumResidualSq += (double)residual * residual;
                LastResidual = residual;
                RecentResiduals.Enqueue(residual);
                while (RecentResiduals.Count > 3)
                {
                    RecentResiduals.Dequeue();
                }
            }
        }

        private sealed class JockeyStyleTracker
        {
            public int Starts;
            public int PositionStarts;
            public int FrontRuns;
            public int ProminentRuns;
            public int HeldUpRuns;
            public int KeenRuns;
            public int SlowStartRuns;
            public double SumPaceScore;
            public readonly Queue<(bool front, bool prominent, bool heldUp, float paceScore, bool hasPosition)> Recent = new();

            public void Add(RunStyleInfo style)
            {
                Starts++;
                bool hasPosition = style.HasPosition;
                bool front = style.Position == EarlyPosition.Led;
                bool prominent = front || style.Position == EarlyPosition.Pressed;
                if (hasPosition)
                {
                    PositionStarts++;
                    SumPaceScore += style.PaceScore;
                    if (front) FrontRuns++;
                    if (prominent) ProminentRuns++;
                }
                if (style.HeldUp) HeldUpRuns++;
                if (style.Keen) KeenRuns++;
                if (style.SlowStart) SlowStartRuns++;
                Recent.Enqueue((
                    front,
                    prominent,
                    style.HeldUp,
                    hasPosition ? style.PaceScore : 0.5f,
                    hasPosition));
                while (Recent.Count > 50)
                {
                    Recent.Dequeue();
                }
            }
        }

        private sealed class TrainerIntentStats
        {
            public int Layoff60Starts;
            public int Layoff60Wins;
            public int Layoff60Placed;
            public double Layoff60SumNorm;
            public int FirstHeadgearStarts;
            public int FirstHeadgearWins;
            public int FirstHeadgearPlaced;
            public double FirstHeadgearSumNorm;

            public void Add(bool firstHeadgear, bool layoff60, bool won, bool placed, float norm)
            {
                if (layoff60)
                {
                    Layoff60Starts++;
                    if (won) Layoff60Wins++;
                    if (placed) Layoff60Placed++;
                    Layoff60SumNorm += norm;
                }
                if (firstHeadgear)
                {
                    FirstHeadgearStarts++;
                    if (won) FirstHeadgearWins++;
                    if (placed) FirstHeadgearPlaced++;
                    FirstHeadgearSumNorm += norm;
                }
            }
        }

        private readonly record struct HistoryEntry(
            DateTime Date,
            float NormFinish,
            short? Finish,
            string Going,
            string Surface,
            int CourseId,
            string Bucket,
            int RaceClass,
            float? Speed,
            float? SpeedDiff,
            float BeatenLengths,
            bool BeatenLengthsKnown,
            int Age,
            bool Won,
            float? Rating,
            float? Weight,
            RunStyleInfo RunStyle,
            bool Completed,
            int JockeyId,
            int TrainerId,
            int DistanceYards,
            string Headgear,
            string Medication,
            bool HasSectional,
            float SectionalFinishSpeedPct,
            float SectionalLast3FPercentile,
            float SectionalLast3FSeconds,
            float SectionalEarlyPositionNorm,
            float SectionalClosingPositionNorm,
            float SectionalPaceStyle,
            float? PerformanceRating,
            CollateralAccumulator? Collateral);

        // FeatureEngineeringState lives in HyperparameterTrainer.FeatureEngineeringState.cs

        private static bool HasPreOffMarketPrice(Dictionary<string, object?> row)
        {
            return row.TryGetValue("MarketProbMissing", out var missing) &&
                   missing is bool isMissing &&
                   !isMissing;
        }

        private static bool HasPricedWinner(List<Dictionary<string, object?>> rows)
        {
            foreach (var row in rows)
            {
                if (row.TryGetValue("FinishPos", out var value) &&
                    value is not null &&
                    PreparedDataset.TryConvertToInt32(value, out var finishPosition) &&
                    finishPosition == 1)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasUsableResult(List<Dictionary<string, object?>> rows)
        {
            if (rows is null || rows.Count == 0)
            {
                return false;
            }

            foreach (var row in rows)
            {
                if (row.TryGetValue("FinishPos", out var value) &&
                    value != null &&
                    PreparedDataset.TryConvertToInt32(value, out var finishPosition) &&
                    finishPosition > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static float? ParseDistanceBeaten(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;
            text = text.Trim().ToLowerInvariant();
            var map = new Dictionary<string, float>
            {
                {"nse", 0.05f},
                {"nose", 0.05f},
                {"shd", 0.1f},
                {"sht-hd", 0.1f},
                {"hd", 0.2f},
                {"snk", 0.25f},
                {"nk", 0.3f},
                {"dist", 30f}
            };
            if (map.TryGetValue(text, out var val))
                return val;
            text = text.Replace("¼", ".25").Replace("½", ".5").Replace("¾", ".75");
            double total = 0;
            foreach (var part in text.Split(new[] { ' ', '+' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (double.TryParse(part, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var num))
                {
                    total += num;
                }
                else if (part.Contains('/'))
                {
                    var frac = part.Split('/');
                    if (frac.Length == 2 &&
                        double.TryParse(frac[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) &&
                        double.TryParse(frac[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var d) &&
                        d != 0)
                    {
                        total += n / d;
                    }
                }
            }
            return total > 0 ? (float)total : (float?)null;
        }

        private static float ParseMarketPrice(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return 0f;
            }

            var trimmed = text.Trim()
                .Replace("JF", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("CF", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Trim();

            if (trimmed.Equals("EVS", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Equals("EVENS", StringComparison.OrdinalIgnoreCase))
            {
                return 2f;
            }

            if (float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var decimalPrice) &&
                decimalPrice > 1f)
            {
                return decimalPrice;
            }

            var match = Regex.Match(trimmed, @"(\d+)\s*/\s*(\d+)");
            if (match.Success &&
                int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numerator) &&
                int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var denominator) &&
                denominator > 0)
            {
                return 1f + (float)numerator / denominator;
            }

            return 0f;
        }

        private float SmoothedWinRate(int wins, int starts)
            => (wins + _winRateAlpha) / (starts + _winRateBeta);

        private static float Logit(float probability)
        {
            probability = Math.Clamp(probability, 1e-6f, 1f - 1e-6f);
            return MathF.Log(probability / (1f - probability));
        }

        internal const float NeutralPerformanceRating = 0.5f;

        /// <summary>
        /// Builds a 0..1 trip/context-adjusted performance figure for one
        /// completed run. The score starts from the field-normalised finish
        /// position and adjusts for beaten margin (distance-normalised),
        /// closing sectional speed/position, trouble and pace shape, class,
        /// extreme going, weight carried versus the field and draw bias.
        /// Non-finishers return null so falls/unseated runs do not masquerade
        /// as catastrophic performances; their non-finish rate remains covered
        /// by the existing FormContext/Trouble blocks.
        /// </summary>
        internal static float? ComputeTripAdjustedPerformanceRating(
            short? finish,
            int runnerCount,
            float normFinish,
            float beatenLengths,
            bool beatenLengthsKnown,
            float distanceYards,
            bool hasSectional,
            float sectionalLast3FPercentile,
            float sectionalFinishSpeedPct,
            float sectionalClosingPositionNorm,
            bool troubleInRunning,
            bool jumpError,
            bool slowStart,
            bool keen,
            EarlyPosition earlyPosition,
            bool heldUp,
            bool contestedRacePace,
            int? goingOrdinal,
            int classVal,
            bool weightMissing,
            float weightDiffFromMean,
            bool drawMissing,
            float drawBias)
        {
            if (!finish.HasValue || finish.Value <= 0 || runnerCount < 2)
            {
                return null;
            }

            float rating = normFinish;

            if (beatenLengthsKnown && finish.Value > 1 && beatenLengths > 0f)
            {
                float furlongs = Math.Max(1f, distanceYards / YardsPerFurlong);
                float lengthsPerFurlong = beatenLengths / furlongs;
                rating -= Math.Min(0.15f, lengthsPerFurlong * 0.04f);
            }

            if (hasSectional)
            {
                rating += (Math.Clamp(sectionalLast3FPercentile, 0f, 1f) - 0.5f) * 0.12f;
                if (sectionalFinishSpeedPct > 0f)
                {
                    rating += Math.Clamp((sectionalFinishSpeedPct - 100f) / 20f, -1f, 1f) * 0.03f;
                }
                rating += (Math.Clamp(sectionalClosingPositionNorm, 0f, 1f) - 0.5f) * 0.04f;
            }

            if (troubleInRunning)
            {
                rating += finish.Value > 1 && finish.Value <= 3 ? 0.06f : 0.03f;
            }
            if (jumpError)
            {
                rating += 0.025f;
            }
            if (slowStart && finish.Value <= 3)
            {
                rating += 0.015f;
            }
            if (keen)
            {
                rating -= 0.015f;
            }

            bool frontStyle = earlyPosition == EarlyPosition.Led ||
                              earlyPosition == EarlyPosition.Pressed;
            bool heldUpOrRear = heldUp || earlyPosition == EarlyPosition.Rear;
            if (finish.Value <= 3)
            {
                if (frontStyle && contestedRacePace)
                {
                    rating += 0.025f;
                }
                if (heldUpOrRear && !contestedRacePace)
                {
                    rating += 0.015f;
                }
            }
            else if (frontStyle && contestedRacePace && finish.Value > runnerCount / 2f)
            {
                rating -= 0.015f;
            }

            if (goingOrdinal.HasValue)
            {
                rating -= Math.Min(0.024f, Math.Abs(goingOrdinal.Value - 2f) * 0.008f);
            }

            if (classVal > 0)
            {
                rating += Math.Clamp((3f - classVal) * 0.015f, -0.045f, 0.045f);
            }

            if (!weightMissing)
            {
                rating += Math.Clamp(weightDiffFromMean / 10f, -1.2f, 1.2f) * 0.02f;
            }

            if (!drawMissing)
            {
                rating += Math.Clamp(-drawBias * 0.25f, -0.03f, 0.03f);
            }

            return Math.Clamp(rating, 0f, 1f);
        }


        private static object? NormalizeDbValue(object? value)
        {
            return value == null || value is DBNull ? null : value;
        }

        private const string RaceWeatherSelect = @"rw.RainPrev1dMm,
                                   rw.RainPrev3dMm,
                                   rw.RainPrev7dMm,
                                   rw.RainPrev14dMm,
                                   rw.RainRaceDayMm,
                                   rw.WeatherTempMaxC,
                                   rw.WeatherTempMinC,
                                   rw.WeatherWindMaxKph,
                                   rw.WeatherWindDirectionDegrees,
                                   rw.WeatherHumidity,
                                   rw.WeatherDewPointC,
                                   rw.WeatherRainHoursPrev1,
                                   rw.WeatherFrostDaysPrev7,
                                   rw.WeatherSoilMoisture0To7,
                                   rw.WeatherSoilMoisture0To28,
                                   rw.WeatherRainAnomaly14dMm,
                                   rw.WeatherSoilMoistureAnomaly,
                                   rw.WeatherEt0Prev7dMm,
                                   rw.DaysSinceLastMeeting,
                                   rw.LastGoingAtCourse,
                                   rw.WeatherGoingIndex,
                                   rw.WeatherSoftRisk";

        private static string BuildRaceWeatherSelect(SqlConnection conn)
        {
            if (!TableExists(conn, "dbo.RaceWeather"))
            {
                return RaceWeatherNullSelect;
            }

            var columns = PreparedDataset.LoadColumnNames(conn, "RaceWeather");
            string Col(string name, string sqlType) => columns.Contains(name)
                ? $"rw.{name}"
                : $"CAST(NULL AS {sqlType}) AS {name}";

            return $@"rw.RainPrev1dMm,
                                   rw.RainPrev3dMm,
                                   rw.RainPrev7dMm,
                                   rw.RainPrev14dMm,
                                   rw.RainRaceDayMm,
                                   rw.WeatherTempMaxC,
                                   rw.WeatherTempMinC,
                                   rw.WeatherWindMaxKph,
                                   {Col("WeatherWindDirectionDegrees", "FLOAT")},
                                   {Col("WeatherHumidity", "FLOAT")},
                                   {Col("WeatherDewPointC", "FLOAT")},
                                   {Col("WeatherRainHoursPrev1", "FLOAT")},
                                   {Col("WeatherFrostDaysPrev7", "INT")},
                                   {Col("WeatherSoilMoisture0To7", "FLOAT")},
                                   {Col("WeatherSoilMoisture0To28", "FLOAT")},
                                   {Col("WeatherRainAnomaly14dMm", "FLOAT")},
                                   {Col("WeatherSoilMoistureAnomaly", "FLOAT")},
                                   rw.WeatherEt0Prev7dMm,
                                   rw.DaysSinceLastMeeting,
                                   rw.LastGoingAtCourse,
                                   rw.WeatherGoingIndex,
                                   rw.WeatherSoftRisk";
        }

        private const string RaceWeatherNullSelect = @"CAST(NULL AS FLOAT) AS RainPrev1dMm,
                                   CAST(NULL AS FLOAT) AS RainPrev3dMm,
                                   CAST(NULL AS FLOAT) AS RainPrev7dMm,
                                   CAST(NULL AS FLOAT) AS RainPrev14dMm,
                                   CAST(NULL AS FLOAT) AS RainRaceDayMm,
                                   CAST(NULL AS FLOAT) AS WeatherTempMaxC,
                                   CAST(NULL AS FLOAT) AS WeatherTempMinC,
                                   CAST(NULL AS FLOAT) AS WeatherWindMaxKph,
                                   CAST(NULL AS FLOAT) AS WeatherWindDirectionDegrees,
                                   CAST(NULL AS FLOAT) AS WeatherHumidity,
                                   CAST(NULL AS FLOAT) AS WeatherDewPointC,
                                   CAST(NULL AS FLOAT) AS WeatherRainHoursPrev1,
                                   CAST(NULL AS INT) AS WeatherFrostDaysPrev7,
                                   CAST(NULL AS FLOAT) AS WeatherSoilMoisture0To7,
                                   CAST(NULL AS FLOAT) AS WeatherSoilMoisture0To28,
                                   CAST(NULL AS FLOAT) AS WeatherRainAnomaly14dMm,
                                   CAST(NULL AS FLOAT) AS WeatherSoilMoistureAnomaly,
                                   CAST(NULL AS FLOAT) AS WeatherEt0Prev7dMm,
                                   CAST(NULL AS INT) AS DaysSinceLastMeeting,
                                   CAST(NULL AS NVARCHAR(30)) AS LastGoingAtCourse,
                                   CAST(NULL AS FLOAT) AS WeatherGoingIndex,
                                   CAST(NULL AS FLOAT) AS WeatherSoftRisk";

        private const string RacecardNullSelect = @"CAST(NULL AS BIGINT) AS RacecardSnapshotId,
                                   CAST(NULL AS FLOAT) AS RacecardGoingStick,
                                   CAST(NULL AS NVARCHAR(512)) AS RacecardTrackConditionText,
                                   CAST(NULL AS INT) AS RacecardDistanceChangeYards,
                                   CAST(NULL AS BIGINT) AS RacecardRunnerSnapshotId,
                                   CAST(NULL AS SMALLINT) AS RacecardWeightLbs,
                                   CAST(NULL AS SMALLINT) AS RacecardOfficialRating,
                                   CAST(NULL AS TINYINT) AS RacecardDraw,
                                   CAST(NULL AS TINYINT) AS RacecardAge,
                                   CAST(NULL AS SMALLINT) AS RacecardTrainerId,
                                   CAST(NULL AS SMALLINT) AS RacecardJockeyId,
                                   CAST(NULL AS NVARCHAR(256)) AS RacecardTrainerName,
                                   CAST(NULL AS NVARCHAR(256)) AS RacecardJockeyName,
                                   CAST(NULL AS TINYINT) AS RacecardJockeyClaimLbs,
                                   CAST(NULL AS SMALLINT) AS RacecardPenaltyLbs,
                                   CAST(NULL AS BIT) AS RacecardWindSurgeryFirstRun,
                                   CAST(NULL AS NVARCHAR(128)) AS RacecardHeadgearDescription,
                                   CAST(NULL AS NVARCHAR(16)) AS RacecardHeadgearCode,
                                   CAST(NULL AS BIT) AS RacecardIsNonRunner,
                                   CAST(NULL AS INT) AS RacecardSnapshotRunnerCount,
                                   CAST(NULL AS INT) AS RacecardNonRunnerCount";

        private static string BuildRacecardSelect(SqlConnection conn)
        {
            if (!TableExists(conn, "dbo.RacecardSnapshot"))
            {
                return RacecardNullSelect;
            }

            return @"rc.RacecardSnapshotId AS RacecardSnapshotId,
                                   rc.TrackGoingStick AS RacecardGoingStick,
                                   rc.TrackConditionText AS RacecardTrackConditionText,
                                   rc.DistanceChangeYards AS RacecardDistanceChangeYards,
                                   br.RunnerSnapshotId AS RacecardRunnerSnapshotId,
                                   br.WeightLbs AS RacecardWeightLbs,
                                   br.OfficialRating AS RacecardOfficialRating,
                                   br.Draw AS RacecardDraw,
                                   br.Age AS RacecardAge,
                                   br.TrainerId AS RacecardTrainerId,
                                   br.JockeyId AS RacecardJockeyId,
                                   br.TrainerName AS RacecardTrainerName,
                                   br.JockeyName AS RacecardJockeyName,
                                   br.JockeyClaimLbs AS RacecardJockeyClaimLbs,
                                   br.PenaltyLbs AS RacecardPenaltyLbs,
                                   br.WindSurgeryFirstRun AS RacecardWindSurgeryFirstRun,
                                   br.HeadgearDescription AS RacecardHeadgearDescription,
                                   br.HeadgearCode AS RacecardHeadgearCode,
                                   br.IsNonRunner AS RacecardIsNonRunner,
                                   brc.ActiveRunnerCount AS RacecardSnapshotRunnerCount,
                                   (SELECT COUNT(*)
                                    FROM dbo.NonRunnerEvent ne
                                    WHERE ne.Source = N'BHA'
                                      AND ne.FixtureYear = rc.FixtureYear
                                      AND ne.FixtureId = rc.FixtureId
                                      AND ne.SourceRaceId = rc.SourceRaceId
                                      AND ne.DivisionSequence = rc.DivisionSequence
                                      AND rc.CapturedUtc IS NOT NULL
                                      AND ne.FirstObservedUtc <= rc.CapturedUtc) AS RacecardNonRunnerCount";
        }

        private static string BuildRacecardJoins(SqlConnection conn)
        {
            if (!TableExists(conn, "dbo.RacecardSnapshot"))
            {
                return string.Empty;
            }

            // Keep the linked RaceId lookup and the date/time fallback in
            // separate OUTER APPLYs. A single OR predicate over both paths
            // prevented SQL Server from seeking IX_RacecardSnapshot_RaceId and
            // turned this lookup into a per-runner scan of the snapshot table
            // (tens of minutes on a full-history live-state replay).
            return @"OUTER APPLY (
                SELECT TOP 1 rc0.*
                FROM dbo.RacecardSnapshot rc0
                WHERE rc0.RaceId = r.RaceId
                  AND rc0.RaceTime IS NOT NULL
                  AND rc0.CapturedUtc < CAST(
                        CAST(
                            CAST(rc0.FixtureDate AS DATETIME) + CAST(rc0.RaceTime AS DATETIME)
                            AS DATETIME2(0))
                        AT TIME ZONE 'GMT Standard Time' AT TIME ZONE 'UTC'
                        AS DATETIME2(0))
                ORDER BY rc0.CapturedUtc DESC, rc0.RacecardSnapshotId DESC
            ) rcId
            OUTER APPLY (
                SELECT TOP 1 rc0.*
                FROM dbo.RacecardSnapshot rc0
                WHERE rcId.RacecardSnapshotId IS NULL
                  AND rc0.RaceId IS NULL
                  AND rc0.RaceTime IS NOT NULL
                  AND rc0.FixtureDate = r.RaceDate
                  AND r.ScheduledOff IS NOT NULL
                  AND ABS(DATEDIFF(minute,
                        CAST(CAST(rc0.RaceTime AS DATETIME) AS DATETIME2(0)),
                        CAST(CAST(r.ScheduledOff AS DATETIME) AS DATETIME2(0)))) <= 5
                  AND (rc0.CourseId = r.CourseId OR rc0.CourseName = c.Name)
                  AND rc0.CapturedUtc < CAST(
                        CAST(
                            CAST(rc0.FixtureDate AS DATETIME) + CAST(rc0.RaceTime AS DATETIME)
                            AS DATETIME2(0))
                        AT TIME ZONE 'GMT Standard Time' AT TIME ZONE 'UTC'
                        AS DATETIME2(0))
                ORDER BY rc0.CapturedUtc DESC, rc0.RacecardSnapshotId DESC
            ) rcFallback
            CROSS APPLY (
                SELECT
                    COALESCE(rcId.RacecardSnapshotId, rcFallback.RacecardSnapshotId) AS RacecardSnapshotId,
                    COALESCE(rcId.TrackGoingStick, rcFallback.TrackGoingStick) AS TrackGoingStick,
                    COALESCE(rcId.TrackConditionText, rcFallback.TrackConditionText) AS TrackConditionText,
                    COALESCE(rcId.DistanceChangeYards, rcFallback.DistanceChangeYards) AS DistanceChangeYards,
                    COALESCE(rcId.FixtureYear, rcFallback.FixtureYear) AS FixtureYear,
                    COALESCE(rcId.FixtureId, rcFallback.FixtureId) AS FixtureId,
                    COALESCE(rcId.SourceRaceId, rcFallback.SourceRaceId) AS SourceRaceId,
                    COALESCE(rcId.DivisionSequence, rcFallback.DivisionSequence) AS DivisionSequence,
                    COALESCE(rcId.CapturedUtc, rcFallback.CapturedUtc) AS CapturedUtc
            ) rc
            OUTER APPLY (
                SELECT TOP 1 br0.*
                FROM dbo.RacecardRunnerSnapshot br0
                WHERE br0.RacecardSnapshotId = rc.RacecardSnapshotId
                  AND br0.HorseId = rr.HorseId
            ) br
            OUTER APPLY (
                SELECT SUM(CASE WHEN brc0.IsNonRunner = 0 THEN 1 ELSE 0 END) AS ActiveRunnerCount
                FROM dbo.RacecardRunnerSnapshot brc0
                WHERE brc0.RacecardSnapshotId = rc.RacecardSnapshotId
            ) brc";
        }

        private sealed class OverseasFormDbRow
        {
            public int HorseId { get; set; }
            public DateTime RaceDate { get; set; }
            public string? Country { get; set; }
            public string? CourseName { get; set; }
            public string? RaceType { get; set; }
            public string? Surface { get; set; }
            public string? Going { get; set; }
            public int? DistanceYards { get; set; }
            public int? FinishPos { get; set; }
            public int? RunnerCount { get; set; }
            public string? OutcomeCode { get; set; }
        }

        /// <summary>
        /// Loads imported overseas past-performance history once per feature
        /// pass. These records are never races in the training set: they only
        /// provide strictly earlier context for UK/Irish runners.
        /// </summary>
        private static Dictionary<int, List<OverseasFormEntry>> LoadOverseasFormHistory(SqlConnection connection)
        {
            var result = new Dictionary<int, List<OverseasFormEntry>>();
            if (!TableExists(connection, "dbo.OverseasRunnerResult"))
            {
                return result;
            }

            const string sql = @"
SELECT HorseId, RaceDate, Country, CourseName, RaceType, Surface, Going,
       DistanceYards, FinishPos, RunnerCount, OutcomeCode
FROM dbo.OverseasRunnerResult
ORDER BY HorseId, RaceDate, OverseasRunnerResultId";

            foreach (var row in connection.Query<OverseasFormDbRow>(sql, commandTimeout: 6000))
            {
                if (!RacingJurisdiction.IsOverseas(row.Country))
                {
                    continue;
                }

                var entry = new OverseasFormEntry
                {
                    RaceDate = row.RaceDate.Date,
                    Country = RacingJurisdiction.NormalizeCountry(row.Country),
                    CourseName = row.CourseName,
                    RaceType = row.RaceType,
                    Surface = string.IsNullOrWhiteSpace(row.Surface)
                        ? null
                        : FeatureText.NormalizeSurface(row.Surface),
                    Going = string.IsNullOrWhiteSpace(row.Going)
                        ? null
                        : FeatureText.NormalizeGoing(row.Going),
                    DistanceYards = row.DistanceYards,
                    FinishPos = row.FinishPos,
                    RunnerCount = row.RunnerCount,
                    OutcomeCode = row.OutcomeCode
                };
                if (entry.IsNonRunner)
                {
                    continue;
                }

                if (!result.TryGetValue(row.HorseId, out var history))
                {
                    history = new List<OverseasFormEntry>();
                    result[row.HorseId] = history;
                }

                history.Add(entry);
            }

            return result;
        }

        private static bool TableExists(SqlConnection connection, string qualifiedName)
        {
            return connection.ExecuteScalar<int>(
                "SELECT CASE WHEN OBJECT_ID(@Name, N'U') IS NULL THEN 0 ELSE 1 END;",
                new { Name = qualifiedName }) == 1;
        }

        private static void ApplyWeatherFeatures(
            Dictionary<string, object?> row,
            RaceWeatherFeatures? features)
        {
            row["RainPrev1dMm"] = features?.RainPrev1dMm;
            row["RainPrev3dMm"] = features?.RainPrev3dMm;
            row["RainPrev7dMm"] = features?.RainPrev7dMm;
            row["RainPrev14dMm"] = features?.RainPrev14dMm;
            row["RainRaceDayMm"] = features?.RainRaceDayMm;
            row["WeatherTempMaxC"] = features?.WeatherTempMaxC;
            row["WeatherTempMinC"] = features?.WeatherTempMinC;
            row["WeatherWindMaxKph"] = features?.WeatherWindMaxKph;
            row["WeatherWindDirectionDegrees"] = features?.WeatherWindDirectionDegrees;
            row["WeatherHumidity"] = features?.WeatherHumidity;
            row["WeatherDewPointC"] = features?.WeatherDewPointC;
            row["WeatherRainHoursPrev1"] = features?.WeatherRainHoursPrev1;
            row["WeatherFrostDaysPrev7"] = features?.WeatherFrostDaysPrev7;
            row["WeatherSoilMoisture"] = features?.WeatherSoilMoisture0To7;
            row["WeatherSoilMoistureDeep"] = features?.WeatherSoilMoisture0To28;
            row["WeatherRainAnomaly14d"] = features?.WeatherRainAnomaly14dMm;
            row["WeatherSoilMoistureAnomaly"] = features?.WeatherSoilMoistureAnomaly;

            if (features?.WeatherWindDirectionDegrees is double degrees && double.IsFinite(degrees))
            {
                double radians = degrees * Math.PI / 180d;
                row["WeatherWindDirectionSin"] = Math.Sin(radians);
                row["WeatherWindDirectionCos"] = Math.Cos(radians);
            }
            else
            {
                row["WeatherWindDirectionSin"] = null;
                row["WeatherWindDirectionCos"] = null;
            }

            row["WeatherEt0Prev7dMm"] = features?.WeatherEt0Prev7dMm;
            row["DaysSinceLastMeeting"] = features?.DaysSinceLastMeeting;
            row["LastGoingAtCourse"] = features?.LastGoingAtCourse is string lastGoing
                ? FeatureText.NormalizeGoing(lastGoing)
                : null;
            row["WeatherGoingIndex"] = features?.WeatherGoingIndex;
            row["WeatherSoftRisk"] = features?.WeatherSoftRisk;
        }

        /// <summary>
        /// Rain and evapotranspiration are more informative together than either
        /// alone: 10 mm of rain after a dry week changes the surface much more
        /// than the same rain after a wet week. These features are derived from
        /// columns that already exist, so they are available for the full
        /// historical backfill and for live forecasts without another API call.
        /// </summary>
        private static void AddWeatherBalanceFeatures(
            Dictionary<string, object?> row,
            bool enabled)
        {
            if (!enabled)
            {
                return;
            }

            float? rain1 = ReadNullableFloat(row, "RainPrev1dMm");
            float? rain3 = ReadNullableFloat(row, "RainPrev3dMm");
            float? rain7 = ReadNullableFloat(row, "RainPrev7dMm");
            float? et07 = ReadNullableFloat(row, "WeatherEt0Prev7dMm");

            if (rain7.HasValue && et07.HasValue)
            {
                row["WeatherBalance7dMm"] = rain7.Value - et07.Value;
                row["WeatherBalanceRainEt0Ratio7"] = (rain7.Value + 1f) / (et07.Value + 1f);
                row["WeatherBalanceDryness7"] = et07.Value - rain7.Value;
            }

            if (rain3.HasValue && et07.HasValue)
            {
                row["WeatherBalance3dMm"] = rain3.Value - et07.Value * (3f / 7f);
            }

            if (rain3.HasValue && rain7.HasValue)
            {
                row["WeatherBalanceRainAccel7"] = rain3.Value - rain7.Value * (3f / 7f);
            }

            if (rain1.HasValue && rain7.HasValue)
            {
                row["WeatherBalanceRain1dShare"] = rain1.Value / (rain7.Value + 0.1f);
            }
        }

        private static float ReadHistoricalMarketPrice(Dictionary<string, object?> row, string key)
        {
            if (!row.TryGetValue(key, out var value) || value is null)
            {
                return 0f;
            }

            try
            {
                float price = value is string text
                    ? ParseMarketPrice(text)
                    : Convert.ToSingle(value, CultureInfo.InvariantCulture);
                return price > 1f && float.IsFinite(price) ? price : 0f;
            }
            catch
            {
                return 0f;
            }
        }

        private static float? ReadNullableFloat(Dictionary<string, object?> row, string key)
        {
            if (!row.TryGetValue(key, out var value) || value is null)
            {
                return null;
            }

            try
            {
                var parsed = Convert.ToSingle(value, CultureInfo.InvariantCulture);
                return float.IsFinite(parsed) ? parsed : null;
            }
            catch
            {
                return null;
            }
        }

        private static void AddBetfairLiquidityFeatures(Dictionary<string, object?> row)
        {
            float marketMatched = ReadNullableFloat(row, "BetfairTotalMatched") ?? 0f;
            float preOffHigh = ReadNullableFloat(row, "BetfairPreOffHigh") ?? 0f;
            float preOffLow = ReadNullableFloat(row, "BetfairPreOffLow") ?? 0f;
            float projectedSp = ReadNullableFloat(row, "BetfairProjectedSP") ?? 0f;

            bool hasLiquidity = marketMatched > 0f;
            row["BetfairMarketMatchedLog"] = marketMatched > 0f
                ? MathF.Log(1f + marketMatched)
                : 0f;
            row["BetfairLiquidityMissing"] = !hasLiquidity;

            bool hasRange = preOffHigh > 1f &&
                            preOffLow > 1f &&
                            preOffHigh > preOffLow &&
                            float.IsFinite(preOffHigh) &&
                            float.IsFinite(preOffLow);
            row["BetfairPreOffRangeLog"] = hasRange
                ? MathF.Log(preOffHigh / preOffLow)
                : 0f;
            row["BetfairExchangeRangeMissing"] = !hasRange;

            bool hasProjectedSp = projectedSp > 1f && float.IsFinite(projectedSp);
            row["BetfairProjectedSPLog"] = hasProjectedSp
                ? MathF.Log(projectedSp)
                : 0f;
            row["BetfairProjectedSPMissing"] = !hasProjectedSp;
        }

        private static void AddMarketMovementFeatures(
            Dictionary<string, object?> row,
            float openingPrice,
            float touchedLow,
            float touchedHigh,
            float? openingRankRelative)
        {
            bool openingMissing = !(openingPrice > 1f && float.IsFinite(openingPrice));
            bool lowMissing = !(touchedLow > 1f && float.IsFinite(touchedLow));
            // A high equal to the low is not a range. Treat it as missing so a
            // single touched price cannot look like a zero-width but genuine
            // market range.
            bool highMissing = !(touchedHigh > 1f && float.IsFinite(touchedHigh)) ||
                               lowMissing ||
                               touchedHigh <= touchedLow;

            row["MarketMoveOpeningMissing"] = openingMissing;
            row["MarketMoveLowMissing"] = lowMissing;
            row["MarketMoveHighMissing"] = highMissing;
            row["MarketMoveOpeningRankRelative"] = openingRankRelative;

            // Neutral defaults keep the feature schema stable. The explicit
            // missing flags tell the model which values are real.
            row["MarketMoveOpeningToLowLog"] = 0f;
            row["MarketMoveOpeningToHighLog"] = 0f;
            row["MarketMoveOpeningMinusLow"] = 0f;
            row["MarketMoveShortenedFlag"] = false;
            row["MarketMoveRangeLog"] = 0f;
            row["MarketMoveOpeningInRange"] = 0.5f;
            row["MarketMoveBackedFlag"] = false;
            row["MarketMoveDriftFlag"] = false;

            if (openingMissing)
            {
                return;
            }

            if (!lowMissing)
            {
                row["MarketMoveOpeningToLowLog"] = MathF.Log(openingPrice / touchedLow);
                row["MarketMoveOpeningMinusLow"] = openingPrice - touchedLow;
                row["MarketMoveShortenedFlag"] = openingPrice > touchedLow * 1.01f;
            }

            if (highMissing)
            {
                return;
            }

            float range = touchedHigh - touchedLow;
            float openingInRange = Math.Clamp((openingPrice - touchedLow) / range, 0f, 1f);
            row["MarketMoveOpeningToHighLog"] = MathF.Log(touchedHigh / openingPrice);
            row["MarketMoveRangeLog"] = MathF.Log(touchedHigh / touchedLow);
            row["MarketMoveOpeningInRange"] = openingInRange;
            row["MarketMoveBackedFlag"] = openingInRange >= 0.5f;
            row["MarketMoveDriftFlag"] = openingInRange < 0.5f;
        }

        private static void Shuffle<T>(IList<T> list, Random random)
        {
            if (list is null)
                throw new ArgumentNullException(nameof(list));
            if (random is null)
                throw new ArgumentNullException(nameof(random));

            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (list[i], list[j]) = (list[j], list[i]);
            }
        }

        private static readonly HashSet<string> NonTrainingKeys = new HashSet<string>
        {
                "HorseId",
                "CourseId",
                "TrainerId",
                "JockeyId",
                "OutcomeCode",
                "DistanceBeatenText",
                "RainRaceDayMm",
                "SP_Fraction",
                "SP_Decimal",
                "OpeningFraction",
                "MarketDecimalOdds",
                "MarketMoveEarlyPrice",
                "MarketMoveLowPrice",
                "MarketMoveHighPrice",
                "TouchedHighFraction",
                "TouchedLowFraction",
                "BetfairSelectionId",
                "BetfairSP",
                "BetfairPreOffHigh",
                "BetfairPreOffLow",
                "BetfairLastTradedPrice",
                "BetfairLastTradedT60",
                "BetfairLastTradedT30",
                "BetfairLastTradedT15",
                "BetfairLastTradedT5",
                "MarketAnchorPrice",
                "MarketAnchorCapturedUtc",
                "BetfairProjectedSP",
                "BetfairTotalMatched",
                "BetfairMarketId",
                "BetfairMarketName",
                "BetfairBspReconciled",
                "HorseName",
                "JockeyName",
                "TrainerName",
                "Title",
                "RaceMonth",
                "RaceDayOfWeek",
                "Season",
                "ActualOff",
                "ScheduledOff",
                "RaceDate",
                "CourseName",
                "CourseCountry",
                "CourseTimeZoneId",
                "DistanceText",
                "Status",
                "WeightText",
                "FavTag",
                "SaddleclothNumber",
                "Purse",
                "Comment",
                "EarlyPosition",
                "HeldUp",
                "Keen",
                "SlowStart",
                "RunStyleTroubleInRunning",
                "RunStyleJumpError",
                "CurrentSectionalCount",
                "CurrentSectionalLast1FSeconds",
                "CurrentSectionalLast2FSeconds",
                "CurrentSectionalLast3FSeconds",
                "CurrentSectionalLast1FPercentile",
                "CurrentSectionalLast2FPercentile",
                "CurrentSectionalLast3FPercentile",
                "CurrentSectionalEarlyPositionNorm",
                "CurrentSectionalClosingPositionNorm",
                "CurrentSectionalPaceStyle",
                "CurrentSectionalFinishSpeedPct",
                "CurrentSectionalTimeIndexScore",
                "CurrentSectionalMeetingAverageTimeIndex",
                "CurrentSectionalWinTimeVsPar",
                "SireName",
                "DamName",
                "DamSireName",
                "SourceHorseId",
                "SourceSlug"
        };



        private static void TrimRunnerRow(Dictionary<string, object?> row, ISet<string>? preserveKeys = null)
        {
            if (row is null)
                throw new ArgumentNullException(nameof(row));

            foreach (var key in NonTrainingKeys)
            {
                if (preserveKeys != null && preserveKeys.Contains(key))
                {
                    continue;
                }

                row.Remove(key);
            }
        }

        /// <summary>
        /// Runs the chronological feature-engineering pass and hands each usable
        /// race to <paramref name="onIncludedRace"/>. The callback receives the
        /// only race rows that are alive at that moment, so callers can either
        /// retain them (the historical <see cref="PrepareDataset"/> behaviour) or
        /// encode them and let the dictionaries be collected race-by-race.
        /// </summary>
        private void ProcessPreparedRaces(
                ISet<int>? includeRaceIds,
                ISet<int>? stateRaceWhitelist,
                bool includeIdentifiers,
                DateTime? minimumRaceDate,
                Action<PreparedRace> onIncludedRace,
                bool requireMarketPrice = false,
                bool fullFeatureSchema = false)
        {
            if (onIncludedRace is null)
                throw new ArgumentNullException(nameof(onIncludedRace));

            using var conn = new SqlConnection(_connectionString);
            conn.Open();

            var raceColumns = PreparedDataset.LoadColumnNames(conn, "Race");
            var runnerColumns = PreparedDataset.LoadColumnNames(conn, "RunnerResult");
            var courseColumns = PreparedDataset.LoadColumnNames(conn, "Course");
            string courseTimeZoneColumn = courseColumns.Contains("TimeZoneId")
                ? "c.TimeZoneId AS CourseTimeZoneId"
                : "CAST(NULL AS NVARCHAR(128)) AS CourseTimeZoneId";
            string scheduledOffColumn = raceColumns.Contains("ScheduledOff")
            ? "r.ScheduledOff AS ScheduledOff"
            : "CAST(NULL AS time(0)) AS ScheduledOff";
            string scheduledOffOrderExpression = raceColumns.Contains("ScheduledOff")
                ? "r.ScheduledOff"
                : "CAST(NULL AS time(0))";
            string actualOffColumn = raceColumns.Contains("ActualOff")
                ? "r.ActualOff AS ActualOff"
                : "CAST(NULL AS time(0)) AS ActualOff";
            string purseColumn = raceColumns.Contains("Purse")
                ? "r.Purse AS Purse"
                : "CAST(NULL AS DECIMAL(12,2)) AS Purse";
            string officialRatingColumn = runnerColumns.Contains("OfficialRating")
                ? "rr.OfficialRating AS OfficialRating"
                : "CAST(NULL AS SMALLINT) AS OfficialRating";
            string headgearColumn = runnerColumns.Contains("Headgear")
                ? "rr.Headgear AS Headgear"
                : "CAST(NULL AS NVARCHAR(128)) AS Headgear";
            string medicationColumn = runnerColumns.Contains("Medication")
                ? "rr.Medication AS Medication"
                : "CAST(NULL AS NVARCHAR(128)) AS Medication";
            string betfairTotalMatchedColumn = raceColumns.Contains("BetfairTotalMatched")
                ? "r.BetfairTotalMatched AS BetfairTotalMatched"
                : "CAST(NULL AS DECIMAL(18,2)) AS BetfairTotalMatched";
            string betfairPreOffHighColumn = runnerColumns.Contains("BetfairPreOffHigh")
                ? "rr.BetfairPreOffHigh AS BetfairPreOffHigh"
                : "CAST(NULL AS DECIMAL(9,2)) AS BetfairPreOffHigh";
            string betfairPreOffLowColumn = runnerColumns.Contains("BetfairPreOffLow")
                ? "rr.BetfairPreOffLow AS BetfairPreOffLow"
                : "CAST(NULL AS DECIMAL(9,2)) AS BetfairPreOffLow";
            string marketAnchorPriceColumn = runnerColumns.Contains("MarketAnchorPrice")
                ? "rr.MarketAnchorPrice AS MarketAnchorPrice"
                : "CAST(NULL AS DECIMAL(9,2)) AS MarketAnchorPrice";
            string marketAnchorCapturedColumn = runnerColumns.Contains("MarketAnchorCapturedUtc")
                ? "rr.MarketAnchorCapturedUtc AS MarketAnchorCapturedUtc"
                : "CAST(NULL AS DATETIME2(0)) AS MarketAnchorCapturedUtc";
            string betfairT60Column = runnerColumns.Contains("BetfairLastTradedT60")
                ? "rr.BetfairLastTradedT60 AS BetfairLastTradedT60"
                : "CAST(NULL AS DECIMAL(9,2)) AS BetfairLastTradedT60";
            string betfairT30Column = runnerColumns.Contains("BetfairLastTradedT30")
                ? "rr.BetfairLastTradedT30 AS BetfairLastTradedT30"
                : "CAST(NULL AS DECIMAL(9,2)) AS BetfairLastTradedT30";
            string betfairT15Column = runnerColumns.Contains("BetfairLastTradedT15")
                ? "rr.BetfairLastTradedT15 AS BetfairLastTradedT15"
                : "CAST(NULL AS DECIMAL(9,2)) AS BetfairLastTradedT15";
            string betfairT5Column = runnerColumns.Contains("BetfairLastTradedT5")
                ? "rr.BetfairLastTradedT5 AS BetfairLastTradedT5"
                : "CAST(NULL AS DECIMAL(9,2)) AS BetfairLastTradedT5";
            string betfairProjectedSpColumn = runnerColumns.Contains("BetfairProjectedSP")
                ? "rr.BetfairProjectedSP AS BetfairProjectedSP"
                : "CAST(NULL AS DECIMAL(9,2)) AS BetfairProjectedSP";
            string betfairMarketIdColumn = raceColumns.Contains("BetfairMarketId")
                ? "r.BetfairMarketId AS BetfairMarketId"
                : "CAST(NULL AS NVARCHAR(32)) AS BetfairMarketId";
            bool hasRaceWeather = TableExists(conn, "dbo.RaceWeather");
            string raceWeatherSelect = BuildRaceWeatherSelect(conn);
            string raceWeatherJoin = hasRaceWeather
                ? "LEFT JOIN dbo.RaceWeather rw ON rw.RaceId = r.RaceId"
                : string.Empty;
            bool hasRunnerSectional = TableExists(conn, "dbo.RunnerSectional");
            string sectionalSelect = hasRunnerSectional
                ? "sec.SectionCount AS CurrentSectionalCount, " +
                  "sec.Last1FSeconds AS CurrentSectionalLast1FSeconds, " +
                  "sec.Last2FSeconds AS CurrentSectionalLast2FSeconds, " +
                  "sec.Last3FSeconds AS CurrentSectionalLast3FSeconds, " +
                  "sec.Last1FPercentile AS CurrentSectionalLast1FPercentile, " +
                  "sec.Last2FPercentile AS CurrentSectionalLast2FPercentile, " +
                  "sec.Last3FPercentile AS CurrentSectionalLast3FPercentile, " +
                  "sec.EarlyPositionNorm AS CurrentSectionalEarlyPositionNorm, " +
                  "sec.ClosingPositionNorm AS CurrentSectionalClosingPositionNorm, " +
                  "sec.PaceStyle AS CurrentSectionalPaceStyle, " +
                  "sec.FinishSpeedPct AS CurrentSectionalFinishSpeedPct, " +
                  "sec.TimeIndexScore AS CurrentSectionalTimeIndexScore, " +
                  "sec.MeetingAverageTimeIndex AS CurrentSectionalMeetingAverageTimeIndex, " +
                  "sec.WinTimeVsPar AS CurrentSectionalWinTimeVsPar"
                : "CAST(NULL AS TINYINT) AS CurrentSectionalCount, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast1FSeconds, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast2FSeconds, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast3FSeconds, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast1FPercentile, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast2FPercentile, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast3FPercentile, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalEarlyPositionNorm, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalClosingPositionNorm, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalPaceStyle, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalFinishSpeedPct, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalTimeIndexScore, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalMeetingAverageTimeIndex, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalWinTimeVsPar";
            string sectionalJoin = hasRunnerSectional
                ? "LEFT JOIN dbo.RunnerSectional sec ON sec.RaceId = r.RaceId AND sec.HorseId = rr.HorseId"
                : string.Empty;
            bool hasPedigree = TableExists(conn, "dbo.HorsePedigree");
            string pedigreeSelect = hasPedigree
                ? "hp.SireName AS SireName, hp.DamName AS DamName, hp.DamSireName AS DamSireName, " +
                  "hp.SourceHorseId AS SourceHorseId, hp.SourceSlug AS SourceSlug"
                : "CAST(NULL AS NVARCHAR(256)) AS SireName, " +
                  "CAST(NULL AS NVARCHAR(256)) AS DamName, " +
                  "CAST(NULL AS NVARCHAR(256)) AS DamSireName, " +
                  "CAST(NULL AS INT) AS SourceHorseId, " +
                  "CAST(NULL AS NVARCHAR(256)) AS SourceSlug";
            string pedigreeJoin = hasPedigree
                ? "LEFT JOIN dbo.HorsePedigree hp ON hp.HorseId = rr.HorseId"
                : string.Empty;
            bool includeRacecardColumns = fullFeatureSchema ||
                                          _featureBlocks.HasFlag(FeatureBlocks.Racecard);
            string racecardSelect = includeRacecardColumns ? BuildRacecardSelect(conn) : RacecardNullSelect;
            string racecardJoins = includeRacecardColumns ? BuildRacecardJoins(conn) : string.Empty;

            var sql = $@"SELECT h.Name AS HorseName,
                                   r.RaceId,
                                   r.CourseId,
                                   c.Name AS CourseName,
                                   c.Country AS CourseCountry,
                                   {courseTimeZoneColumn},
                                   r.Title,
                                   r.RaceDate,
                                   {scheduledOffColumn},
                                   {actualOffColumn},
                                   r.RaceType,
                                   r.Class,
                                   r.AgeRestriction,
                                   r.Surface,
                                   r.Going,
                                   r.DistanceYards,
                                   r.RunnerCount,
                                   r.WinningTimeMs,
                                   {purseColumn},
                                   rr.HorseId,
                                   rr.TrainerId,
                                   rr.JockeyId,
                                   rr.SaddleclothNumber,
                                   rr.Draw,
                                   rr.Age,
                                   rr.WeightLbs,
                                   {officialRatingColumn},
                                   {headgearColumn},
                                   {medicationColumn},
                                   rr.FinishPos,
                                   rr.OutcomeCode,
                                   rr.DistanceBeatenText,
                                   rr.DistanceBeatenLengths,
                                   rr.SP_Decimal,
                                   rr.BetfairSP,
                                   rr.BetfairLastTradedPrice,
                                   rr.OpeningFraction,
                                   rr.TouchedHighFraction,
                                   rr.TouchedLowFraction,
                                   {betfairTotalMatchedColumn},
                                   {betfairPreOffHighColumn},
                                   {betfairPreOffLowColumn},
                                   {marketAnchorPriceColumn},
                                   {marketAnchorCapturedColumn},
                                   {betfairProjectedSpColumn},
                                   {betfairT60Column},
                                   {betfairT30Column},
                                   {betfairT15Column},
                                   {betfairT5Column},
                                   {betfairMarketIdColumn},
                                   rs.EarlyPosition,
                                   rs.HeldUp,
                                   rs.Keen,
                                   rs.SlowStart,
                                   rs.TroubleInRunning AS RunStyleTroubleInRunning,
                                   rs.JumpError AS RunStyleJumpError,
                                   {sectionalSelect},
                                   {pedigreeSelect},
                                   {raceWeatherSelect},
                                   {racecardSelect}
                            FROM Race r
                            JOIN RunnerResult rr ON r.RaceId = rr.RaceId
                            LEFT JOIN Horse h ON rr.HorseId = h.HorseId
                            LEFT JOIN dbo.Course c ON c.CourseId = r.CourseId
                            LEFT JOIN dbo.RunnerRunStyle rs ON rs.RaceId = r.RaceId AND rs.HorseId = rr.HorseId
                            {sectionalJoin}
                            {pedigreeJoin}
                            {raceWeatherJoin}
                            {racecardJoins}
                            WHERE (@MinDate IS NULL OR r.RaceDate >= @MinDate OR r.Source = N'Pre1988MLPAB')
                            ORDER BY r.RaceDate,
                                     CASE WHEN {scheduledOffOrderExpression} IS NULL THEN 1 ELSE 0 END,
                                     {scheduledOffOrderExpression},
                                     r.RaceId,
                                     rr.RunnerResultId
                            OPTION (FORCE ORDER)";

            ISet<string>? identifierKeys = null;
            if (includeIdentifiers)
            {
                identifierKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "HorseName",
                    "HorseId",
                    "TrainerName",
                    "TrainerId",
                    "JockeyName",
                    "JockeyId",
                    "SaddleclothNumber",
                    "Draw",
                    "SP_Decimal",
                    "BetfairSP",
                    "BetfairLastTradedPrice"
                };
            }

            var activeFeatures = fullFeatureSchema ? FeatureBlockNames.All : _featureBlocks;
            var overseasFormHistory = activeFeatures.HasFlag(FeatureBlocks.OverseasForm)
                ? LoadOverseasFormHistory(conn)
                : null;
            var externalMarketLookup = ExternalMarketFeatureLookup.Load(
                conn,
                activeFeatures,
                minimumFixtureDate: minimumRaceDate);
            var featureState = new FeatureEngineeringState(
                this,
                identifierKeys,
                overseasFormHistory,
                externalMarketLookup,
                activeFeatures);
            // Feature values must be reproducible for a given Training:Seed.
            // The previous unseeded Random made tied ranks and within-race row
            // order depend on process timing.
            var rnd = new Random(_seed);
            var currentRows = new List<Dictionary<string, object?>>();
            int? currentRaceId = null;
            bool ShouldInclude(int raceId) => includeRaceIds is null || includeRaceIds.Contains(raceId);
            bool ShouldUpdate(int raceId) => stateRaceWhitelist is null || stateRaceWhitelist.Contains(raceId);
            void EmitIncludedRace(int raceId, List<Dictionary<string, object?>> rows)
            {
                if (requireMarketPrice)
                {
                    // Keep the state pass complete (every runner above was used
                    // to advance the rolling statistics), but only hand priced
                    // runners to the training/evaluation dataset.
                    rows.RemoveAll(row => !HasPreOffMarketPrice(row));

                    // If the winner has no opening price, the remaining rows have
                    // no positive label. Such a race cannot teach the model (or
                    // produce a meaningful winner-accuracy score), so skip it.
                    if (!HasPricedWinner(rows))
                    {
                        return;
                    }
                }

                if (rows.Count > 0)
                {
                    onIncludedRace(new PreparedRace(raceId, rows));
                }
            }

            var pendingCommits = new List<Action>();
            DateTime? pendingGroupDate = null;
            TimeSpan? pendingGroupOff = null;
            bool hasPendingGroup = false;

            static bool TryGetRaceTimestamp(
                List<Dictionary<string, object?>> rows,
                out DateTime raceDate,
                out TimeSpan? scheduledOff)
            {
                raceDate = default;
                scheduledOff = null;
                if (rows.Count == 0)
                {
                    return false;
                }

                var first = rows[0];
                if (first.TryGetValue("RaceDate", out var dateObject))
                {
                    if (dateObject is DateTime dateValue)
                    {
                        raceDate = dateValue.Date;
                    }
                    else if (dateObject is DateTimeOffset dateOffset)
                    {
                        raceDate = dateOffset.Date;
                    }
                }

                if (first.TryGetValue("ScheduledOff", out var offObject) &&
                    offObject is not null &&
                    FeatureEngineeringState.TryReadTimeValue(first, "ScheduledOff", out var parsedOff))
                {
                    scheduledOff = parsedOff;
                }

                return raceDate != default;
            }

            void CommitPendingGroup()
            {
                foreach (var commit in pendingCommits)
                {
                    commit();
                }

                pendingCommits.Clear();
                hasPendingGroup = false;
                pendingGroupDate = null;
                pendingGroupOff = null;
            }

            void FinishRace(int raceId, List<Dictionary<string, object?>> rows)
            {
                bool include = ShouldInclude(raceId);
                bool update = ShouldUpdate(raceId);
                if (!(include || update) || !HasUsableResult(rows))
                {
                    return;
                }

                TryGetRaceTimestamp(rows, out var raceDate, out var raceOff);

                // Races at the same scheduled off time must all be featurised
                // before any of their results advance the shared rolling state.
                // NULL ScheduledOff rows are ordered last within the day by the
                // query and grouped together, so they cannot contaminate timed
                // races on the same day and do not see each other's results.
                if (hasPendingGroup &&
                    (raceDate != pendingGroupDate || raceOff != pendingGroupOff))
                {
                    CommitPendingGroup();
                }

                if (!hasPendingGroup)
                {
                    hasPendingGroup = true;
                    pendingGroupDate = raceDate;
                    pendingGroupOff = raceOff;
                }

                var commit = featureState.ProcessRaceDeferred(rows, include, update);
                if (commit is not null)
                {
                    pendingCommits.Add(commit);
                }

                if (include)
                {
                    EmitIncludedRace(raceId, rows);
                }
            }

            foreach (var record in conn.Query(sql, new { MinDate = minimumRaceDate }, commandTimeout: 6000, buffered: false))
            {
                var source = (IDictionary<string, object?>)record;
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in source)
                {
                    row[kvp.Key] = NormalizeDbValue(kvp.Value);
                }

                if (!PreparedDataset.TryGetRequiredInt32(row, "RaceId", out var raceId))
                {
                    continue;
                }

                if (currentRaceId.HasValue && raceId != currentRaceId.Value)
                {
                    Shuffle(currentRows, rnd);
                    FinishRace(currentRaceId.Value, currentRows);
                    currentRows = new List<Dictionary<string, object?>>();
                }

                currentRows.Add(row);
                currentRaceId = raceId;
            }

            if (currentRaceId.HasValue && currentRows.Count > 0)
            {
                Shuffle(currentRows, rnd);
                FinishRace(currentRaceId.Value, currentRows);
            }

            CommitPendingGroup();
        }

        public virtual PreparedDataset PrepareDataset(
                ISet<int>? includeRaceIds = null,
                ISet<int>? stateRaceWhitelist = null,
                bool includeIdentifiers = false,
                DateTime? minimumRaceDate = null)
        {
            var races = new List<PreparedRace>();
            ProcessPreparedRaces(
                includeRaceIds,
                stateRaceWhitelist,
                includeIdentifiers,
                minimumRaceDate,
                races.Add);
            return new PreparedDataset(races);
        }

        public virtual PreparedRace? PrepareUpcomingRace(
            UpcomingRace upcoming,
            IReadOnlyList<RunnerFlow> flows,
            Action<string>? reportProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (upcoming is null)
                throw new ArgumentNullException(nameof(upcoming));
            if (flows is null)
                throw new ArgumentNullException(nameof(flows));
            if (flows.Count == 0)
            {
                return null;
            }

            using var conn = new SqlConnection(_connectionString);
            conn.Open();

            var syntheticRaceId = CreateSyntheticRaceId(upcoming);
            var syntheticRows = BuildUpcomingRaceRows(conn, upcoming, flows, syntheticRaceId);
            if (syntheticRows.Count == 0)
            {
                return null;
            }

            lock (_liveStateLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var featureState = GetOrCreateLiveFeatureState(conn, upcoming, reportProgress, cancellationToken);
                // Only fixtures around this race can match a live runner.
                featureState.UpdateExternalLookup(ExternalMarketFeatureLookup.Load(
                    conn,
                    FeatureBlockNames.All,
                    upcoming.RaceDate.Date.AddDays(-1),
                    upcoming.RaceDate.Date.AddDays(1)));
                featureState.ProcessRace(syntheticRows, includeRace: true, updateState: false);
            }

            return new PreparedRace(syntheticRaceId, syntheticRows);
        }

        /// <summary>
        /// Reuses one historical feature state across every market in a live
        /// session. Previously each market replayed the whole history database,
        /// which is the dominant cost when a day report covers dozens of races.
        /// </summary>
        private FeatureEngineeringState GetOrCreateLiveFeatureState(
            SqlConnection conn,
            UpcomingRace upcoming,
            Action<string>? reportProgress,
            CancellationToken cancellationToken)
        {
            // Never reuse a snapshot for a historical replay: it could contain
            // results from after the target race.
            if (upcoming.RaceDate.Date < DateTime.Today)
            {
                return BuildLiveFeatureState(
                    conn,
                    upcoming.RaceDate.Date,
                    upcoming.ScheduledOff,
                    reportProgress,
                    cancellationToken);
            }

            lock (_liveStateLock)
            {
                if (_liveState is null ||
                    (DateTime.UtcNow - _liveStateBuiltUtc).TotalMinutes >= _liveStateCacheMinutes)
                {
                    var lookbackStart = _liveStateLookbackDays > 0
                        ? DateTime.Today.AddDays(-_liveStateLookbackDays)
                        : (DateTime?)null;
                    reportProgress?.Invoke(
                        lookbackStart.HasValue
                            ? $"Building live feature state from results since {lookbackStart:yyyy-MM-dd} (first live race only)..."
                            : "Building live feature state from all historical results (first live race only)...");
                    _liveState = BuildLiveFeatureState(
                        conn,
                        DateTime.Today,
                        DateTime.Now.TimeOfDay,
                        reportProgress,
                        cancellationToken);
                    _liveStateBuiltUtc = DateTime.UtcNow;
                }

                return _liveState;
            }
        }

        private FeatureEngineeringState BuildLiveFeatureState(
            SqlConnection conn,
            DateTime targetDate,
            TimeSpan? targetOff,
            Action<string>? reportProgress,
            CancellationToken cancellationToken)
        {
            var raceColumns = PreparedDataset.LoadColumnNames(conn, "Race");
            var runnerColumns = PreparedDataset.LoadColumnNames(conn, "RunnerResult");
            var courseColumns = PreparedDataset.LoadColumnNames(conn, "Course");
            string courseTimeZoneColumn = courseColumns.Contains("TimeZoneId")
                ? "c.TimeZoneId AS CourseTimeZoneId"
                : "CAST(NULL AS NVARCHAR(128)) AS CourseTimeZoneId";
            // Market-adjusted connection skill needs the same prior-run
            // opening/anchor prices as the historical feature pass; without
            // these columns the live state replay would leave the features
            // neutral even though training populated them.
            string openingFractionColumn = runnerColumns.Contains("OpeningFraction")
                ? "rr.OpeningFraction AS OpeningFraction"
                : "CAST(NULL AS NVARCHAR(32)) AS OpeningFraction";
            string marketAnchorPriceColumn = runnerColumns.Contains("MarketAnchorPrice")
                ? "rr.MarketAnchorPrice AS MarketAnchorPrice"
                : "CAST(NULL AS DECIMAL(9,2)) AS MarketAnchorPrice";
            string headgearColumn = runnerColumns.Contains("Headgear")
                ? "rr.Headgear AS Headgear"
                : "CAST(NULL AS NVARCHAR(128)) AS Headgear";
            string medicationColumn = runnerColumns.Contains("Medication")
                ? "rr.Medication AS Medication"
                : "CAST(NULL AS NVARCHAR(128)) AS Medication";
            // The live state replay must select the same result fields as the
            // historical training pass. In particular, omitting OfficialRating
            // left every history entry with Rating=null, which zeroed the
            // rating-history and collateral-form rating features at prediction
            // time even though training populated them.
            string officialRatingColumn = runnerColumns.Contains("OfficialRating")
                ? "rr.OfficialRating AS OfficialRating"
                : "CAST(NULL AS SMALLINT) AS OfficialRating";
            string purseColumn = raceColumns.Contains("Purse")
                ? "r.Purse AS Purse"
                : "CAST(NULL AS DECIMAL(12,2)) AS Purse";
            string scheduledOffColumn = raceColumns.Contains("ScheduledOff")
                ? "r.ScheduledOff AS ScheduledOff"
                : "CAST(NULL AS time(0)) AS ScheduledOff";
            string actualOffColumn = raceColumns.Contains("ActualOff")
                ? "r.ActualOff AS ActualOff"
                : "CAST(NULL AS time(0)) AS ActualOff";
            string scheduledOffExpression = raceColumns.Contains("ScheduledOff")
                ? "r.ScheduledOff"
                : "CAST(NULL AS time(0))";
            DateTime? liveStateMinDate = _liveStateLookbackDays > 0
                ? targetDate.Date.AddDays(-_liveStateLookbackDays)
                : (DateTime?)null;
            bool hasRaceWeather = TableExists(conn, "dbo.RaceWeather");
            string raceWeatherSelect = BuildRaceWeatherSelect(conn);
            string raceWeatherJoin = hasRaceWeather
                ? "LEFT JOIN dbo.RaceWeather rw ON rw.RaceId = r.RaceId"
                : string.Empty;
            bool hasRunnerSectional = TableExists(conn, "dbo.RunnerSectional");
            string sectionalSelect = hasRunnerSectional
                ? "sec.SectionCount AS CurrentSectionalCount, " +
                  "sec.Last1FSeconds AS CurrentSectionalLast1FSeconds, " +
                  "sec.Last2FSeconds AS CurrentSectionalLast2FSeconds, " +
                  "sec.Last3FSeconds AS CurrentSectionalLast3FSeconds, " +
                  "sec.Last1FPercentile AS CurrentSectionalLast1FPercentile, " +
                  "sec.Last2FPercentile AS CurrentSectionalLast2FPercentile, " +
                  "sec.Last3FPercentile AS CurrentSectionalLast3FPercentile, " +
                  "sec.EarlyPositionNorm AS CurrentSectionalEarlyPositionNorm, " +
                  "sec.ClosingPositionNorm AS CurrentSectionalClosingPositionNorm, " +
                  "sec.PaceStyle AS CurrentSectionalPaceStyle, " +
                  "sec.FinishSpeedPct AS CurrentSectionalFinishSpeedPct, " +
                  "sec.TimeIndexScore AS CurrentSectionalTimeIndexScore, " +
                  "sec.MeetingAverageTimeIndex AS CurrentSectionalMeetingAverageTimeIndex, " +
                  "sec.WinTimeVsPar AS CurrentSectionalWinTimeVsPar"
                : "CAST(NULL AS TINYINT) AS CurrentSectionalCount, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast1FSeconds, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast2FSeconds, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast3FSeconds, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast1FPercentile, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast2FPercentile, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalLast3FPercentile, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalEarlyPositionNorm, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalClosingPositionNorm, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalPaceStyle, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalFinishSpeedPct, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalTimeIndexScore, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalMeetingAverageTimeIndex, " +
                  "CAST(NULL AS FLOAT) AS CurrentSectionalWinTimeVsPar";
            string sectionalJoin = hasRunnerSectional
                ? "LEFT JOIN dbo.RunnerSectional sec ON sec.RaceId = r.RaceId AND sec.HorseId = rr.HorseId"
                : string.Empty;
            bool hasPedigree = TableExists(conn, "dbo.HorsePedigree");
            string pedigreeSelect = hasPedigree
                ? "hp.SireName AS SireName, hp.DamName AS DamName, hp.DamSireName AS DamSireName, " +
                  "hp.SourceHorseId AS SourceHorseId, hp.SourceSlug AS SourceSlug"
                : "CAST(NULL AS NVARCHAR(256)) AS SireName, " +
                  "CAST(NULL AS NVARCHAR(256)) AS DamName, " +
                  "CAST(NULL AS NVARCHAR(256)) AS DamSireName, " +
                  "CAST(NULL AS INT) AS SourceHorseId, " +
                  "CAST(NULL AS NVARCHAR(256)) AS SourceSlug";
            string pedigreeJoin = hasPedigree
                ? "LEFT JOIN dbo.HorsePedigree hp ON hp.HorseId = rr.HorseId"
                : string.Empty;
            // The live builder always reads the full schema so a persisted
            // model can be scored even when the current training config has
            // disabled a block.
            string racecardSelect = BuildRacecardSelect(conn);
            string racecardJoins = BuildRacecardJoins(conn);

            var sql = $@"SELECT r.RaceId,
                                   r.CourseId,
                                   c.Name AS CourseName,
                                   c.Country AS CourseCountry,
                                   {courseTimeZoneColumn},
                                   r.RaceDate,
                                   r.Title,
                                   {scheduledOffColumn},
                                   {actualOffColumn},
                                   r.RaceType,
                                   r.Class,
                                   r.AgeRestriction,
                                   r.Surface,
                                   r.Going,
                                   r.DistanceYards,
                                   r.RunnerCount,
                                   r.WinningTimeMs,
                                   {purseColumn},
                                   rr.HorseId,
                                   rr.TrainerId,
                                   rr.JockeyId,
                                   rr.SaddleclothNumber,
                                   rr.Draw,
                                   rr.Age,
                                   rr.WeightLbs,
                                   {officialRatingColumn},
                                   {headgearColumn},
                                   {medicationColumn},
                                   rr.FinishPos,
                                   rr.OutcomeCode,
                                   rr.DistanceBeatenText,
                                   rr.DistanceBeatenLengths,
                                   rr.SP_Decimal,
                                   {openingFractionColumn},
                                   {marketAnchorPriceColumn},
                                   rs.EarlyPosition,
                                   rs.HeldUp,
                                   rs.Keen,
                                   rs.SlowStart,
                                   rs.TroubleInRunning AS RunStyleTroubleInRunning,
                                   rs.JumpError AS RunStyleJumpError,
                                   {sectionalSelect},
                                   {pedigreeSelect},
                                   {raceWeatherSelect},
                                   {racecardSelect}
                            FROM Race r
                            JOIN RunnerResult rr ON r.RaceId = rr.RaceId
                            LEFT JOIN dbo.Course c ON c.CourseId = r.CourseId
                            LEFT JOIN dbo.RunnerRunStyle rs ON rs.RaceId = r.RaceId AND rs.HorseId = rr.HorseId
                            {sectionalJoin}
                            {pedigreeJoin}
                            {raceWeatherJoin}
                            {racecardJoins}
                            WHERE (r.RaceDate < @TargetDate
                                   OR (r.RaceDate = @TargetDate
                                       AND @TargetOff IS NOT NULL
                                       AND {scheduledOffExpression} IS NOT NULL
                                       AND {scheduledOffExpression} < @TargetOff))
                              AND (@MinDate IS NULL OR r.RaceDate >= @MinDate)
                            ORDER BY r.RaceDate,
                                     CASE WHEN {scheduledOffExpression} IS NULL THEN 1 ELSE 0 END,
                                     {scheduledOffExpression},
                                     r.RaceId,
                                     rr.RunnerResultId";

            // The live replay only advances rolling state (includeRace is
            // false), so external snapshot features are never read here. They
            // are loaded once for the upcoming race being scored.
            var overseasFormHistory = LoadOverseasFormHistory(conn);
            var featureState = new FeatureEngineeringState(
                this,
                LiveIdentifierKeys,
                overseasFormHistory,
                ExternalMarketFeatureLookup.Empty,
                FeatureBlockNames.All);
            var currentRows = new List<Dictionary<string, object?>>();
            int? currentRaceId = null;
            int processedRaces = 0;
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var record in conn.Query(
                sql,
                new
                {
                    TargetDate = targetDate.Date,
                    TargetOff = targetOff,
                    MinDate = liveStateMinDate
                },
                commandTimeout: 6000,
                buffered: false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = (IDictionary<string, object?>)record;
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var kvp in source)
                {
                    row[kvp.Key] = NormalizeDbValue(kvp.Value);
                }

                if (!PreparedDataset.TryGetRequiredInt32(row, "RaceId", out var raceId))
                {
                    continue;
                }

                if (currentRaceId.HasValue && raceId != currentRaceId.Value)
                {
                    if (currentRows.Count > 0 && HasUsableResult(currentRows))
                    {
                        featureState.ProcessRace(currentRows, includeRace: false, updateState: true);
                    }
                    currentRows = new List<Dictionary<string, object?>>();
                    processedRaces++;
                    if (processedRaces % 10000 == 0)
                    {
                        reportProgress?.Invoke(
                            $"Building live feature state: {processedRaces:N0} historical races replayed...");
                    }
                }

                currentRows.Add(row);
                currentRaceId = raceId;
            }

            if (currentRaceId.HasValue && currentRows.Count > 0 && HasUsableResult(currentRows))
            {
                featureState.ProcessRace(currentRows, includeRace: false, updateState: true);
            }

            reportProgress?.Invoke(
                $"Live feature state ready ({processedRaces + 1:N0} historical races replayed).");
            return featureState;
        }

        private static int CreateSyntheticRaceId(UpcomingRace upcoming)
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + upcoming.RaceDate.GetHashCode();
                if (!string.IsNullOrWhiteSpace(upcoming.MarketId))
                {
                    hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(upcoming.MarketId.Trim());
                }
                if (!string.IsNullOrWhiteSpace(upcoming.Title))
                {
                    hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(upcoming.Title.Trim());
                }

                return unchecked((int)(0x80000000 | ((uint)hash & 0x7FFFFFFF)));
            }
        }

        private List<Dictionary<string, object?>> BuildUpcomingRaceRows(
            SqlConnection conn,
            UpcomingRace upcoming,
            IReadOnlyList<RunnerFlow> flows,
            int raceId)
        {
            var rows = new List<Dictionary<string, object?>>(flows.Count);
            var (courseId, courseName, courseCountry, courseTimeZoneId) = ResolveCourse(conn, upcoming);
            var weatherFeatures = _liveWeatherFeatures.TryBuildUpcomingWeatherFeatures(
                conn,
                courseId,
                upcoming.RaceDate,
                upcoming.ScheduledOff,
                upcoming.Surface);
            int runnerCount = flows.Count;
            int marketAnchorMinutes = _marketAnchorMinutes;
            var anchorCutoffUtc = ResolveMarketAnchorCutoffUtc(
                upcoming,
                courseTimeZoneId,
                marketAnchorMinutes);
            var scheduledOffUtc = ResolveMarketAnchorCutoffUtc(
                upcoming,
                courseTimeZoneId,
                0);

            foreach (var flow in flows)
            {
                if (flow == null)
                {
                    continue;
                }

                var horseName = flow.HorseName;
                if (string.IsNullOrWhiteSpace(horseName) &&
                    string.IsNullOrWhiteSpace(flow.SelectionId) &&
                    !flow.ClothNumber.HasValue)
                {
                    continue;
                }

                var identityName = !string.IsNullOrWhiteSpace(horseName)
                    ? horseName!
                    : (!string.IsNullOrWhiteSpace(flow.SelectionId)
                        ? $"selection:{flow.SelectionId}"
                        : $"cloth:{flow.ClothNumber!.Value}");

                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["RaceId"] = raceId,
                    ["CourseId"] = courseId,
                    ["CourseName"] = courseName,
                    ["CourseCountry"] = !string.IsNullOrWhiteSpace(upcoming.VenueCountry)
                        ? upcoming.VenueCountry
                        : courseCountry,
                    ["CourseTimeZoneId"] = courseTimeZoneId,
                    ["RaceDate"] = upcoming.RaceDate,
                    ["ScheduledOff"] = upcoming.ScheduledOff,
                    ["ActualOff"] = null,
                    ["Title"] = upcoming.Title,
                    ["RaceType"] = upcoming.RaceType,
                    ["Class"] = upcoming.Class,
                    ["AgeRestriction"] = upcoming.AgeRestriction,
                    ["Surface"] = upcoming.Surface,
                    ["Going"] = upcoming.Going,
                    ["DistanceYards"] = upcoming.DistanceYards,
                    ["DistanceText"] = upcoming.DistanceText,
                    ["RunnerCount"] = upcoming.RunnerCount ?? Math.Min(runnerCount, byte.MaxValue),
                    ["Status"] = null,
                    ["WinningTimeMs"] = null,
                    ["HorseName"] = string.IsNullOrWhiteSpace(horseName) ? null : horseName,
                    ["SelectionId"] = flow.SelectionId,
                    ["JockeyName"] = flow.JockeyName,
                    ["SaddleclothNumber"] = flow.ClothNumber,
                    ["Draw"] = flow.Draw,
                    ["Age"] = null,
                    ["WeightLbs"] = null,
                    ["WeightText"] = null,
                    ["OfficialRating"] = null,
                    ["FinishPos"] = null,
                    ["OutcomeCode"] = null,
                    ["DistanceBeatenText"] = null,
                    ["SP_Fraction"] = null,
                    ["SP_Decimal"] = null,
                    ["FavTag"] = null,
                    ["OpeningFraction"] = null,
                    ["TouchedHighFraction"] = null,
                    ["TouchedLowFraction"] = null,
                    ["BackPrice1"] = flow.BackPrice1,
                    ["BackPrice2"] = flow.BackPrice2,
                    ["BackPrice3"] = flow.BackPrice3,
                    ["MarketDecimalOdds"] = flow.BackPrice1,
                    ["LayPrice1"] = flow.LayPrice1,
                    ["LayPrice2"] = flow.LayPrice2,
                    ["LayPrice3"] = flow.LayPrice3,
                    ["BetfairMarketId"] = flow.MarketId
                };

                // Values that depend on historical lookups are populated below when data is available.
                row["Purse"] = null;
                var purseMatch = Regex.Match(
                    upcoming.RaceDetails ?? string.Empty,
                    @"£\s*([\d,]+)");
                if (purseMatch.Success &&
                    decimal.TryParse(
                        purseMatch.Groups[1].Value.Replace(",", string.Empty),
                        NumberStyles.Number,
                        CultureInfo.InvariantCulture,
                        out var parsedPurse))
                {
                    row["Purse"] = parsedPurse;
                }
                row["TrainerId"] = null;
                row["TrainerName"] = null;
                ApplyWeatherFeatures(row, weatherFeatures);
                AddWeatherBalanceFeatures(row, enabled: true);

                var horseId = ResolveHorseId(conn, identityName);
                row["HorseId"] = horseId;
                var pedigree = ResolvePedigreeInfo(conn, horseId, identityName);
                row["SireName"] = pedigree?.SireName;
                row["DamName"] = pedigree?.DamName;
                row["DamSireName"] = pedigree?.DamSireName;
                row["SourceHorseId"] = pedigree?.SourceHorseId;
                row["SourceSlug"] = pedigree?.SourceSlug;

                // Live rows previously left trainer and age null, which meant
                // every Trainer* feature had to be dropped from the schema and
                // the Age features were unavailable. The previous run is a
                // reliable proxy: the trainer is usually unchanged and the
                // official age increments on 1 January, so age at the last run
                // plus the year difference is exact.
                var lastRun = ResolveLastRunInfo(conn, horseId, upcoming.RaceDate);
                if (lastRun is not null)
                {
                    if (lastRun.TrainerId.HasValue)
                    {
                        row["TrainerId"] = lastRun.TrainerId.Value;
                    }
                    if (lastRun.Age.HasValue)
                    {
                        row["Age"] = lastRun.Age.Value +
                            Math.Max(0, upcoming.RaceDate.Year - lastRun.RaceDate.Year);
                    }
                    if (lastRun.OfficialRating.HasValue)
                    {
                        row["OfficialRating"] = lastRun.OfficialRating.Value;
                    }
                    if (lastRun.WeightLbs.HasValue)
                    {
                        row["WeightLbs"] = lastRun.WeightLbs.Value;
                    }
                    if (!string.IsNullOrWhiteSpace(lastRun.Headgear))
                    {
                        row["Headgear"] = FeatureText.NormalizeHeadgear(lastRun.Headgear);
                    }
                    if (!string.IsNullOrWhiteSpace(lastRun.Medication))
                    {
                        row["Medication"] = lastRun.Medication;
                    }
                }

                if (!string.IsNullOrWhiteSpace(flow.JockeyName))
                {
                    var jockeyId = ResolveJockeyId(conn, flow.JockeyName!);
                    if (jockeyId.HasValue)
                    {
                        row["JockeyId"] = jockeyId.Value;
                    }
                }

                var priceRange = ResolveFlowPriceRange(
                    conn,
                    flow,
                    anchorCutoffUtc,
                    DateTime.UtcNow,
                    scheduledOffUtc);
                if (priceRange is not null)
                {
                    if (priceRange.EarlyPrice.HasValue)
                    {
                        row["MarketMoveEarlyPrice"] = priceRange.EarlyPrice.Value;
                    }
                    if (priceRange.LowPrice.HasValue)
                    {
                        row["MarketMoveLowPrice"] = priceRange.LowPrice.Value;
                    }
                    if (priceRange.HighPrice.HasValue)
                    {
                        row["MarketMoveHighPrice"] = priceRange.HighPrice.Value;
                    }
                    if (priceRange.MarketPrice.HasValue && priceRange.MarketPrice.Value > 1m)
                    {
                        row["MarketDecimalOdds"] = priceRange.MarketPrice.Value;
                    }
                    if (priceRange.AnchorPrice.HasValue)
                    {
                        row["MarketAnchorPrice"] = priceRange.AnchorPrice.Value;
                        row["MarketAnchorCapturedUtc"] = priceRange.AnchorCapturedUtc;
                    }
                    if (priceRange.T60Price.HasValue)
                    {
                        row["BetfairLastTradedT60"] = priceRange.T60Price.Value;
                    }
                    if (priceRange.T30Price.HasValue)
                    {
                        row["BetfairLastTradedT30"] = priceRange.T30Price.Value;
                    }
                    if (priceRange.T15Price.HasValue)
                    {
                        row["BetfairLastTradedT15"] = priceRange.T15Price.Value;
                    }
                    if (priceRange.T5Price.HasValue)
                    {
                        row["BetfairLastTradedT5"] = priceRange.T5Price.Value;
                    }
                }

                rows.Add(row);
            }

            PopulateLiveRacecardColumns(conn, upcoming, courseTimeZoneId, rows);
            return rows;
        }

        /// <summary>
        /// Matches the latest BHA/HRI racecard snapshot captured before the
        /// upcoming scheduled off to each live synthetic runner row. The
        /// existing Racecard feature writer then consumes the same raw columns
        /// as the historical path and can replace previous-result fallbacks
        /// with the exact declared card.
        /// </summary>
        private static void PopulateLiveRacecardColumns(
            SqlConnection conn,
            UpcomingRace upcoming,
            string? courseTimeZoneId,
            IReadOnlyList<Dictionary<string, object?>> rows)
        {
            if (rows.Count == 0 || !TableExists(conn, "dbo.RacecardSnapshot") || !upcoming.ScheduledOff.HasValue)
            {
                return;
            }

            DateTime? offUtc = ResolveMarketAnchorCutoffUtc(upcoming, courseTimeZoneId, 0);
            if (!offUtc.HasValue)
            {
                return;
            }

            IReadOnlyList<RacecardSnapshot> candidates;
            try
            {
                candidates = conn.Query<RacecardSnapshot>(
                    @"SELECT RacecardSnapshotId, FixtureYear, FixtureId, SourceRaceId, DivisionSequence,
                             RaceId, CourseId, CourseName, FixtureDate, RaceTime, RaceName, RaceType,
                             Surface, RaceClass, AgeLimit, DistanceYards, DistanceText,
                             DistanceChangeYards, DistanceChangeText, GoingText, TrackConditionText,
                             TrackGoingStick, TrackGoingStickUpdatedAt, PrizeAmount, PrizeCurrency,
                             CapturedUtc, LastObservedUtc, Source, ContentHash
                      FROM dbo.RacecardSnapshot
                      WHERE FixtureDate = @Date
                        AND CapturedUtc < @OffUtc
                      ORDER BY CapturedUtc DESC, RacecardSnapshotId DESC",
                    new { Date = upcoming.RaceDate.Date, OffUtc = offUtc.Value }).ToList();
            }
            catch
            {
                return;
            }

            RacecardSnapshot? matched = null;
            foreach (var candidate in candidates)
            {
                if (!candidate.RaceTime.HasValue)
                {
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(upcoming.VenueName) &&
                    !string.IsNullOrWhiteSpace(candidate.CourseName) &&
                    !RacingTvDataParser.CourseNamesMatch(candidate.CourseName, upcoming.VenueName))
                {
                    continue;
                }
                double minutes = Math.Abs((candidate.RaceTime.Value - upcoming.ScheduledOff.Value).TotalMinutes);
                if (minutes > 10)
                {
                    continue;
                }
                matched = candidate;
                break;
            }
            if (matched is null)
            {
                return;
            }

            IReadOnlyList<RacecardRunnerSnapshot> runners;
            try
            {
                runners = conn.Query<RacecardRunnerSnapshot>(
                    @"SELECT RunnerSnapshotId, RacecardSnapshotId, SourceAnimalId, HorseId,
                             SourceHorseName, HorseName, ClothNumber, Draw, Age, Sex,
                             SourceTrainerId, TrainerId, TrainerName, SourceJockeyId, JockeyId,
                             JockeyName, WeightLbs, WeightText, JockeyClaimLbs, PenaltyLbs,
                             OfficialRating, HeadgearCode, HeadgearDescription, HeadgearAbbreviation,
                             WindSurgeryFirstRun, IsReserve, ReserveNumber, RunnerStatus, EntryStatus,
                             IsNonRunner, NonRunnerReason, NonRunnerDeclaredAt, IsCourseWinner,
                             IsDistanceWinner
                      FROM dbo.RacecardRunnerSnapshot
                      WHERE RacecardSnapshotId = @Id;",
                    new { Id = matched.RacecardSnapshotId }).ToList();
            }
            catch
            {
                return;
            }

            int activeRunnerCount = runners.Count(runner => !runner.IsNonRunner);
            int nonRunnerCount = runners.Count(runner => runner.IsNonRunner);
            decimal? racecardPurse = matched.PrizeAmount is > 0m ? matched.PrizeAmount : null;
            foreach (var row in rows)
            {
                string horseName = ExternalMarketFeatureLookup.RowString(row, "HorseName");
                string normalizedHorse = RunnerMatcher.NormalizeHorseName(horseName);
                RacecardRunnerSnapshot? runner = !string.IsNullOrWhiteSpace(normalizedHorse)
                    ? runners.FirstOrDefault(item =>
                        string.Equals(
                            RunnerMatcher.NormalizeHorseName(item.SourceHorseName ?? item.HorseName),
                            normalizedHorse,
                            StringComparison.OrdinalIgnoreCase))
                    : null;
                if (runner is null)
                {
                    int? rowCloth = null;
                    if (row.TryGetValue("ClothNumber", out var clothRaw) &&
                        clothRaw is not null &&
                        int.TryParse(clothRaw.ToString(), out var cloth))
                    {
                        rowCloth = cloth;
                    }
                    else if (row.TryGetValue("SaddleclothNumber", out var saddleRaw) &&
                             saddleRaw is not null &&
                             int.TryParse(saddleRaw.ToString(), out var saddleCloth))
                    {
                        rowCloth = saddleCloth;
                    }

                    if (rowCloth.HasValue)
                    {
                        runner = runners.FirstOrDefault(item => item.ClothNumber == rowCloth.Value);
                    }
                }

                if (racecardPurse.HasValue &&
                    (!row.TryGetValue("Purse", out var purseObj) ||
                     purseObj is null ||
                     !decimal.TryParse(purseObj.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var existingPurse) ||
                     existingPurse <= 0m))
                {
                    row["Purse"] = racecardPurse.Value;
                }

                row["RacecardSnapshotId"] = matched.RacecardSnapshotId;
                row["RacecardGoingStick"] = matched.TrackGoingStick;
                row["RacecardTrackConditionText"] = matched.TrackConditionText;
                row["RacecardDistanceChangeYards"] = matched.DistanceChangeYards;
                row["RacecardSnapshotRunnerCount"] = activeRunnerCount;
                row["RacecardNonRunnerCount"] = nonRunnerCount;
                if (runner is not null)
                {
                    row["RacecardRunnerSnapshotId"] = runner.RunnerSnapshotId;
                    row["RacecardWeightLbs"] = runner.WeightLbs;
                    row["RacecardOfficialRating"] = runner.OfficialRating;
                    row["RacecardDraw"] = runner.Draw;
                    row["RacecardAge"] = runner.Age;
                    row["RacecardTrainerId"] = runner.TrainerId;
                    row["RacecardJockeyId"] = runner.JockeyId;
                    row["RacecardTrainerName"] = runner.TrainerName;
                    row["RacecardJockeyName"] = runner.JockeyName;
                    row["RacecardJockeyClaimLbs"] = runner.JockeyClaimLbs;
                    row["RacecardPenaltyLbs"] = runner.PenaltyLbs;
                    row["RacecardWindSurgeryFirstRun"] = runner.WindSurgeryFirstRun;
                    row["RacecardHeadgearDescription"] = runner.HeadgearDescription;
                    row["RacecardHeadgearCode"] = runner.HeadgearCode;
                    row["RacecardIsNonRunner"] = runner.IsNonRunner;
                    if (runner.ClothNumber.HasValue)
                    {
                        // The BHA card carries the declared cloth even when the
                        // live flow snapshot has no cloth number.
                        row["SaddleclothNumber"] = runner.ClothNumber.Value;
                    }
                }
            }
        }

        private sealed class LastRunInfo
        {
            public int? TrainerId { get; set; }
            public byte? Age { get; set; }
            public short? OfficialRating { get; set; }
            public byte? WeightLbs { get; set; }
            public string? Headgear { get; set; }
            public string? Medication { get; set; }
            public DateTime RaceDate { get; set; }
        }

        /// <summary>
        /// Chooses the market price used by live features. Before the T-N
        /// cutoff the fresh scrape is the only current observation, so it
        /// must beat stored snapshots; at/after the cutoff the stored anchor
        /// is the aligned price.
        /// </summary>
        internal static decimal? SelectLiveMarketPrice(
            decimal? current,
            decimal? storedAnchor,
            decimal? earliest,
            DateTime? anchorCutoffUtc,
            DateTime nowUtc)
        {
            bool useAnchor = anchorCutoffUtc.HasValue && nowUtc >= anchorCutoffUtc.Value;
            if (useAnchor && storedAnchor.HasValue)
            {
                return storedAnchor;
            }

            if (current.HasValue)
            {
                return current;
            }

            return storedAnchor ?? earliest;
        }

        internal sealed class FlowPriceRange
        {
            public decimal? EarlyPrice { get; set; }
            public decimal? LowPrice { get; set; }
            public decimal? HighPrice { get; set; }
            public decimal? EarliestPrice { get; set; }
            public decimal? AnchorPrice { get; set; }
            public DateTime? AnchorCapturedUtc { get; set; }
            public decimal? MarketPrice { get; set; }
            public decimal? T60Price { get; set; }
            public decimal? T30Price { get; set; }
            public decimal? T15Price { get; set; }
            public decimal? T5Price { get; set; }
        }

        internal static FlowPriceRange? ResolveFlowPriceRange(
            SqlConnection conn,
            RunnerFlow flow,
            DateTime? anchorCutoffUtc,
            DateTime nowUtc,
            DateTime? scheduledOffUtc = null)
        {
            decimal? current = flow.BackPrice1 is > 1m ? flow.BackPrice1 : null;
            if (!TableExists(conn, "dbo.RunnerFlow"))
            {
                return current.HasValue
                    ? new FlowPriceRange
                    {
                        EarlyPrice = current,
                        LowPrice = current,
                        HighPrice = current,
                        EarliestPrice = current,
                        MarketPrice = current
                    }
                    : null;
            }

            const string sql = @"
SELECT
    (SELECT TOP (1) rf.BackPrice1
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
      ORDER BY rf.RunnerFlowId ASC) AS EarlyPrice,
    (SELECT MIN(rf.BackPrice1)
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
        AND (@AnchorCutoffUtc IS NULL OR rf.CapturedUtc <= @AnchorCutoffUtc)) AS LowPrice,
    (SELECT MAX(rf.BackPrice1)
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
        AND (@AnchorCutoffUtc IS NULL OR rf.CapturedUtc <= @AnchorCutoffUtc)) AS HighPrice,
    (SELECT TOP (1) rf.BackPrice1
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
        AND @AnchorCutoffUtc IS NOT NULL
        AND rf.CapturedUtc <= @AnchorCutoffUtc
      ORDER BY rf.CapturedUtc DESC, rf.RunnerFlowId DESC) AS AnchorPrice,
    (SELECT TOP (1) rf.CapturedUtc
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
        AND @AnchorCutoffUtc IS NOT NULL
        AND rf.CapturedUtc <= @AnchorCutoffUtc
      ORDER BY rf.CapturedUtc DESC, rf.RunnerFlowId DESC) AS AnchorCapturedUtc,
    (SELECT TOP (1) rf.BackPrice1
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
      ORDER BY rf.CapturedUtc ASC, rf.RunnerFlowId ASC) AS EarliestPrice,
    (SELECT TOP (1) rf.BackPrice1
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
        AND @ScheduledOffUtc IS NOT NULL
        AND rf.CapturedUtc <= DATEADD(MINUTE, -60, @ScheduledOffUtc)
      ORDER BY rf.CapturedUtc DESC, rf.RunnerFlowId DESC) AS T60Price,
    (SELECT TOP (1) rf.BackPrice1
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
        AND @ScheduledOffUtc IS NOT NULL
        AND rf.CapturedUtc <= DATEADD(MINUTE, -30, @ScheduledOffUtc)
      ORDER BY rf.CapturedUtc DESC, rf.RunnerFlowId DESC) AS T30Price,
    (SELECT TOP (1) rf.BackPrice1
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
        AND @ScheduledOffUtc IS NOT NULL
        AND rf.CapturedUtc <= DATEADD(MINUTE, -15, @ScheduledOffUtc)
      ORDER BY rf.CapturedUtc DESC, rf.RunnerFlowId DESC) AS T15Price,
    (SELECT TOP (1) rf.BackPrice1
       FROM dbo.RunnerFlow rf
      WHERE rf.MarketId = @MarketId
        AND ((@SelectionId IS NOT NULL AND rf.SelectionId = @SelectionId)
             OR (@SelectionId IS NULL AND rf.HorseName = @HorseName))
        AND rf.BackPrice1 > 1
        AND @ScheduledOffUtc IS NOT NULL
        AND rf.CapturedUtc <= DATEADD(MINUTE, -5, @ScheduledOffUtc)
      ORDER BY rf.CapturedUtc DESC, rf.RunnerFlowId DESC) AS T5Price";

            var range = conn.QuerySingleOrDefault<FlowPriceRange>(
                sql,
                new
                {
                    MarketId = flow.MarketId,
                    SelectionId = flow.SelectionId,
                    HorseName = flow.HorseName,
                    AnchorCutoffUtc = anchorCutoffUtc,
                    ScheduledOffUtc = scheduledOffUtc
                });

            decimal? storedAnchor = range?.AnchorPrice is > 1m ? range.AnchorPrice : null;
            DateTime? storedAnchorCaptured = storedAnchor.HasValue ? range?.AnchorCapturedUtc : null;
            decimal? earliest = range?.EarliestPrice is > 1m ? range.EarliestPrice : null;
            decimal? early = range?.EarlyPrice is > 1m ? range.EarlyPrice : current;
            decimal? low = range?.LowPrice is > 1m ? range.LowPrice : current;
            decimal? high = range?.HighPrice is > 1m ? range.HighPrice : current;
            if (current.HasValue)
            {
                low = !low.HasValue || current.Value < low.Value ? current : low;
                high = !high.HasValue || current.Value > high.Value ? current : high;
            }

            // The T-N anchor only exists once the cutoff has passed. Before
            // that point the latest stored snapshot is just an earlier quote,
            // not an anchor, and preferring it over the fresh scrape makes
            // live features stale. Use the current quote until T-N, then use
            // the stored anchor (or the current quote if no anchor exists).
            bool useAnchor = anchorCutoffUtc.HasValue && nowUtc >= anchorCutoffUtc.Value;
            decimal? anchor = useAnchor ? storedAnchor : null;
            DateTime? anchorCaptured = anchor.HasValue ? storedAnchorCaptured : null;
            decimal? marketPrice = SelectLiveMarketPrice(current, storedAnchor, earliest, anchorCutoffUtc, nowUtc);
            if (!marketPrice.HasValue &&
                !early.HasValue &&
                !low.HasValue &&
                !high.HasValue)
            {
                return null;
            }

            return new FlowPriceRange
            {
                EarlyPrice = early,
                LowPrice = low,
                HighPrice = high,
                EarliestPrice = earliest,
                AnchorPrice = anchor,
                AnchorCapturedUtc = anchorCaptured,
                MarketPrice = marketPrice,
                T60Price = range?.T60Price is > 1m ? range.T60Price : null,
                T30Price = range?.T30Price is > 1m ? range.T30Price : null,
                T15Price = range?.T15Price is > 1m ? range.T15Price : null,
                T5Price = range?.T5Price is > 1m ? range.T5Price : null
            };
        }

        /// <summary>
        /// Converts the local race date and scheduled off time to a UTC cutoff
        /// of T-N. The course time zone is used when known; otherwise the
        /// process time zone is the best available approximation for the
        /// locally displayed racecard time.
        /// </summary>
        private static DateTime? ResolveMarketAnchorCutoffUtc(
            UpcomingRace upcoming,
            string? courseTimeZoneId,
            int marketAnchorMinutes)
        {
            if (!upcoming.ScheduledOff.HasValue)
            {
                return null;
            }

            var localOff = DateTime.SpecifyKind(
                upcoming.RaceDate.Date + upcoming.ScheduledOff.Value,
                DateTimeKind.Unspecified);
            var timeZone = ResolveTimeZone(courseTimeZoneId) ?? TimeZoneInfo.Local;
            DateTime offUtc;
            try
            {
                offUtc = TimeZoneInfo.ConvertTimeToUtc(localOff, timeZone);
            }
            catch (ArgumentException)
            {
                offUtc = DateTime.SpecifyKind(localOff, DateTimeKind.Utc);
            }

            return offUtc.AddMinutes(-Math.Max(0, marketAnchorMinutes));
        }

        private static TimeZoneInfo? ResolveTimeZone(string? timeZoneId)
        {
            if (string.IsNullOrWhiteSpace(timeZoneId))
            {
                return null;
            }

            if (TimeZoneInfo.TryFindSystemTimeZoneById(timeZoneId, out var timeZone))
            {
                return timeZone;
            }

            // Windows installations without ICU only understand Windows IDs.
            if (timeZoneId.Equals("Europe/London", StringComparison.OrdinalIgnoreCase) ||
                timeZoneId.Equals("Europe/Dublin", StringComparison.OrdinalIgnoreCase))
            {
                if (TimeZoneInfo.TryFindSystemTimeZoneById("GMT Standard Time", out timeZone))
                {
                    return timeZone;
                }
            }

            return null;
        }

        private sealed class PedigreeLookup
        {
            public int HorseId { get; set; }
            public string? SireName { get; set; }
            public string? DamName { get; set; }
            public string? DamSireName { get; set; }
            public int? SourceHorseId { get; set; }
            public string? SourceSlug { get; set; }
        }

        private PedigreeLookup? ResolvePedigreeInfo(
            SqlConnection conn,
            int horseId,
            string horseName)
        {
            if (horseId <= 0 || !TableExists(conn, "dbo.HorsePedigree"))
            {
                return null;
            }

            const string sql = @"
SELECT HorseId, SireName, DamName, DamSireName, SourceHorseId, SourceSlug
FROM dbo.HorsePedigree
WHERE HorseId = @HorseId";
            var existing = conn.QueryFirstOrDefault<PedigreeLookup>(sql, new { HorseId = horseId });
            if (existing is not null)
            {
                return existing;
            }

            var fetched = TryFetchPedigreeFromRacingTv(horseId, horseName);
            if (fetched is null)
            {
                return null;
            }

            return new PedigreeLookup
            {
                HorseId = fetched.HorseId,
                SireName = fetched.SireName,
                DamName = fetched.DamName,
                DamSireName = fetched.DamSireName,
                SourceHorseId = fetched.SourceHorseId,
                SourceSlug = fetched.SourceSlug
            };
        }

        private static LastRunInfo? ResolveLastRunInfo(
            SqlConnection conn,
            int horseId,
            DateTime raceDate)
        {
            const string sql = @"
SELECT TOP (1) rr.TrainerId, rr.Age, rr.OfficialRating, rr.WeightLbs,
       rr.Headgear, rr.Medication, r.RaceDate
FROM dbo.RunnerResult rr
JOIN dbo.Race r ON r.RaceId = rr.RaceId
WHERE rr.HorseId = @HorseId
  AND r.RaceDate < @RaceDate
ORDER BY r.RaceDate DESC, rr.RunnerResultId DESC";

            return conn.QueryFirstOrDefault<LastRunInfo>(
                sql,
                new { HorseId = horseId, RaceDate = raceDate.Date });
        }

        private (int CourseId, string? CourseName, string? Country, string? TimeZoneId) ResolveCourse(
            SqlConnection conn,
            UpcomingRace upcoming)
        {
            if (!string.IsNullOrWhiteSpace(upcoming.VenueName))
            {
                const string exactSql = "SELECT TOP (1) CourseId, Name, Country, TimeZoneId FROM Course WHERE Name = @Name ORDER BY CourseId";
                var exact = conn.QuerySingleOrDefault<(int CourseId, string Name, string? Country, string? TimeZoneId)?>(
                    exactSql,
                    new { Name = upcoming.VenueName });
                if (exact.HasValue)
                {
                    return (exact.Value.CourseId, exact.Value.Name, exact.Value.Country, exact.Value.TimeZoneId);
                }

                const string courseSql = "SELECT CourseId, Name, Country, TimeZoneId FROM Course";
                var allCourses = conn.Query<(int CourseId, string Name, string? Country, string? TimeZoneId)>(courseSql).ToList();
                var normalizedVenue = NormalizeLookupKey(upcoming.VenueName);
                (int CourseId, string Name, string? Country, string? TimeZoneId)? best = null;
                int bestScore = int.MaxValue;
                foreach (var course in allCourses)
                {
                    var candidate = NormalizeLookupKey(course.Name);
                    int score;
                    if (candidate == normalizedVenue)
                    {
                        score = -3;
                    }
                    else if (!string.IsNullOrEmpty(candidate) &&
                             (candidate.Contains(normalizedVenue) || normalizedVenue.Contains(candidate)))
                    {
                        score = -1;
                    }
                    else
                    {
                        // A non-match must not silently resolve to another
                        // course: that feeds wrong draw/weather/history
                        // features for an unknown venue.
                        continue;
                    }

                    if (score < bestScore || (score == bestScore && (!best.HasValue || course.CourseId < best.Value.CourseId)))
                    {
                        best = course;
                        bestScore = score;
                    }
                }

                if (best.HasValue)
                {
                    return (best.Value.CourseId, best.Value.Name, best.Value.Country, best.Value.TimeZoneId);
                }
            }
            Console.WriteLine($"\t\tNo match found in Course.Name for venue '{upcoming.VenueName ?? "<null>"}'; using synthetic course metadata.");
            int syntheticCourseId = GenerateSyntheticId("course:" + (upcoming.VenueName ?? upcoming.MarketId ?? string.Empty));
            return (syntheticCourseId, upcoming.VenueName, upcoming.VenueCountry, null);
        }

        private int ResolveHorseId(SqlConnection conn, string horseName)
        {
            const string exactSql = "SELECT TOP (1) HorseId FROM Horse WHERE Name = @Name ORDER BY HorseId";
            var existing = conn.QuerySingleOrDefault<int?>(exactSql, new { Name = horseName });
            if (existing.HasValue)
            {
                return existing.Value;
            }

            var normalized = FeatureText.NormalizeHorseName(horseName);
            if (string.IsNullOrEmpty(normalized))
            {
                return GenerateSyntheticId("horse:" + horseName);
            }

            var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var patterns = new List<string>();
            if (tokens.Length > 0)
            {
                patterns.Add(tokens[0] + "%");
            }
            if (tokens.Length > 1)
            {
                patterns.Add("%" + tokens[^1] + "%");
            }

            const string candidateSql = "SELECT HorseId, Name FROM Horse WHERE Name LIKE @Pattern";
            foreach (var pattern in patterns.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var candidates = conn.Query<(int HorseId, string Name)>(candidateSql, new { Pattern = pattern }).ToList();
                var matches = candidates
                    .Where(c => FeatureText.NormalizeHorseName(c.Name) == normalized)
                    .Select(c => c.HorseId)
                    .Distinct()
                    .OrderBy(id => id)
                    .ToList();

                if (matches.Count > 0)
                {
                    return matches[0];
                }
            }

            Console.WriteLine($"\t\tNo normalized match found in Horse.Name for '{horseName}'; using synthetic horse identifier.");
            return GenerateSyntheticId("horse:" + normalized);
        }

        private int? ResolveJockeyId(SqlConnection conn, string jockeyName)
        {
            const string exactSql = "SELECT TOP (1) JockeyId FROM Jockey WHERE Name = @Name ORDER BY JockeyId";
            var existing = conn.QuerySingleOrDefault<int?>(exactSql, new { Name = jockeyName });
            if (existing.HasValue)
            {
                return existing.Value;
            }

            var normalized = FeatureText.NormalizeHorseName(jockeyName);
            if (string.IsNullOrEmpty(normalized))
            {
                return null;
            }

            var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0)
            {
                return null;
            }

            var surname = tokens[^1];
            const string candidateSql = "SELECT JockeyId, Name FROM Jockey WHERE Name LIKE @Pattern";
            var candidates = conn
                .Query<(int JockeyId, string Name)>(candidateSql, new { Pattern = "%" + surname + "%" })
                .ToList();

            var matches = candidates
                .Where(c =>
                {
                    var candidate = FeatureText.NormalizeHorseName(c.Name);
                    return candidate == normalized ||
                           candidate.EndsWith(" " + surname, StringComparison.Ordinal);
                })
                .Select(c => c.JockeyId)
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Count > 1)
            {
                Console.WriteLine($"\t\tAmbiguous Jockey.Name match for '{jockeyName}'; jockey history will be unavailable.");
                return null;
            }

            Console.WriteLine($"\t\tNo normalized match found in Jockey.Name for '{jockeyName}'; jockey history will be unavailable.");
            return null;
        }

        private static int GenerateSyntheticId(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return int.MaxValue;
            }

            unchecked
            {
                int hash = 17;
                hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(value.Trim());
                return 0x60000000 | (hash & 0x0FFFFFFF);
            }
        }

        private static string NormalizeLookupKey(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var lower = value.Trim().ToLowerInvariant();
            lower = System.Text.RegularExpressions.Regex.Replace(lower, "[^a-z0-9]+", " ");
            lower = System.Text.RegularExpressions.Regex.Replace(lower, "\\s+", " ").Trim();
            return lower;
        }
    }
}
