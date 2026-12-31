using Dapper;
using Microsoft.Data.SqlClient;
using System;
using System.Collections.Generic;
using System.Data.SqlTypes;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using static HorseRacingML.ML.HyperparameterTrainer.TrainingDataset;
using static HorseRacingML.ML.HyperparameterTrainer.TrainingDataset.PreparedDataset;

namespace HorseRacingML.ML
{
    public partial class HyperparameterTrainer
    {
        public class TrainingDataset
        {
            public TrainingDataset(
                List<RaceExample> trainingRaces,
                List<RaceExample> validationRaces,
                List<string> featureKeys,
                Dictionary<string, int> featureDimensions,
                Dictionary<string, Dictionary<string, int>> stringMaps,
                NormalizationParameters normalization,
                int[]? featureIndices = null)
            {
                TrainingRaces = trainingRaces ?? throw new ArgumentNullException(nameof(trainingRaces));
                ValidationRaces = validationRaces ?? throw new ArgumentNullException(nameof(validationRaces));
                FeatureKeys = featureKeys ?? throw new ArgumentNullException(nameof(featureKeys));
                FeatureDimensions = featureDimensions ?? throw new ArgumentNullException(nameof(featureDimensions));
                StringMaps = stringMaps ?? throw new ArgumentNullException(nameof(stringMaps));
                Normalization = normalization ?? throw new ArgumentNullException(nameof(normalization));

                Races = TrainingRaces.Concat(ValidationRaces).ToList();
                FeatureCount = featureDimensions.Values.Sum();
                if (featureIndices is not null && featureIndices.Length != FeatureCount)
                {
                    throw new ArgumentException(
                        "The feature projection must contain one source offset per encoded dimension.",
                        nameof(featureIndices));
                }

                FeatureIndices = featureIndices;
            }

            public List<RaceExample> TrainingRaces { get; }
            public List<RaceExample> ValidationRaces { get; }
            public List<RaceExample> Races { get; }
            public List<string> FeatureKeys { get; }
            public Dictionary<string, int> FeatureDimensions { get; }
            public Dictionary<string, Dictionary<string, int>> StringMaps { get; }
            public NormalizationParameters Normalization { get; }
            public int FeatureCount { get; }
            /// <summary>
            /// Optional target-to-source column map for a zero-copy feature
            /// projection. When null, the runner vectors already match the
            /// data set schema.
            /// </summary>
            public int[]? FeatureIndices { get; }
            public int RowCount => Races.Sum(r => r.Runners.Count);
            public int TrainingRowCount => TrainingRaces.Sum(r => r.Runners.Count);
            public int ValidationRowCount => ValidationRaces.Sum(r => r.Runners.Count);

            public class PreparedDataset
            {
                public PreparedDataset(List<PreparedRace> races)
                {
                    Races = races ?? throw new ArgumentNullException(nameof(races));
                }

                public List<PreparedRace> Races { get; }
                public IEnumerable<Dictionary<string, object?>> Rows => Races.SelectMany(r => r.Rows);
                public int RowCount => Races.Sum(r => r.Rows.Count);

                internal static bool TryGetRequiredInt32(Dictionary<string, object?> row, string key, out int result)
                {
                    if (row.TryGetValue(key, out var value) &&
                        value is not null &&
                        TryConvertToInt32(value, out result))
                    {
                        return true;
                    }

                    result = 0;
                    return false;
                }

                public static HashSet<string> LoadColumnNames(SqlConnection conn, string tableName)
                {
                    if (conn is null)
                        throw new ArgumentNullException(nameof(conn));
                    if (string.IsNullOrWhiteSpace(tableName))
                        throw new ArgumentException("Table name must be provided.", nameof(tableName));

                    var columns = conn.Query<string>(
                        @"SELECT COLUMN_NAME
                  FROM INFORMATION_SCHEMA.COLUMNS
                  WHERE TABLE_NAME = @TableName",
                        new { TableName = tableName });

                    return new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
                }

                internal static int GetRequiredInt32(Dictionary<string, object?> row, string key)
                {
                    if (!row.TryGetValue(key, out var value) || value is null)
                    {
                        throw new InvalidOperationException($"Missing required column '{key}'.");
                    }

                    if (TryConvertToInt32(value, out var result))
                    {
                        return result;
                    }

                    string typeName = value.GetType().FullName ?? value.GetType().Name;
                    string displayValue = value switch
                    {
                        byte[] bytes => $"0x{BitConverter.ToString(bytes).Replace("-", string.Empty)}",
                        _ => value.ToString() ?? string.Empty
                    };

                    throw new FormatException($"Column '{key}' with value '{displayValue}' of type '{typeName}' could not be converted to Int32.");
                }

                internal static bool TryConvertToInt32(object? value, out int result)
                {
                    switch (value)
                    {
                        case null:
                            result = 0;
                            return false;
                        case int i:
                            result = i;
                            return true;
                        case long l when l >= int.MinValue && l <= int.MaxValue:
                            result = (int)l;
                            return true;
                        case short s:
                            result = s;
                            return true;
                        case sbyte sb:
                            result = sb;
                            return true;
                        case byte b:
                            result = b;
                            return true;
                        case ushort us:
                            result = us;
                            return true;
                        case uint ui when ui <= int.MaxValue:
                            result = (int)ui;
                            return true;
                        case decimal dec when dec >= int.MinValue && dec <= int.MaxValue:
                            result = (int)dec;
                            return true;
                        case double dbl when dbl >= int.MinValue && dbl <= int.MaxValue:
                            result = (int)dbl;
                            return true;
                        case float fl when fl >= int.MinValue && fl <= int.MaxValue:
                            result = (int)fl;
                            return true;
                        case SqlInt32 sqlInt when !sqlInt.IsNull:
                            result = sqlInt.Value;
                            return true;
                        case SqlInt16 sqlShort when !sqlShort.IsNull:
                            result = sqlShort.Value;
                            return true;
                        case SqlInt64 sqlLong when !sqlLong.IsNull && sqlLong.Value >= int.MinValue && sqlLong.Value <= int.MaxValue:
                            result = (int)sqlLong.Value;
                            return true;
                        case SqlDecimal sqlDecimal when !sqlDecimal.IsNull && sqlDecimal.Value >= int.MinValue && sqlDecimal.Value <= int.MaxValue:
                            result = decimal.ToInt32(sqlDecimal.Value);
                            return true;
                        case SqlDouble sqlDouble when !sqlDouble.IsNull && sqlDouble.Value >= int.MinValue && sqlDouble.Value <= int.MaxValue:
                            result = (int)sqlDouble.Value;
                            return true;
                        case SqlSingle sqlSingle when !sqlSingle.IsNull && sqlSingle.Value >= int.MinValue && sqlSingle.Value <= int.MaxValue:
                            result = (int)sqlSingle.Value;
                            return true;
                        case SqlMoney sqlMoney when !sqlMoney.IsNull && sqlMoney.Value >= int.MinValue && sqlMoney.Value <= int.MaxValue:
                            result = (int)sqlMoney.Value;
                            return true;
                        case SqlByte sqlByte when !sqlByte.IsNull:
                            result = sqlByte.Value;
                            return true;
                        case SqlBoolean sqlBool when !sqlBool.IsNull:
                            result = sqlBool.Value ? 1 : 0;
                            return true;
                        case SqlString sqlString when !sqlString.IsNull:
                            return TryConvertToInt32(sqlString.Value, out result);
                        case SqlChars sqlChars when !sqlChars.IsNull:
                            return TryConvertToInt32(sqlChars.Value is null ? null : new string(sqlChars.Value), out result);
                        case SqlBinary sqlBinary when !sqlBinary.IsNull:
                            return TryConvertFromBytes(sqlBinary.Value, out result);
                        case SqlBytes sqlBytes when !sqlBytes.IsNull:
                            return TryConvertFromBytes(sqlBytes.Value, out result);
                        case string str:
                            if (int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
                            {
                                return true;
                            }
                            if (int.TryParse(str, NumberStyles.Integer, CultureInfo.CurrentCulture, out result))
                            {
                                return true;
                            }

                            string trimmed = str.Trim();
                            if (trimmed.Length > 0)
                            {
                                var filtered = new string(trimmed.Where(c => char.IsDigit(c) || c == '-' || c == '+').ToArray());
                                if (!string.IsNullOrWhiteSpace(filtered) &&
                                    int.TryParse(filtered, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
                                {
                                    return true;
                                }

                                if (TryConvertFromBytes(Encoding.Unicode.GetBytes(trimmed), out result))
                                {
                                    return true;
                                }
                            }
                            break;
                        case byte[] bytes:
                            if (TryConvertFromBytes(bytes, out result))
                            {
                                return true;
                            }
                            break;
                        case ReadOnlyMemory<byte> memory:
                            if (TryConvertFromBytes(memory.Span, out result))
                            {
                                return true;
                            }
                            break;
                        case IConvertible convertible:
                            try
                            {
                                result = convertible.ToInt32(CultureInfo.InvariantCulture);
                                return true;
                            }
                            catch
                            {
                                break;
                            }
                    }

                    result = 0;
                    return false;
                }

                private static bool TryConvertFromBytes(byte[]? bytes, out int value)
                {
                    if (bytes is null)
                    {
                        value = 0;
                        return false;
                    }

                    return TryConvertFromBytes(bytes.AsSpan(), out value);
                }

                private static bool TryConvertFromBytes(ReadOnlySpan<byte> bytes, out int value)
                {
                    if (bytes.IsEmpty)
                    {
                        value = 0;
                        return false;
                    }

                    string asString = Encoding.UTF8.GetString(bytes).Trim('\0', ' ', '\t', '\r', '\n');
                    if (asString.Length > 0)
                    {
                        if (int.TryParse(asString, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ||
                            int.TryParse(asString, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
                        {
                            return true;
                        }
                    }

                    if (bytes.Length <= 4)
                    {
                        var padded = new byte[4];
                        bytes.CopyTo(padded);
                        value = BitConverter.ToInt32(padded, 0);
                        return true;
                    }

                    value = 0;
                    return false;
                }

                public class PreparedRace
                {
                    public PreparedRace(int raceId, List<Dictionary<string, object?>> rows)
                    {
                        RaceId = raceId;
                        Rows = rows;
                    }

                    public int RaceId { get; }
                    public List<Dictionary<string, object?>> Rows { get; }
                    public List<Dictionary<string, object?>> Runners => Rows;
                }
            }
        }

        public class RaceExample
        {
            public RaceExample(
                int raceId,
                DateTime raceDate,
                List<RunnerExample> runners,
                string? raceType = null,
                string? surface = null,
                int raceClass = 0)
            {
                RaceId = raceId;
                RaceDate = raceDate;
                Runners = runners;
                RaceType = raceType;
                Surface = surface;
                RaceClass = raceClass;
            }

            public int RaceId { get; }
            public DateTime RaceDate { get; }
            public List<RunnerExample> Runners { get; }
            public string? RaceType { get; }
            public string? Surface { get; }
            public int RaceClass { get; }
        }

        public class RunnerExample
        {
            public RunnerExample(
                int raceId,
                float[] features,
                float label,
                int? horseId,
                string? horseName,
                decimal? startingPriceDecimal,
                float marketLogit = 0f,
                bool hasMarketPrice = false,
                float marketProbability = 0f,
                float marketLogProbability = 0f,
                int? finishPosition = null,
                int fieldSize = 0,
                decimal? betfairSp = null,
                decimal? betfairLastTradedPrice = null,
                bool hasPriorOverseasForm = false,
                int domesticCareerStarts = 0)
            {
                RaceId = raceId;
                Features = features;
                Label = label;
                HorseId = horseId;
                HorseName = horseName;
                StartingPriceDecimal = startingPriceDecimal;
                BetfairSp = betfairSp;
                BetfairLastTradedPrice = betfairLastTradedPrice;
                HasPriorOverseasForm = hasPriorOverseasForm;
                DomesticCareerStarts = domesticCareerStarts;
                MarketLogit = marketLogit;
                HasMarketPrice = hasMarketPrice;
                MarketProbability = marketProbability;
                MarketLogProbability = marketLogProbability;
                FinishPosition = finishPosition;
                FieldSize = fieldSize;

                // Normalise the finishing position to [0, 1] with the winner at 1
                // and the last finisher at 0. The auxiliary finish head predicts
                // this score, so it learns to separate the whole field rather than
                // only the winner. Non-finishers (unseated, pulled up, etc.) and
                // inconsistent positions stay masked out of that loss.
                if (finishPosition.HasValue &&
                    fieldSize > 0 &&
                    finishPosition.Value >= 1 &&
                    finishPosition.Value <= fieldSize)
                {
                    HasFinishTarget = true;
                    FinishTarget = fieldSize == 1
                        ? 1f
                        : (float)(fieldSize - finishPosition.Value) / (fieldSize - 1);
                }
            }

            public int RaceId { get; }
            public float[] Features { get; }
            public float Label { get; }
            public int? HorseId { get; }
            public string? HorseName { get; }
            public decimal? StartingPriceDecimal { get; }
            /// <summary>
            /// Betfair starting price, or null when the market has no BSP.
            /// Stored separately from the industry SP so the simulator can
            /// model exchange execution and closing-line value.
            /// </summary>
            public decimal? BetfairSp { get; }
            /// <summary>
            /// Last traded price before the off, or null when unavailable.
            /// </summary>
            public decimal? BetfairLastTradedPrice { get; }
            /// <summary>
            /// Official finishing position, or null for a non-finisher / missing
            /// result. Only used by the auxiliary finish loss.
            /// </summary>
            public int? FinishPosition { get; }
            /// <summary>
            /// Number of declared runners in the race. Used to normalise the
            /// finishing position to the [0, 1] target space.
            /// </summary>
            public int FieldSize { get; }
            /// <summary>
            /// Normalised finish target: 1 for the winner, 0 for the last
            /// finisher. Meaningful only when <see cref="HasFinishTarget"/> is true.
            /// </summary>
            public float FinishTarget { get; }
            /// <summary>
            /// True when a valid finishing position was available. Rows without a
            /// finish are excluded from the auxiliary finish loss.
            /// </summary>
            public bool HasFinishTarget { get; }
            /// <summary>
            /// No-vig market log-odds known before the off. Used as an additive
            /// offset so the network only has to learn the residual edge over
            /// the market rather than reproducing the price from scratch.
            /// </summary>
            public float MarketLogit { get; }
            /// <summary>
            /// No-vig market probability for this runner, or 0 when the runner
            /// had no usable pre-off price. This is the probability space used
            /// by the market blend and the fair market baseline.
            /// </summary>
            public float MarketProbability { get; }
            /// <summary>
            /// Per-race centred log market probability used as the RaceSoftmax
            /// prior. Missing-price runners receive the mean log-probability of
            /// the priced runners (a neutral runner) rather than 0, which would
            /// be equivalent to giving them a 50% win chance.
            /// </summary>
            public float MarketLogProbability { get; }
            /// <summary>
            /// True when the runner had a usable pre-off price. Used to report
            /// deployment-relevant metrics on the priced subset separately from
            /// full-field metrics that include missing-market runners.
            /// </summary>
            public bool HasMarketPrice { get; }
            /// <summary>
            /// True when at least one imported overseas past-performance run
            /// existed strictly before this race. Used only for subset
            /// evaluation, never as a model feature by itself.
            /// </summary>
            public bool HasPriorOverseasForm { get; }
            /// <summary>
            /// Number of prior UK/Irish starts in the rolling feature history
            /// before this race. Used to evaluate sparse-history subsets.
            /// </summary>
            public int DomesticCareerStarts { get; }
        }

        private sealed class DatasetFeatureMetadata
        {
            public DatasetFeatureMetadata(
                List<string> featureKeys,
                Dictionary<string, int> featureDimensions,
                Dictionary<string, Dictionary<string, int>> stringMaps)
            {
                FeatureKeys = featureKeys;
                FeatureDimensions = featureDimensions;
                StringMaps = stringMaps;
                FeatureCount = featureDimensions.Values.Sum();
            }

            public List<string> FeatureKeys { get; }
            public Dictionary<string, int> FeatureDimensions { get; }
            public Dictionary<string, Dictionary<string, int>> StringMaps { get; }
            public int FeatureCount { get; }
        }

        private static bool TryConvertFromBytes(byte[]? bytes, out int value)
        {
            if (bytes is null)
            {
                value = 0;
                return false;
            }

            return TryConvertFromBytes(bytes.AsSpan(), out value);
        }

        private static bool TryConvertFromBytes(ReadOnlySpan<byte> bytes, out int value)
        {
            if (bytes.IsEmpty)
            {
                value = 0;
                return false;
            }

            string asString = Encoding.UTF8.GetString(bytes).Trim('\0', ' ', '\t', '\r', '\n');
            if (asString.Length > 0)
            {
                if (int.TryParse(asString, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ||
                    int.TryParse(asString, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
                {
                    return true;
                }
            }

            if (bytes.Length <= 4)
            {
                var padded = new byte[4];
                bytes.CopyTo(padded);
                value = BitConverter.ToInt32(padded, 0);
                return true;
            }

            value = 0;
            return false;
        }

        /// <summary>
        /// Writes one encoded feature directly into the destination vector. The
        /// previous implementation allocated a temporary array per key and copied
        /// it, producing tens of millions of short-lived arrays per full dataset.
        /// </summary>
        private static void EncodeFeatureInto(
            string key,
            object? value,
            int dim,
            IDictionary<string, Dictionary<string, int>> stringMaps,
            float[] destination,
            int offset)
        {
            int baseDim = stringMaps.TryGetValue(key, out var map)
                ? map.Count
                : 1;
            bool hasMissingIndicator = dim > baseDim;

            if (value == null)
            {
                if (hasMissingIndicator)
                {
                    destination[offset + baseDim] = 1f;
                }
                return;
            }

            switch (value)
            {
                case DateTime dt:
                    destination[offset] = (float)(dt - BaseDate).TotalDays;
                    return;
                case TimeSpan ts:
                    destination[offset] = (float)ts.TotalSeconds;
                    return;
                case string s:
                    EncodeStringInto(key, s, baseDim, stringMaps, destination, offset);
                    return;
                case bool b:
                    destination[offset] = b ? 1f : 0f;
                    return;
                default:
                    float number = Convert.ToSingle(value);
                    if (Math.Abs(number) > 1_000_000f)
                    {
                        number /= 1_000_000f;
                    }
                    destination[offset] = number;
                    return;
            }
        }

        private static void EncodeStringInto(
            string key,
            string value,
            int baseDim,
            IDictionary<string, Dictionary<string, int>> stringMaps,
            float[] destination,
            int offset)
        {
            var normalized = FeatureText.NormalizeFeatureString(key, value);

            if (stringMaps.TryGetValue(key, out var map) && map.TryGetValue(normalized, out var index))
            {
                destination[offset + index] = 1f;
            }
            else
            {
                // Reserve the last index for unknown categories.
                destination[offset + baseDim - 1] = 1f;
            }
        }

        private static readonly HashSet<string> ExcludedFeatureKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "FinishPos", "RaceId", "HorseId", "CourseId", "TrainerId", "JockeyId",
            "OutcomeCode", "DistanceBeatenText", "DistanceBeatenLengths", "DistanceBeatenKnown",
            "RainRaceDayMm",
            "SP_Fraction", "SP_Decimal", "OpeningFraction", "TouchedHighFraction", "TouchedLowFraction",
            "MarketDecimalOdds", "MarketMoveEarlyPrice", "MarketMoveLowPrice", "MarketMoveHighPrice",
            "BetfairSelectionId", "BetfairSP", "BetfairPreOffHigh", "BetfairPreOffLow",
            "BetfairLastTradedPrice", "BetfairProjectedSP",
            "MarketAnchorPrice", "MarketAnchorCapturedUtc", "MarketPriceSourceCode",
            "BetfairTotalMatched",
            "BetfairMarketId", "BetfairMarketName", "BetfairBspReconciled",
            "HorseName", "JockeyName", "TrainerName", "Title", "RaceMonth", "RaceDayOfWeek", "Season",
            "ActualOff", "ScheduledOff", "RaceDate", "CourseName", "CourseCountry", "CourseTimeZoneId", "DistanceText", "Status",
            "WeightText", "FavTag", "SaddleclothNumber", "Purse",
            "Comment", "EarlyPosition", "HeldUp", "Keen", "SlowStart",
            "CurrentSectionalCount", "CurrentSectionalLast1FSeconds", "CurrentSectionalLast2FSeconds",
            "CurrentSectionalLast3FSeconds", "CurrentSectionalLast1FPercentile",
            "CurrentSectionalLast2FPercentile", "CurrentSectionalLast3FPercentile",
            "CurrentSectionalEarlyPositionNorm", "CurrentSectionalClosingPositionNorm",
            "CurrentSectionalPaceStyle", "CurrentSectionalFinishSpeedPct",
            "CurrentSectionalTimeIndexScore", "CurrentSectionalMeetingAverageTimeIndex",
            "CurrentSectionalWinTimeVsPar", "SireName", "DamName", "DamSireName",
            "SourceHorseId", "SourceSlug",
            "RunStyleTroubleInRunning", "RunStyleJumpError"
        };

        private sealed class FeatureAccumulator
        {
            public bool HasMissing;
            public object? Sample;
            public HashSet<string>? DistinctStrings;
        }

        /// <summary>
        /// Builds the feature schema incrementally, one runner row at a time.
        /// The previous implementation kept every dictionary row in memory just
        /// to discover the keys and category values; this accumulator lets the
        /// caller throw each race away as soon as it has been observed.
        /// </summary>
        private sealed class FeatureMetadataAccumulator
        {
            private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, FeatureAccumulator> _accumulators =
                new(StringComparer.OrdinalIgnoreCase);
            private readonly bool _marketBlind;
            private readonly FeatureBlocks _featureBlocks;
            private int _rowCount;

            public FeatureMetadataAccumulator(bool marketBlind, FeatureBlocks featureBlocks)
            {
                _marketBlind = marketBlind;
                _featureBlocks = featureBlocks;
            }

            public void ObserveRow(Dictionary<string, object?> row)
            {
                if (row is null)
                    throw new ArgumentNullException(nameof(row));

                foreach (var key in row.Keys)
                {
                    if (ExcludedFeatureKeys.Contains(key) ||
                        !IsFeatureEnabled(key, _featureBlocks) ||
                        (_marketBlind && IsMarketDerivedFeature(key)))
                    {
                        continue;
                    }

                    if (_keys.Add(key))
                    {
                        var accumulator = new FeatureAccumulator();
                        // A key first seen after the first row was absent from
                        // every earlier row, so it needs a missing indicator.
                        accumulator.HasMissing = _rowCount > 0;
                        _accumulators[key] = accumulator;
                    }
                }

                foreach (var key in _keys)
                {
                    var accumulator = _accumulators[key];
                    if (row.TryGetValue(key, out var value) && value is not null)
                    {
                        accumulator.Sample ??= value;
                        if (accumulator.Sample is string)
                        {
                            accumulator.DistinctStrings ??= new HashSet<string>(StringComparer.Ordinal);
                            var text = value as string ?? value.ToString() ?? string.Empty;
                            accumulator.DistinctStrings.Add(FeatureText.NormalizeFeatureString(key, text));
                        }
                    }
                    else
                    {
                        accumulator.HasMissing = true;
                    }
                }

                _rowCount++;
            }

            public DatasetFeatureMetadata Build()
            {
                var featureDims = new Dictionary<string, int>();
                var stringMaps = new Dictionary<string, Dictionary<string, int>>();
                foreach (var key in _keys)
                {
                    var accumulator = _accumulators[key];
                    if (accumulator.Sample is null)
                    {
                        continue;
                    }

                    int baseDim;
                    if (accumulator.Sample is string)
                    {
                        var distinct = accumulator.DistinctStrings?.ToList() ?? new List<string>();
                        var map = new Dictionary<string, int>(StringComparer.Ordinal);
                        for (int i = 0; i < distinct.Count; i++)
                        {
                            map[distinct[i]] = i;
                        }
                        map["__unknown__"] = distinct.Count;
                        stringMaps[key] = map;
                        baseDim = map.Count;
                    }
                    else
                    {
                        baseDim = 1;
                    }

                    featureDims[key] = (key == "DaysSinceLastWin" || key == "RacesSinceLastWin")
                        ? baseDim // presence handled by HasLastWin
                        : baseDim + (accumulator.HasMissing ? 1 : 0);
                }

                AddFixedFeatureDimensions(featureDims, _marketBlind, _featureBlocks);
                var featureKeys = featureDims.Keys.ToList();

                return new DatasetFeatureMetadata(featureKeys, featureDims, stringMaps);
            }
        }

        private static bool IsMarketDerivedFeature(string key)
        {
            return key.StartsWith("Market", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("Betfair", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(key, "IsFavourite", StringComparison.OrdinalIgnoreCase);
        }

        private static void AddFixedFeatureDimensions(
            Dictionary<string, int> featureDims,
            bool marketBlind,
            FeatureBlocks featureBlocks)
        {
            bool enablePaceFeatures = featureBlocks.HasFlag(FeatureBlocks.Pace) ||
                                      featureBlocks.HasFlag(FeatureBlocks.PaceScenario);
            featureDims["HasLastWin"] = 1;

            featureDims["TimeOfDaySin"] = 1;
            featureDims["TimeOfDayCos"] = 1;
            featureDims["DistanceChangeFromLast"] = 1;
            featureDims["DistanceRatioFromAverage"] = 1;
            featureDims["CareerStarts"] = 1;
            featureDims["LifetimeWinRate"] = 1;
            featureDims["DrawBias"] = 1;

            // History presence and sample-size features. A smoothed rate alone
            // cannot distinguish "no data" from "average", so the model needs
            // both the rate and the number of observations behind it.
            featureDims["HasHistory"] = 1;
            featureDims["IsFirstStart"] = 1;
            featureDims["HasSpeedHistory"] = 1;
            featureDims["HasRatingHistory"] = 1;
            featureDims["KnownSpeedHistoryStarts"] = 1;
            featureDims["KnownRatingHistoryStarts"] = 1;
            featureDims["KnownWeightHistoryStarts"] = 1;
            featureDims["HasJockey"] = 1;
            featureDims["ClassStarts"] = 1;
            featureDims["GoingStarts"] = 1;
            featureDims["SurfaceStarts"] = 1;
            featureDims["CourseStarts"] = 1;
            featureDims["DistanceBucketStarts"] = 1;
            featureDims["GoingCourseStarts"] = 1;
            featureDims["GoingDistanceStarts"] = 1;
            featureDims["AgeRestrictionStarts"] = 1;
            featureDims["JockeyClassStarts"] = 1;
            featureDims["JockeySurfaceStarts"] = 1;
            featureDims["JockeyGoingStarts"] = 1;
            featureDims["JockeyDistanceBucketStarts"] = 1;
            featureDims["JockeyCourseStarts"] = 1;
            featureDims["JockeyGoingDistanceStarts"] = 1;

            // Within-race comparison features. A pointwise MLP otherwise has
            // to learn runner-vs-runner comparisons from absolute values.
            featureDims["RunnerCountInv"] = 1;
            if (!marketBlind)
            {
                featureDims["MarketProbRank"] = 1;
                featureDims["IsFavourite"] = 1;
                featureDims["MarketProbGapToNext"] = 1;
                featureDims["MarketProbGapToLeader"] = 1;
            }
            featureDims["WinRateLast5RankRelative"] = 1;
            featureDims["AvgNormPosLast5RankRelative"] = 1;
            featureDims["JockeyWinRateRankRelative"] = 1;
            featureDims["JockeyGoingDistanceWinRateRankRelative"] = 1;
            featureDims["CareerStartsRankRelative"] = 1;
            featureDims["AvgSpeedLast5RankRelative"] = 1;
            featureDims["ClassWinRateRankRelative"] = 1;
            featureDims["GoingWinRateRankRelative"] = 1;
            featureDims["DistanceBucketWinRateRankRelative"] = 1;
            featureDims["RecentImprovementRankRelative"] = 1;
            featureDims["SaddleclothMissing"] = 1;
            featureDims["SaddleclothRelative"] = 1;
            featureDims["SaddleclothDiffFromMean"] = 1;
            featureDims["JockeyGoingDistanceWinRate"] = 1;
            featureDims["JockeyGoingDistanceAvgNorm"] = 1;
            featureDims["LastJockeyGoingDistanceNormPos"] = 1;
            featureDims["ClassWinRate"] = 1;
            featureDims["ClassAvgNorm"] = 1;
            featureDims["LastClassNormPos"] = 1;
            featureDims["JockeyClassWinRate"] = 1;
            featureDims["JockeyClassAvgNorm"] = 1;
            featureDims["LastJockeyClassNormPos"] = 1;
            if (!marketBlind)
            {
                featureDims["MarketImpliedProb"] = 1;
                featureDims["MarketLogOdds"] = 1;
                featureDims["MarketProbRankRelative"] = 1;
                featureDims["MarketProbDiffFromMean"] = 1;
                featureDims["MarketProbMissing"] = 1;

                // Market context and market-vs-form disagreement. The offset uses
                // the market prior directly, while these features let the network
                // condition on how strong/concentrated the market is and where the
                // market disagrees with the form figures.
                featureDims["MarketLogit"] = 1;
                featureDims["MarketFavouriteProb"] = 1;
                featureDims["MarketProbEntropy"] = 1;
                featureDims["MarketHerfindahl"] = 1;
                featureDims["MarketProbStdDev"] = 1;
                featureDims["MarketTop2Mass"] = 1;
                featureDims["MarketProbGapTop2"] = 1;
                featureDims["MarketOverround"] = 1;
                featureDims["MarketProbMinusLifetimeWinRate"] = 1;
                featureDims["MarketLogitMinusFormLogit"] = 1;
                featureDims["MarketRankMinusWinRateRank"] = 1;
                featureDims["MarketRankMinusAvgNormRank"] = 1;
                featureDims["MarketRankMinusClassRank"] = 1;
                // MarketPriceSourceCode is kept as row metadata for
                // calibration/source diagnostics but deliberately excluded
                // from the model features: live rows use code 2 while
                // historical rows use 1 (anchor) or 3 (opening), which created
                // an unseen live category. The aligned binary flags below
                // carry the same information without that train/serve skew.
                featureDims["MarketPriceSourceAnchor"] = 1;
                featureDims["MarketPriceSourceOpening"] = 1;
                featureDims["MarketAnchorCoverage"] = 1;
                featureDims["MarketLiveCoverage"] = 1;
                featureDims["MarketOpeningCoverage"] = 1;
                if (enablePaceFeatures)
                {
                    featureDims["MarketRankMinusFrontRunRank"] = 1;
                    featureDims["MarketRankMinusProminentRank"] = 1;
                }
            }

            if (enablePaceFeatures)
            {
                // Run-style features. These are derived from historical comments
                // only; the current race's comment is used after the race to update
                // history, never as a feature of the same race.
                featureDims["HasPaceHistory"] = 1;
                featureDims["LastRunStyle"] = 1;
                featureDims["LastRunStyleKnown"] = 1;
                foreach (var window in PaceWindows)
                {
                    featureDims[$"FrontRunRateLast{window}"] = 1;
                    featureDims[$"ProminentRateLast{window}"] = 1;
                    featureDims[$"ChasedRateLast{window}"] = 1;
                    featureDims[$"MidfieldRateLast{window}"] = 1;
                    featureDims[$"HeldUpRateLast{window}"] = 1;
                    featureDims[$"RearRateLast{window}"] = 1;
                    featureDims[$"KeenRateLast{window}"] = 1;
                    featureDims[$"SlowStartRateLast{window}"] = 1;
                    featureDims[$"AvgPaceScoreLast{window}"] = 1;
                    featureDims[$"PaceStartsLast{window}"] = 1;
                }

                featureDims["FrontRunnerCount"] = 1;
                featureDims["ProminentRunnerCount"] = 1;
                featureDims["HeldUpRunnerCount"] = 1;
                featureDims["KnownPaceRunnerCount"] = 1;
                featureDims["UnknownPaceRunnerCount"] = 1;
                featureDims["LoneSpeedFlag"] = 1;
                featureDims["FieldPaceContention"] = 1;
                featureDims["FieldFrontRunSum"] = 1;
                featureDims["FieldMaxFrontRunRate"] = 1;
                featureDims["FieldMinFrontRunRate"] = 1;
                featureDims["FieldAvgFrontRunRate"] = 1;
                featureDims["FieldProminentSum"] = 1;
                featureDims["FieldMaxProminentRate"] = 1;
                featureDims["FieldMinProminentRate"] = 1;
                featureDims["FieldAvgProminentRate"] = 1;
                featureDims["FieldHeldUpSum"] = 1;
                featureDims["FieldMaxHeldUpRate"] = 1;
                featureDims["FieldMinHeldUpRate"] = 1;
                featureDims["FieldAvgHeldUpRate"] = 1;
                featureDims["PacePressure"] = 1;
                featureDims["OwnFrontRunMinusFieldMean"] = 1;
                featureDims["IsFrontRunner"] = 1;
                featureDims["IsLoneFrontRunner"] = 1;
                featureDims["FrontRunRateRankRelative"] = 1;
                featureDims["ProminentRateRankRelative"] = 1;
                featureDims["HeldUpRateRankRelative"] = 1;
                featureDims["AvgPaceScoreRankRelative"] = 1;

                // Field max/min/mean for the existing form features. The rank
                // features already say where a runner sits; these add the magnitude
                // of the gap to the best and worst in the race.
                featureDims["FieldMaxAvgSpeedLast5"] = 1;
                featureDims["FieldMinAvgSpeedLast5"] = 1;
                featureDims["FieldMeanAvgSpeedLast5"] = 1;
                featureDims["FieldMaxWinRateLast5"] = 1;
                featureDims["FieldMinWinRateLast5"] = 1;
                featureDims["FieldMeanWinRateLast5"] = 1;
                featureDims["FieldMaxAvgNormPosLast5"] = 1;
                featureDims["FieldMinAvgNormPosLast5"] = 1;
                featureDims["FieldMeanAvgNormPosLast5"] = 1;
                featureDims["KnownSpeedRunnerCount"] = 1;
                featureDims["OwnAvgSpeedMinusFieldMean"] = 1;
                featureDims["OwnWinRateMinusFieldMean"] = 1;
                featureDims["OwnAvgNormPosMinusFieldMean"] = 1;
            }

            foreach (var window in PerformanceWindows)
            {
                featureDims[$"AvgRatingLast{window}"] = 1;
            }
            featureDims["RatingSlope"] = 1;

            if (featureBlocks.HasFlag(FeatureBlocks.TrainerForm))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.TrainerForm);
            }
            // MarketMovement and WeatherBalance columns are discovered from
            // the rows so the missing-indicator dimension is added when the
            // source data is incomplete. Forcing a fixed dimension would
            // overwrite that indicator and encode a missing value as a real
            // zero.
            if (featureBlocks.HasFlag(FeatureBlocks.RaceContext))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.RaceContext);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.FormContext))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.FormContext);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.PriceData))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.PriceData);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.TrackGeometry))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.TrackGeometry);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.DeepForm))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.DeepForm);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.Sectionals))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.Sectionals);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.Breeding))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.Breeding);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.BeatenLengths))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.BeatenLengths);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.Racecard))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.Racecard);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.OverseasForm))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.OverseasForm);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.PaceScenario))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.PaceScenario);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.TroubleInRunning))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.TroubleInRunning);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.MarketAdjustedConnections))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.MarketAdjustedConnections);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.TripAdjustedPerformance))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.TripAdjustedPerformance);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.CollateralForm))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.CollateralForm);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.CourseGoingResponse))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.CourseGoingResponse);
            }
            if (featureBlocks.HasFlag(FeatureBlocks.JockeyEquipmentIntent))
            {
                AddFixedDimensions(featureDims, FeatureBlockCatalog.JockeyEquipmentIntent);
            }
        }

        private static void AddFixedDimensions(
            Dictionary<string, int> featureDims,
            IEnumerable<string> names)
        {
            foreach (var name in names)
            {
                featureDims[name] = 1;
            }
        }

        private DatasetFeatureMetadata BuildFeatureMetadata(
            PreparedDataset prepared,
            List<Dictionary<string, object?>> metadataRows,
            bool marketBlind)
        {
            if (prepared is null)
                throw new ArgumentNullException(nameof(prepared));
            if (metadataRows is null)
                throw new ArgumentNullException(nameof(metadataRows));

            var accumulator = new FeatureMetadataAccumulator(marketBlind, _featureBlocks);
            foreach (var row in metadataRows)
            {
                accumulator.ObserveRow(row);
            }

            return accumulator.Build();
        }

        /// <summary>
        /// Derives the feature schema directly from a streaming pass over the
        /// database. Only category values and missing indicators are retained;
        /// the runner dictionaries themselves are discarded race-by-race.
        /// </summary>
        private DatasetFeatureMetadata BuildFeatureMetadataFromDatabase(
            ISet<int>? includeRaceIds,
            ISet<int>? stateRaceWhitelist,
            bool includeIdentifiers,
            DateTime? minimumRaceDate,
            bool requireMarketPrice = false,
            bool marketBlind = false)
        {
            var accumulator = new FeatureMetadataAccumulator(marketBlind, _featureBlocks);
            ProcessPreparedRaces(
                includeRaceIds,
                stateRaceWhitelist,
                includeIdentifiers,
                minimumRaceDate,
                race =>
                {
                    foreach (var row in race.Rows)
                    {
                        accumulator.ObserveRow(row);
                    }
                },
                requireMarketPrice);

            return accumulator.Build();
        }

        /// <summary>
        /// True when <paramref name="key"/> is a feature owned by a block that
        /// is not enabled. Core features and non-feature encoder keys are not
        /// owned by any block and therefore return false.
        /// </summary>
        internal static bool IsFeatureDisabledByBlock(string key, FeatureBlocks featureBlocks)
        {
            if (featureBlocks == FeatureBlockNames.All)
            {
                return false;
            }

            bool ownedByBlock = false;
            foreach (var block in FeatureBlockNames.IndividualBlocks())
            {
                if (!IsFeatureInBlock(key, block, includeRetired: true))
                {
                    continue;
                }

                ownedByBlock = true;
                if (featureBlocks.HasFlag(block))
                {
                    return false;
                }
            }

            return ownedByBlock;
        }

        internal static bool IsFeatureEnabled(string key, FeatureBlocks featureBlocks)
        {
            // Forecast-only race-day rain is not observed historically (the
            // backfill records prior days only), so it must not enter the
            // training schema or be picked up by future feature blocks.
            if (key.Equals("RainRaceDayMm", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (FeatureBlockCatalog.IsRetired(key))
            {
                return featureBlocks.HasFlag(FeatureBlocks.MarketMovementDetail) &&
                       FeatureBlockCatalog.MarketMovementDetail.Contains(key, StringComparer.OrdinalIgnoreCase);
            }

            if (IsTrainerOrAgeFeature(key))
            {
                return featureBlocks.HasFlag(FeatureBlocks.TrainerForm);
            }

            if (key.StartsWith("MarketAdjusted", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.MarketAdjustedConnections);
            }

            if (key.StartsWith("TripAdjustedPerformance", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.TripAdjustedPerformance);
            }

            if (key.StartsWith("CollateralForm", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.CollateralForm);
            }

            if (key.StartsWith("CourseGoingResponse", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.CourseGoingResponse);
            }

            if (key.StartsWith("JockeyStyle", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("EquipmentIntent", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("TrainerLayoff60", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("TrainerFirstHeadgear", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("JockeyIntent", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.JockeyEquipmentIntent);
            }

            if (key.StartsWith("MarketBook", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.MarketBook);
            }

            if (key.StartsWith("BookmakerOdds", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.BookmakerOddsPanel);
            }

            if (key.StartsWith("IndependentRating", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.IndependentRatings);
            }

            if (key.StartsWith("MarketMove", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.MarketMovement);
            }

            if (key.StartsWith("Betfair", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.MarketLiquidity);
            }

            if (key.StartsWith("WeatherBalance", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.WeatherBalance);
            }

            if (key.StartsWith("RaceContext", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.RaceContext);
            }

            if (key.StartsWith("Form", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.FormContext);
            }

            if (IsPriceDataFeature(key))
            {
                return featureBlocks.HasFlag(FeatureBlocks.PriceData);
            }

            if (FeatureBlockCatalog.WeatherExtended.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.WeatherExtended);
            }

            if (key.StartsWith("TrackGeometry", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.TrackGeometry);
            }

            if (key.StartsWith("DeepForm", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.DeepForm);
            }

            if (key.StartsWith("Sectional", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.Sectionals);
            }

            if (key.StartsWith("Pedigree", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.Breeding);
            }

            if (key.StartsWith("BeatenLengths", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.BeatenLengths);
            }

            if (key.StartsWith("Racecard", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.Racecard);
            }

            if (key.StartsWith("Overseas", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.OverseasForm);
            }

            if (key.StartsWith("PaceScenario", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.PaceScenario);
            }

            if (key.StartsWith("Trouble", StringComparison.OrdinalIgnoreCase))
            {
                return featureBlocks.HasFlag(FeatureBlocks.TroubleInRunning);
            }

            return IsLiveAvailableFeature(key);
        }

        private static bool IsPriceDataFeature(string key)
        {
            return key.Equals("OfficialRating", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("OfficialRatingRelative", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("OfficialRatingMissing", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("OfficialRatingVsFieldMax", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("OfficialRatingRankRelative", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("FieldRating", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("WeightLbs", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("WeightDiffFromMean", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("WeightMissing", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("IsTopWeight", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("IsBottomWeight", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("WeightChangeFromLast", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("PurseLevel", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("PurseLog", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("RatingDiffFromField", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("RatingMissing", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("RatingChangeFromLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("Headgear", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("Medication", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// True for every feature that is derived from the market price or the
        /// exchange ladder. Used to build a market-blind ensemble member from
        /// an already encoded dataset without a second database pass.
        /// </summary>
        internal static bool IsMarketFeatureKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }

            return key.StartsWith("Market", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("Betfair", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("BookmakerOdds", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("BackPrice", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("LayPrice", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("IsFavourite", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsFeatureInBlock(string key, FeatureBlocks block, bool includeRetired = false)
        {
            if (block == FeatureBlocks.MarketMovementDetail)
            {
                return FeatureBlockCatalog.MarketMovementDetail.Contains(key, StringComparer.OrdinalIgnoreCase);
            }

            if (!includeRetired && FeatureBlockCatalog.IsRetired(key))
            {
                return false;
            }

            return block switch
            {
                FeatureBlocks.Pace => IsPaceFeature(key),
                FeatureBlocks.TrainerForm => IsTrainerOrAgeFeature(key),
                FeatureBlocks.MarketMovement => key.StartsWith("MarketMove", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.WeatherBalance => key.StartsWith("WeatherBalance", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.RaceContext => key.StartsWith("RaceContext", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.FormContext => key.StartsWith("Form", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.PriceData => IsPriceDataFeature(key),
                FeatureBlocks.WeatherExtended => FeatureBlockCatalog.WeatherExtended.Contains(key, StringComparer.OrdinalIgnoreCase),
                FeatureBlocks.TrackGeometry => key.StartsWith("TrackGeometry", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.DeepForm =>
                    key.StartsWith("DeepForm", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.MarketLiquidity => key.StartsWith("Betfair", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.Sectionals => key.StartsWith("Sectional", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.Breeding => key.StartsWith("Pedigree", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.BeatenLengths => key.StartsWith("BeatenLengths", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.Racecard => key.StartsWith("Racecard", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.OverseasForm => key.StartsWith("Overseas", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.PaceScenario => key.StartsWith("PaceScenario", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.TroubleInRunning => key.StartsWith("Trouble", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.MarketAdjustedConnections => key.StartsWith("MarketAdjusted", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.TripAdjustedPerformance => key.StartsWith("TripAdjustedPerformance", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.CollateralForm => key.StartsWith("CollateralForm", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.CourseGoingResponse => key.StartsWith("CourseGoingResponse", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.JockeyEquipmentIntent =>
                    key.StartsWith("JockeyStyle", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("EquipmentIntent", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("TrainerLayoff60", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("TrainerFirstHeadgear", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("JockeyIntent", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.MarketBook => key.StartsWith("MarketBook", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.BookmakerOddsPanel => key.StartsWith("BookmakerOdds", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.IndependentRatings => key.StartsWith("IndependentRating", StringComparison.OrdinalIgnoreCase),
                FeatureBlocks.MarketMovementDetail => false,
                _ => false
            };
        }

        internal static bool IsTrainerOrAgeFeature(string key)
        {
            // LastTrainer* features were already part of the pre-block schema.
            // They become meaningful as soon as the live path supplies a
            // trainer, so they are not gated here to keep the baseline
            // comparable with previously trained models.
            return key.StartsWith("Trainer", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("Age", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("AgeRelative", StringComparison.OrdinalIgnoreCase) ||
                   key.Equals("AgeProgression", StringComparison.OrdinalIgnoreCase);
        }

        private static readonly HashSet<string> PaceExactFeatures = new(StringComparer.OrdinalIgnoreCase)
        {
            "HasPaceHistory",
            "LastRunStyle",
            "LastRunStyleKnown",
            "FrontRunnerCount",
            "ProminentRunnerCount",
            "HeldUpRunnerCount",
            "KnownPaceRunnerCount",
            "UnknownPaceRunnerCount",
            "LoneSpeedFlag",
            "FieldPaceContention",
            "FieldFrontRunSum",
            "FieldMaxFrontRunRate",
            "FieldMinFrontRunRate",
            "FieldAvgFrontRunRate",
            "FieldProminentSum",
            "FieldMaxProminentRate",
            "FieldMinProminentRate",
            "FieldAvgProminentRate",
            "FieldHeldUpSum",
            "FieldMaxHeldUpRate",
            "FieldMinHeldUpRate",
            "FieldAvgHeldUpRate",
            "PacePressure",
            "OwnFrontRunMinusFieldMean",
            "IsFrontRunner",
            "IsLoneFrontRunner",
            "FrontRunRateRankRelative",
            "ProminentRateRankRelative",
            "HeldUpRateRankRelative",
            "AvgPaceScoreRankRelative",
            "MarketRankMinusFrontRunRank",
            "MarketRankMinusProminentRank",
            "FieldMaxAvgSpeedLast5",
            "FieldMinAvgSpeedLast5",
            "FieldMeanAvgSpeedLast5",
            "FieldMaxWinRateLast5",
            "FieldMinWinRateLast5",
            "FieldMeanWinRateLast5",
            "FieldMaxAvgNormPosLast5",
            "FieldMinAvgNormPosLast5",
            "FieldMeanAvgNormPosLast5",
            "KnownSpeedRunnerCount",
            "OwnAvgSpeedMinusFieldMean",
            "OwnWinRateMinusFieldMean",
            "OwnAvgNormPosMinusFieldMean"
        };

        internal static bool IsPaceFeature(string key)
        {
            if (PaceExactFeatures.Contains(key))
            {
                return true;
            }

            return key.StartsWith("FrontRunRateLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("ProminentRateLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("ChasedRateLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("MidfieldRateLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("HeldUpRateLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("RearRateLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("KeenRateLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("SlowStartRateLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("AvgPaceScoreLast", StringComparison.OrdinalIgnoreCase) ||
                   key.StartsWith("PaceStartsLast", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsLiveAvailableFeature(string key)
        {
            // Betfair liquidity/book features are populated live from the
            // captured MarketBookSnapshot/RunnerFlow data once the first
            // T-window snapshot exists; before that the explicit missing flags
            // keep the model neutral.
            if (key.StartsWith("Betfair", StringComparison.OrdinalIgnoreCase))
            {
                return key switch
                {
                    "BetfairMarketMatchedLog" => true,
                    "BetfairPreOffRangeLog" => true,
                    "BetfairProjectedSPLog" => true,
                    "BetfairLiquidityMissing" => true,
                    "BetfairExchangeRangeMissing" => true,
                    "BetfairProjectedSPMissing" => true,
                    "BetfairTotalMatched" => true,
                    "BetfairPreOffHigh" => true,
                    "BetfairPreOffLow" => true,
                    "BetfairProjectedSP" => true,
                    _ => false
                };
            }

            // BHA/HRI racecard snapshots are matched to the live upcoming race
            // by date/course/off time with a pre-off CapturedUtc cutoff.
            if (key.StartsWith("Racecard", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (key.StartsWith("MarketBook", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("BookmakerOdds", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("IndependentRating", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Overseas form is loaded from the imported OverseasRunnerResult
            // history for both historical and live UK/Irish races.
            if (key.StartsWith("Overseas", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Trip-adjusted performance is built exclusively from completed
            // prior runs on both the historical and live feature-state paths.
            if (key.StartsWith("TripAdjustedPerformance", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Race-strength and collateral form are built from prior-race and
            // rival next-run history available in both feature-state paths.
            if (key.StartsWith("CollateralForm", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Course going response is learned from prior race weather and
            // official going in the shared chronological state.
            if (key.StartsWith("CourseGoingResponse", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Jockey pace-style and equipment/trainer-intent signals use prior
            // rides, prior declarations and shared chronological state.
            if (key.StartsWith("JockeyStyle", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("EquipmentIntent", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("TrainerLayoff60", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("TrainerFirstHeadgear", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("JockeyIntent", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Market-adjusted connection skill is built from prior-run market
            // probabilities in the same chronological feature state on both
            // the historical and live paths.
            if (key.StartsWith("MarketAdjusted", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Trainer, age, weight and official rating are populated for live
            // rows from the horse's most recent result (see
            // BuildUpcomingRaceRows). Post-race speed and beaten-distance
            // features cannot be known before the off.
            if (key.StartsWith("Trainer", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Field-strength aggregates use the same live rating fallback, so
            // they remain available whenever the individual rating is.
            if (key.StartsWith("FieldRating", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("OfficialRatingRelative", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("OfficialRatingVsFieldMax", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("OfficialRatingRankRelative", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Current-race post-race families are denied by prefix so a new
            // variant (e.g. WinningTimeSeconds) cannot slip through the
            // default below. Prior-run families are deliberately unaffected:
            // AvgSpeedLast*, SpeedSlope, BeatenLengths* (rolling history from
            // earlier races), LastFinishPos.
            // NOTE: the `_ => true` default is load-bearing for
            // IsFeatureEnabled's block fallback (most base features rely on
            // it), so unknown *new* families must be added to the deny list
            // above or below when they are introduced.
            if (key.StartsWith("WinningTime", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("RaceSpeed", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("DistanceBeaten", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("FinishPos", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return key switch
            {
                "WinningTimeMs" => false,
                "RaceSpeed" => false,
                "RunnerSpeed" => false,
                "SpeedDiff" => false,
                "SpeedRatio" => false,
                "SpeedMissing" => false,
                "DistanceBeatenLengths" => false,
                "DistanceBeatenKnown" => false,
                "Age" => true,
                "WeightLbs" => true,
                "OfficialRating" => true,
                "PurseLevel" => true,
                "AgeRelative" => true,
                "WeightDiffFromMean" => true,
                "RatingDiffFromField" => true,
                "FieldRatingStdDev" => true,
                "IsTopWeight" => true,
                "IsBottomWeight" => true,
                "RatingMissing" => true,
                "WeightMissing" => true,
                "RatingChangeFromLast" => true,
                "WeightChangeFromLast" => true,
                "AgeProgression" => true,
                _ => true
            };
        }

        internal static float[] EncodeFeatureVector(
           IDictionary<string, object?> row,
           IList<string> featureKeys,
           IDictionary<string, int> featureDimensions,
           IDictionary<string, Dictionary<string, int>> stringMaps,
           int featureCount)
        {
            if (row is null)
                throw new ArgumentNullException(nameof(row));
            if (featureKeys is null)
                throw new ArgumentNullException(nameof(featureKeys));
            if (featureDimensions is null)
                throw new ArgumentNullException(nameof(featureDimensions));
            if (stringMaps is null)
                throw new ArgumentNullException(nameof(stringMaps));

            var features = new float[featureCount];
            int offset = 0;
            foreach (var key in featureKeys)
            {
                if (!featureDimensions.TryGetValue(key, out var dim))
                {
                    // Previously this silently skipped the key without
                    // advancing the offset, shifting every later feature
                    // left and feeding the model a misaligned vector.
                    throw new InvalidOperationException(
                        $"Feature '{key}' has no dimension in the encoding schema; " +
                        "the feature list and dimension map are inconsistent and cannot be encoded safely.");
                }

                row.TryGetValue(key, out var value);
                EncodeFeatureInto(key, value, dim, stringMaps, features, offset);
                offset += dim;
            }

            if (offset != featureCount)
            {
                throw new InvalidOperationException(
                    $"Encoded {offset} feature values but the schema declares {featureCount}; " +
                    "the dimension map and feature count are inconsistent.");
            }

            return features;
        }

        private static RaceExample EncodeRace(
            PreparedRace preparedRace,
            List<string> featureKeys,
            Dictionary<string, int> featureDimensions,
            Dictionary<string, Dictionary<string, int>> stringMaps)
        {
            if (preparedRace is null)
                throw new ArgumentNullException(nameof(preparedRace));
            if (featureKeys is null)
                throw new ArgumentNullException(nameof(featureKeys));
            if (featureDimensions is null)
                throw new ArgumentNullException(nameof(featureDimensions));
            if (stringMaps is null)
                throw new ArgumentNullException(nameof(stringMaps));

            int featureCount = featureDimensions.Values.Sum();
            int rowCount = preparedRace.Rows.Count;
            var marketProbabilities = new float[rowCount];
            var marketLogProbabilities = new float[rowCount];
            int pricedCount = 0;
            double logProbabilitySum = 0d;
            for (int i = 0; i < rowCount; i++)
            {
                var row = preparedRace.Rows[i];
                float probability = 0f;
                if (row.TryGetValue("MarketImpliedProb", out var marketProbObj) && marketProbObj is not null)
                {
                    try
                    {
                        probability = Convert.ToSingle(marketProbObj, CultureInfo.InvariantCulture);
                    }
                    catch
                    {
                        probability = 0f;
                    }
                }

                bool missing = row.TryGetValue("MarketProbMissing", out var marketMissing) &&
                               marketMissing is bool isMarketMissing &&
                               isMarketMissing;
                if (!missing && probability > 1e-6f && probability < 1f - 1e-6f)
                {
                    marketProbabilities[i] = probability;
                    marketLogProbabilities[i] = MathF.Log(probability);
                    logProbabilitySum += marketLogProbabilities[i];
                    pricedCount++;
                }
                else
                {
                    marketProbabilities[i] = 0f;
                    marketLogProbabilities[i] = float.NaN;
                }
            }

            // Missing-price runners are treated as an average priced runner in
            // log space. A zero offset would mean p=0.5, which is almost never a
            // neutral prior in a field of eight or more runners.
            float meanLogProbability = pricedCount > 0
                ? (float)(logProbabilitySum / pricedCount)
                : 0f;
            double allLogProbabilitySum = 0d;
            for (int i = 0; i < rowCount; i++)
            {
                if (!float.IsFinite(marketLogProbabilities[i]))
                {
                    marketLogProbabilities[i] = meanLogProbability;
                }
                allLogProbabilitySum += marketLogProbabilities[i];
            }

            // Centre per race. Softmax is invariant to a constant, so this only
            // keeps the learned offset scale numerically well behaved.
            float logProbabilityCentre = rowCount > 0
                ? (float)(allLogProbabilitySum / rowCount)
                : 0f;
            for (int i = 0; i < rowCount; i++)
            {
                marketLogProbabilities[i] -= logProbabilityCentre;
            }

            var runners = new List<RunnerExample>(rowCount);

            // Prefer the declared field size, which includes non-finishers.
            // Falling back to the encoded row count keeps synthetic datasets
            // and partial imports usable.
            int fieldSize = rowCount;
            if (rowCount > 0 &&
                preparedRace.Rows[0].TryGetValue("RunnerCount", out var runnerCountValue) &&
                runnerCountValue is not null &&
                PreparedDataset.TryConvertToInt32(runnerCountValue, out var declaredRunnerCount) &&
                declaredRunnerCount > 0)
            {
                fieldSize = declaredRunnerCount;
            }

            for (int i = 0; i < rowCount; i++)
            {
                var row = preparedRace.Rows[i];
                var features = EncodeFeatureVector(row, featureKeys, featureDimensions, stringMaps, featureCount);

                int? finishPosition = null;
                if (row.TryGetValue("FinishPos", out var finishValue) &&
                    finishValue is not null &&
                    PreparedDataset.TryConvertToInt32(finishValue, out var parsedFinishPosition) &&
                    parsedFinishPosition > 0)
                {
                    finishPosition = parsedFinishPosition;
                }

                float label = finishPosition == 1 ? 1f : 0f;

                int? horseId = null;
                if (row.TryGetValue("HorseId", out var horseIdValue) && horseIdValue is not null && PreparedDataset.TryConvertToInt32(horseIdValue, out var parsedHorseId))
                {
                    horseId = parsedHorseId;
                }

                string? horseName = null;
                if (row.TryGetValue("HorseName", out var horseNameValue) && horseNameValue is not null)
                {
                    horseName = horseNameValue.ToString();
                }

                var spDecimal = GetNullableDecimal(row, "SP_Decimal");
                var betfairSp = GetNullableDecimal(row, "BetfairSP");
                var betfairLastTraded = GetNullableDecimal(row, "BetfairLastTradedPrice");
                bool hasMarketPrice = marketProbabilities[i] > 0f;
                float marketLogit = marketProbabilities[i] > 0f
                    ? (float)Math.Log(marketProbabilities[i] / (1f - marketProbabilities[i]))
                    : 0f;
                bool hasPriorOverseasForm = row.TryGetValue("OverseasHasHistory", out var overseasFlag) &&
                    overseasFlag is not null &&
                    (overseasFlag is bool overseasBool
                        ? overseasBool
                        : PreparedDataset.TryConvertToInt32(overseasFlag, out var overseasInt) && overseasInt != 0);
                int domesticCareerStarts = 0;
                if (row.TryGetValue("CareerStarts", out var careerStartsValue) &&
                    careerStartsValue is not null &&
                    PreparedDataset.TryConvertToInt32(careerStartsValue, out var parsedCareerStarts))
                {
                    domesticCareerStarts = Math.Max(0, parsedCareerStarts);
                }

                runners.Add(new RunnerExample(
                    preparedRace.RaceId,
                    features,
                    label,
                    horseId,
                    horseName,
                    spDecimal,
                    marketLogit,
                    hasMarketPrice,
                    marketProbabilities[i],
                    marketLogProbabilities[i],
                    finishPosition,
                    fieldSize,
                    betfairSp,
                    betfairLastTraded,
                    hasPriorOverseasForm,
                    domesticCareerStarts));
            }

            DateTime raceDate = preparedRace.Rows.Count > 0 &&
                preparedRace.Rows[0].TryGetValue("RaceDate", out var raceDateValue) &&
                raceDateValue is DateTime parsedRaceDate
                    ? parsedRaceDate.Date
                    : DateTime.MinValue;
            string? raceType = preparedRace.Rows.Count > 0 &&
                preparedRace.Rows[0].TryGetValue("RaceType", out var raceTypeValue)
                    ? raceTypeValue?.ToString()
                    : null;
            string? surface = preparedRace.Rows.Count > 0 &&
                preparedRace.Rows[0].TryGetValue("Surface", out var surfaceValue)
                    ? surfaceValue?.ToString()
                    : null;
            int raceClass = 0;
            if (preparedRace.Rows.Count > 0 &&
                preparedRace.Rows[0].TryGetValue("Class", out var classValue) &&
                classValue is not null)
            {
                PreparedDataset.TryConvertToInt32(classValue, out raceClass);
            }

            return new RaceExample(preparedRace.RaceId, raceDate, runners, raceType, surface, raceClass);
        }

        private static List<RaceExample> EncodeRaces(
            IEnumerable<PreparedRace> races,
            List<string> featureKeys,
            Dictionary<string, int> featureDimensions,
            Dictionary<string, Dictionary<string, int>> stringMaps)
        {
            if (races is null)
                throw new ArgumentNullException(nameof(races));

            var result = new List<RaceExample>();
            foreach (var preparedRace in races)
            {
                result.Add(EncodeRace(preparedRace, featureKeys, featureDimensions, stringMaps));
            }

            return result;
        }

        /// <summary>
        /// Compact temporary spool used when the feature schema has to be
        /// discovered in the same chronological pass that emits the races.
        /// Instead of retaining the large per-runner dictionaries in memory
        /// (the old memory spike) or running the whole feature-engineering pass
        /// twice (the old CPU cost), each trimmed row is serialised to a
        /// temporary file and replayed once the schema is known. Strings and
        /// keys are interned so repeated values are stored once.
        /// </summary>
        private sealed class PreparedRaceSpool : IDisposable
        {
            private const byte TypeSingle = 0;
            private const byte TypeDouble = 1;
            private const byte TypeInt32 = 2;
            private const byte TypeInt64 = 3;
            private const byte TypeInt16 = 4;
            private const byte TypeByte = 5;
            private const byte TypeSByte = 6;
            private const byte TypeUInt32 = 7;
            private const byte TypeUInt16 = 8;
            private const byte TypeUInt64 = 9;
            private const byte TypeDecimal = 10;
            private const byte TypeBoolean = 11;
            private const byte TypeString = 12;
            private const byte TypeDateTime = 13;
            private const byte TypeTimeSpan = 14;
            private const byte TypeChar = 15;
            private const byte TypeBytes = 16;
            private const byte TypeDoubleFallback = 17;
            private const byte TypeStringFallback = 18;

            private readonly FileStream _stream;
            private readonly BinaryWriter _writer;
            private readonly FeatureBlocks _featureBlocks;
            private readonly Dictionary<string, int> _keyIds = new(StringComparer.OrdinalIgnoreCase);
            private readonly List<string> _keys = new();
            private readonly Dictionary<string, int> _stringIds = new(StringComparer.Ordinal);
            private readonly List<string> _strings = new();
            private readonly Dictionary<string, bool> _disabledKeyCache = new(StringComparer.OrdinalIgnoreCase);
            private BinaryReader? _reader;
            private List<string>? _readerKeys;
            private List<string>? _readerStrings;
            private bool _reading;

            public PreparedRaceSpool(FeatureBlocks featureBlocks)
            {
                _featureBlocks = featureBlocks;
                string directory = Path.Combine(Path.GetTempPath(), "HorseRacingML");
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, $"dataset-spool-{Guid.NewGuid():N}.tmp");
                _stream = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1 << 20,
                    FileOptions.DeleteOnClose);
                _writer = new BinaryWriter(_stream, Encoding.UTF8, leaveOpen: true);
            }

            private bool ShouldSkipRowKey(string key)
            {
                if (_featureBlocks == FeatureBlockNames.All)
                {
                    return false;
                }

                if (!_disabledKeyCache.TryGetValue(key, out bool skip))
                {
                    skip = IsFeatureDisabledByBlock(key, _featureBlocks);
                    _disabledKeyCache[key] = skip;
                }

                return skip;
            }

            public void WriteRace(PreparedRace race)
            {
                if (_reading)
                    throw new InvalidOperationException("The spool has already been switched to reading.");
                _writer.Write(race.RaceId);
                _writer.Write(race.Rows.Count);
                foreach (var row in race.Rows)
                {
                    int entryCount = 0;
                    foreach (var pair in row)
                    {
                        if (pair.Value is not null && !ShouldSkipRowKey(pair.Key))
                        {
                            entryCount++;
                        }
                    }

                    _writer.Write(entryCount);
                    foreach (var pair in row)
                    {
                        if (pair.Value is null || ShouldSkipRowKey(pair.Key))
                        {
                            continue;
                        }

                        int keyToken = GetKeyToken(pair.Key);
                        _writer.Write(keyToken);
                        if (keyToken < 0)
                        {
                            _writer.Write(pair.Key);
                        }
                        WriteValue(pair.Value);
                    }
                }
            }

            public IEnumerable<PreparedRace> ReadRaces()
            {
                if (!_reading)
                {
                    _reading = true;
                    _writer.Write(int.MinValue);
                    _writer.Flush();
                    _stream.Position = 0;
                    _reader = new BinaryReader(_stream, Encoding.UTF8, leaveOpen: true);
                    _readerKeys = new List<string>(_keys);
                    _readerStrings = new List<string>(_strings);
                }

                var reader = _reader!;
                var keys = _readerKeys!;
                var strings = _readerStrings!;
                while (true)
                {
                    int raceId = reader.ReadInt32();
                    if (raceId == int.MinValue)
                    {
                        yield break;
                    }

                    int rowCount = reader.ReadInt32();
                    var rows = new List<Dictionary<string, object?>>(rowCount);
                    for (int i = 0; i < rowCount; i++)
                    {
                        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                        int entryCount = reader.ReadInt32();
                        for (int e = 0; e < entryCount; e++)
                        {
                            int keyToken = reader.ReadInt32();
                            int keyId;
                            if (keyToken < 0)
                            {
                                string key = reader.ReadString();
                                keyId = ~keyToken;
                                while (keys.Count <= keyId)
                                {
                                    keys.Add(string.Empty);
                                }
                                keys[keyId] = key;
                            }
                            else
                            {
                                keyId = keyToken;
                            }

                            row[keys[keyId]] = ReadValue(reader, strings);
                        }

                        rows.Add(row);
                    }

                    yield return new PreparedRace(raceId, rows);
                }
            }

            private int GetKeyToken(string key)
            {
                if (_keyIds.TryGetValue(key, out int existing))
                {
                    return existing;
                }

                int id = _keys.Count;
                _keyIds[key] = id;
                _keys.Add(key);
                return ~id;
            }

            private int GetStringToken(string value)
            {
                if (_stringIds.TryGetValue(value, out int existing))
                {
                    return existing;
                }

                int id = _strings.Count;
                _stringIds[value] = id;
                _strings.Add(value);
                return ~id;
            }

            private void WriteStringToken(string value)
            {
                int token = GetStringToken(value);
                _writer.Write(token);
                if (token < 0)
                {
                    _writer.Write(value);
                }
            }

            private void WriteValue(object value)
            {
                switch (value)
                {
                    case float f:
                        _writer.Write(TypeSingle);
                        _writer.Write(f);
                        return;
                    case double d:
                        _writer.Write(TypeDouble);
                        _writer.Write(d);
                        return;
                    case int i:
                        _writer.Write(TypeInt32);
                        _writer.Write(i);
                        return;
                    case long l:
                        _writer.Write(TypeInt64);
                        _writer.Write(l);
                        return;
                    case short s:
                        _writer.Write(TypeInt16);
                        _writer.Write(s);
                        return;
                    case byte b:
                        _writer.Write(TypeByte);
                        _writer.Write(b);
                        return;
                    case sbyte sb:
                        _writer.Write(TypeSByte);
                        _writer.Write(sb);
                        return;
                    case uint ui:
                        _writer.Write(TypeUInt32);
                        _writer.Write(ui);
                        return;
                    case ushort us:
                        _writer.Write(TypeUInt16);
                        _writer.Write(us);
                        return;
                    case ulong ul:
                        _writer.Write(TypeUInt64);
                        _writer.Write(ul);
                        return;
                    case decimal dec:
                        _writer.Write(TypeDecimal);
                        _writer.Write(dec);
                        return;
                    case bool bo:
                        _writer.Write(TypeBoolean);
                        _writer.Write(bo);
                        return;
                    case string str:
                        _writer.Write(TypeString);
                        WriteStringToken(str);
                        return;
                    case DateTime dt:
                        _writer.Write(TypeDateTime);
                        _writer.Write(dt.Ticks);
                        _writer.Write((byte)dt.Kind);
                        return;
                    case TimeSpan ts:
                        _writer.Write(TypeTimeSpan);
                        _writer.Write(ts.Ticks);
                        return;
                    case char ch:
                        _writer.Write(TypeChar);
                        _writer.Write((ushort)ch);
                        return;
                    case byte[] bytes:
                        _writer.Write(TypeBytes);
                        _writer.Write(bytes.Length);
                        _writer.Write(bytes);
                        return;
                    default:
                        if (value is IConvertible)
                        {
                            _writer.Write(TypeDoubleFallback);
                            _writer.Write(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            _writer.Write(TypeStringFallback);
                            _writer.Write(value.ToString() ?? string.Empty);
                        }
                        return;
                }
            }

            private static object ReadValue(BinaryReader reader, List<string> strings)
            {
                byte code = reader.ReadByte();
                switch (code)
                {
                    case TypeSingle: return reader.ReadSingle();
                    case TypeDouble: return reader.ReadDouble();
                    case TypeInt32: return reader.ReadInt32();
                    case TypeInt64: return reader.ReadInt64();
                    case TypeInt16: return reader.ReadInt16();
                    case TypeByte: return reader.ReadByte();
                    case TypeSByte: return reader.ReadSByte();
                    case TypeUInt32: return reader.ReadUInt32();
                    case TypeUInt16: return reader.ReadUInt16();
                    case TypeUInt64: return reader.ReadUInt64();
                    case TypeDecimal: return reader.ReadDecimal();
                    case TypeBoolean: return reader.ReadBoolean();
                    case TypeString:
                    {
                        int token = reader.ReadInt32();
                        if (token < 0)
                        {
                            string value = reader.ReadString();
                            int id = ~token;
                            while (strings.Count <= id)
                            {
                                strings.Add(string.Empty);
                            }
                            strings[id] = value;
                            return value;
                        }

                        return strings[token];
                    }
                    case TypeDateTime:
                    {
                        long ticks = reader.ReadInt64();
                        var kind = (DateTimeKind)reader.ReadByte();
                        return new DateTime(ticks, kind);
                    }
                    case TypeTimeSpan: return new TimeSpan(reader.ReadInt64());
                    case TypeChar: return (char)reader.ReadUInt16();
                    case TypeBytes:
                    {
                        int length = reader.ReadInt32();
                        return reader.ReadBytes(length);
                    }
                    case TypeDoubleFallback: return reader.ReadDouble();
                    case TypeStringFallback: return reader.ReadString();
                    default:
                        throw new InvalidOperationException($"Unknown staged value type code {code}.");
                }
            }

            public void Dispose()
            {
                try { _reader?.Dispose(); } catch { }
                try { _writer.Dispose(); } catch { }
                try { _stream.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// Encodes races while they stream out of the chronological database
        /// pass. Each encoded race is compact (float vectors plus a little
        /// metadata), so the large per-runner dictionaries can be collected as
        /// soon as the race has been encoded.
        /// </summary>
        private List<RaceExample> EncodeRacesFromDatabase(
            DatasetFeatureMetadata metadata,
            ISet<int>? includeRaceIds,
            ISet<int>? stateRaceWhitelist,
            bool includeIdentifiers,
            DateTime? minimumRaceDate,
            bool requireMarketPrice = false,
            CancellationToken cancellationToken = default)
        {
            if (metadata is null)
                throw new ArgumentNullException(nameof(metadata));

            var result = new List<RaceExample>();
            ProcessPreparedRaces(
                includeRaceIds,
                stateRaceWhitelist,
                includeIdentifiers,
                minimumRaceDate,
                race =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Add(EncodeRace(
                        race,
                        metadata.FeatureKeys,
                        metadata.FeatureDimensions,
                        metadata.StringMaps));
                },
                requireMarketPrice,
                fullFeatureSchema: true);

            return result;
        }
        private static decimal? GetNullableDecimal(Dictionary<string, object?> row, string key)
        {
            if (!row.TryGetValue(key, out var value) || value is null)
            {
                return null;
            }

            return ConvertToDecimal(value);
        }

        private static decimal? ConvertToDecimal(object value)
        {
            try
            {
                return value switch
                {
                    decimal dec => dec,
                    double dbl when double.IsFinite(dbl) => (decimal)dbl,
                    float fl when float.IsFinite(fl) => (decimal)fl,
                    int i => i,
                    long l => l,
                    short s => s,
                    byte b => b,
                    uint ui => (decimal)ui,
                    ulong ul => Convert.ToDecimal(ul),
                    SqlDecimal sqlDec when !sqlDec.IsNull => sqlDec.Value,
                    SqlMoney sqlMoney when !sqlMoney.IsNull => sqlMoney.Value,
                    SqlDouble sqlDouble when !sqlDouble.IsNull && double.IsFinite(sqlDouble.Value) => (decimal)sqlDouble.Value,
                    SqlSingle sqlSingle when !sqlSingle.IsNull && float.IsFinite(sqlSingle.Value) => (decimal)sqlSingle.Value,
                    SqlInt32 sqlInt when !sqlInt.IsNull => sqlInt.Value,
                    SqlInt64 sqlLong when !sqlLong.IsNull => sqlLong.Value,
                    SqlInt16 sqlShort when !sqlShort.IsNull => sqlShort.Value,
                    SqlByte sqlByte when !sqlByte.IsNull => sqlByte.Value,
                    string s when decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) => parsed,
                    string s2 when decimal.TryParse(s2, NumberStyles.Any, CultureInfo.CurrentCulture, out var parsedLocal) => parsedLocal,
                    _ => Convert.ToDecimal(value, CultureInfo.InvariantCulture)
                };
            }
            catch
            {
                return null;
            }
        }

    }
}