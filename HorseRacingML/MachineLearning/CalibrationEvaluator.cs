using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using Microsoft.Extensions.Configuration;

namespace HorseRacingML.ML
{
    /// <summary>
    /// Deployable calibration comparison for one persisted ensemble.
    ///
    /// All calibration parameters are fitted on the dev window and frozen for
    /// test. Variants:
    ///   baseline (no calibration),
    ///   global Platt scaling,
    ///   Platt scaling by market-rank bucket,
    ///   Platt scaling by field-size bucket.
    /// </summary>
    public static class CalibrationEvaluator
    {
        public sealed class Report
        {
            public string ModelFile { get; set; } = string.Empty;
            public int? FreshSeed { get; set; }
            public int? TemplateParameterId { get; set; }
            public DateTime DevStart { get; set; }
            public DateTime DevEnd { get; set; }
            public DateTime TestStart { get; set; }
            public DateTime TestEnd { get; set; }
            public int DevRaces { get; set; }
            public int TestRaces { get; set; }
            public RaceEvaluationMetrics? BaselineDev { get; set; }
            public RaceEvaluationMetrics? BaselineTest { get; set; }
            public RaceInformationMetrics? BaselineDevInformation { get; set; }
            public RaceInformationMetrics? BaselineTestInformation { get; set; }
            public RaceEvaluationMetrics? StartingPriceDev { get; set; }
            public RaceEvaluationMetrics? StartingPriceTest { get; set; }
            /// <summary>
            /// Model explanatory power against the industry starting price
            /// baseline on the paired races. PseudoR2 is the model,
            /// MarketPseudoR2 is the SP book and DeltaR2 is model minus SP.
            /// </summary>
            public RaceInformationMetrics? StartingPriceDevInformation { get; set; }
            public RaceInformationMetrics? StartingPriceTestInformation { get; set; }
            public List<MarketSourceBreakdown> DevByMarketSource { get; set; } = new();
            public List<MarketSourceBreakdown> TestByMarketSource { get; set; } = new();
            public ClosingLineDiagnostics? DevClosingLine { get; set; }
            public ClosingLineDiagnostics? TestClosingLine { get; set; }
            public RaceEvaluationMetrics? GlobalPlattDev { get; set; }
            public RaceEvaluationMetrics? GlobalPlattTest { get; set; }
            public RaceEvaluationMetrics? RankBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? RankBucketPlattTest { get; set; }
            public RaceEvaluationMetrics? FieldBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? FieldBucketPlattTest { get; set; }
            public List<PlattParameters> GlobalParameters { get; set; } = new();
            public List<PlattParameters> RankBucketParameters { get; set; } = new();
            public List<PlattParameters> FieldBucketParameters { get; set; } = new();
            public List<PlattParameters> MarketProbabilityBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? MarketProbabilityBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? MarketProbabilityBucketPlattTest { get; set; }
            public List<PlattParameters> RefinedRankBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? RefinedRankBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? RefinedRankBucketPlattTest { get; set; }
            public List<PlattParameters> RankThenMarketBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? RankThenMarketBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? RankThenMarketBucketPlattTest { get; set; }
            public List<PlattParameters> FieldThenRankBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? FieldThenRankBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? FieldThenRankBucketPlattTest { get; set; }
            public List<PlattParameters> FieldThenRankThenMarketBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? FieldThenRankThenMarketBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? FieldThenRankThenMarketBucketPlattTest { get; set; }
            public List<PlattParameters> ModelRankBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? ModelRankBucketPlattDev { get; set; }
            public RaceEvaluationMetrics? ModelRankBucketPlattTest { get; set; }
            public double CurrentProbabilityExponent { get; set; } = 1d;
            public List<ProbabilityExponentCandidate> ProbabilityExponents { get; set; } = new();
            public List<SourceCalibrationReport> SourceCalibrations { get; set; } = new();
            public RaceEvaluationMetrics? ModelRankWithSourceBlendDev { get; set; }
            public RaceEvaluationMetrics? ModelRankWithSourceBlendTest { get; set; }
            public List<CalibrationBin> DevReliability { get; set; } = new();
            public List<CalibrationBin> TestReliability { get; set; } = new();
            public List<CalibrationBin> DevModelAboveMarket { get; set; } = new();
            public List<CalibrationBin> DevModelBelowMarket { get; set; } = new();
            public List<CalibrationBin> TestModelAboveMarket { get; set; } = new();
            public List<CalibrationBin> TestModelBelowMarket { get; set; } = new();
            public ContextBlendParameters? GlobalBlendParameters { get; set; }
            public List<ContextBlendParameters> ContextBlendParameters { get; set; } = new();
            public RaceEvaluationMetrics? GlobalBlendDev { get; set; }
            public RaceEvaluationMetrics? GlobalBlendTest { get; set; }
            public RaceEvaluationMetrics? ContextBlendDev { get; set; }
            public RaceEvaluationMetrics? ContextBlendTest { get; set; }
        }

        public sealed class ContextBlendParameters
        {
            public string Bucket { get; init; } = string.Empty;
            public int Races { get; init; }
            public double ModelWeight { get; init; }
            public double MarketWeight { get; init; }
        }

        public sealed class PlattParameters
        {
            public string Bucket { get; set; } = string.Empty;
            public int Runners { get; set; }
            public double Intercept { get; set; }
            public double Slope { get; set; }
        }

        public sealed class ProbabilityExponentCandidate
        {
            public double Exponent { get; set; }
            public RaceEvaluationMetrics? BaselineDev { get; set; }
            public RaceEvaluationMetrics? BaselineTest { get; set; }
            public List<PlattParameters> RankBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? RankCalibratedDev { get; set; }
            public RaceEvaluationMetrics? RankCalibratedTest { get; set; }
            public List<PlattParameters> ModelRankBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? ModelRankCalibratedDev { get; set; }
            public RaceEvaluationMetrics? ModelRankCalibratedTest { get; set; }
        }

        public sealed class SourceCalibrationReport
        {
            public int SourceCode { get; set; }
            public string Source { get; set; } = string.Empty;
            public int DevRaces { get; set; }
            public int TestRaces { get; set; }
            public RaceEvaluationMetrics? BaselineDev { get; set; }
            public RaceEvaluationMetrics? BaselineTest { get; set; }
            public List<PlattParameters> RankBucketParameters { get; set; } = new();
            public RaceEvaluationMetrics? RankCalibratedDev { get; set; }
            public RaceEvaluationMetrics? RankCalibratedTest { get; set; }
            public ContextBlendParameters? BlendParameters { get; set; }
            public RaceEvaluationMetrics? BlendDev { get; set; }
            public RaceEvaluationMetrics? BlendTest { get; set; }
            public RaceEvaluationMetrics? ModelRankBaselineDev { get; set; }
            public RaceEvaluationMetrics? ModelRankBaselineTest { get; set; }
            public ContextBlendParameters? ModelRankBlendParameters { get; set; }
            public RaceEvaluationMetrics? ModelRankBlendDev { get; set; }
            public RaceEvaluationMetrics? ModelRankBlendTest { get; set; }
        }

        /// <summary>
        /// One row of a Benter-style calibration table: the model's mean
        /// predicted probability versus the observed win frequency for a
        /// probability band. Positive Difference means the model under-bets
        /// that band; negative means it is overconfident there.
        /// </summary>
        public sealed class CalibrationBin
        {
            public string Bucket { get; init; } = string.Empty;
            public int Runners { get; init; }
            public double MeanPredicted { get; init; }
            public double ActualWinRate { get; init; }
            public double Difference { get; init; }
        }

        /// <summary>
        /// Model / no-vig-market / starting-price metrics split by the market
        /// price source used to build the race's market offset and features.
        /// Anchor/Live rows use the T-N exchange price; OpeningFallback rows
        /// use the much weaker opening show because no complete anchor book
        /// existed. The split shows whether an apparent edge survives on the
        /// live-equivalent anchored subset and against closing SP.
        /// </summary>
        public sealed class MarketSourceBreakdown
        {
            public string Source { get; init; } = string.Empty;
            public int Races { get; init; }
            public RaceEvaluationMetrics? Model { get; init; }
            public RaceEvaluationMetrics? Market { get; init; }
            public RaceEvaluationMetrics? StartingPrice { get; init; }
            public RaceInformationMetrics? InformationVsMarket { get; init; }
            /// <summary>
            /// PseudoR2 = model, MarketPseudoR2 = starting price,
            /// DeltaR2 = model minus starting price.
            /// </summary>
            public RaceInformationMetrics? InformationVsStartingPrice { get; init; }
        }

        /// <summary>
        /// How the model's disagreement with the decision-time market relates
        /// to the move to closing SP. A positive ResidualVsSpMoveCorrelation and
        /// positive top-pick move mean the model tends to favour runners whose
        /// SP probability is higher than the current market probability (price
        /// shortens), which is the CLV direction.
        /// </summary>
        public sealed class ClosingLineDiagnostics
        {
            public int Races { get; init; }
            public int Runners { get; init; }
            public double ResidualVsSpMoveCorrelation { get; init; }
            public double ModelTopPickAverageSpMoveLogOdds { get; init; }
            public double MarketFavouriteAverageSpMoveLogOdds { get; init; }
            public double ModelTopPickPositiveMoveRate { get; init; }
        }

        public sealed class BlendCandidateMetrics
        {
            public double ModelWeight { get; init; }
            public double MarketWeight { get; init; }
            public RaceEvaluationMetrics Metrics { get; init; } = RaceEvaluationMetrics.Empty;
        }

        public sealed class ErrorBucket
        {
            public string Bucket { get; init; } = string.Empty;
            public int RaceCount { get; init; }
            public double ModelTop1Accuracy { get; init; }
            public double MarketTop1Accuracy { get; init; }
            public int WinnerInTop3NotTop1 { get; init; }
        }

        public sealed class ErrorAnalysisReport
        {
            public int RaceCount { get; init; }
            public double ModelTop1Accuracy { get; init; }
            public double ModelTop3Accuracy { get; init; }
            public double MarketTop1Accuracy { get; init; }
            public double MarketTop3Accuracy { get; init; }
            public double Top1GivenTop3 { get; init; }
            public int Top1Wrong { get; init; }
            public int WinnerInTop3NotTop1 { get; init; }
            public int WinnerOutsideTop3 { get; init; }
            public int DisagreementRaces { get; init; }
            public double ModelCorrectWhenDisagree { get; init; }
            public double MarketCorrectWhenDisagree { get; init; }
            public int ModelOnlyCorrect { get; init; }
            public int MarketOnlyCorrect { get; init; }
            public List<ErrorBucket> ByTopGap { get; init; } = new();
            public List<ErrorBucket> ByWinnerMarketRank { get; init; } = new();
            public List<ErrorBucket> ByFieldSize { get; init; } = new();
        }

        public sealed class RerankerVariantReport
        {
            public int CandidateCount { get; init; }
            public int TrainRaces { get; init; }
            public int ConfirmRaces { get; init; }
            public double BaselineConfirmTop1Accuracy { get; init; }
            public double RerankerConfirmTop1Accuracy { get; init; }
            public double DeltaConfirmTop1 { get; init; }
            public int BaselineConfirmCorrect { get; init; }
            public int RerankerConfirmCorrect { get; init; }
            public List<double> Weights { get; init; } = new();
        }

        public sealed class MarketBlendBenchmarkReport
        {
            public string ModelFile { get; init; } = string.Empty;
            public int TemplateParameterId { get; init; }
            public DateTime TestStart { get; init; }
            public DateTime TestEnd { get; init; }
            public int FitRaces { get; init; }
            public int ConfirmRaces { get; init; }
            public BlendCandidateMetrics? BaselineFit { get; init; }
            public BlendCandidateMetrics? BaselineConfirm { get; init; }
            public BlendCandidateMetrics? BestRaceLogLossFit { get; init; }
            public BlendCandidateMetrics? BestRaceLogLossConfirm { get; init; }
            public BlendCandidateMetrics? ConstrainedFit { get; init; }
            public BlendCandidateMetrics? ConstrainedConfirm { get; init; }
            public ErrorAnalysisReport? ErrorAnalysisFullTest { get; init; }
            public List<RerankerVariantReport> Rerankers { get; init; } = new();
        }

        internal sealed class Observation
        {
            public int RaceId { get; init; }
            public DateTime RaceDate { get; init; }
            public double[] ModelProbabilities { get; init; } = Array.Empty<double>();
            public double[] MarketProbabilities { get; init; } = Array.Empty<double>();
            public double[] Labels { get; init; } = Array.Empty<double>();
            public int[] MarketRanks { get; init; } = Array.Empty<int>();
            public string RaceType { get; init; } = "unknown";
            public string Surface { get; init; } = "unknown";
            public int RaceClass { get; init; }
            public double MarketEntropy { get; init; }
            /// <summary>
            /// No-vig industry starting-price probabilities on the same runner
            /// order as ModelProbabilities/MarketProbabilities. Zero means the
            /// runner had no usable SP.
            /// </summary>
            public double[] StartingPriceProbabilities { get; init; } = Array.Empty<double>();
            /// <summary>MarketPriceSourceCode: 1 anchor, 2 live, 3 opening, 0 none, -1 unknown.</summary>
            public int MarketSourceCode { get; init; } = -1;
            public double MarketAnchorCoverage { get; init; }
            public int FieldSize => ModelProbabilities.Length;
        }

        public static Report Run(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            string modelPath,
            DateTime devStart,
            DateTime devEnd,
            DateTime testStart,
            DateTime testEnd,
            Action<string>? log = null,
            DateTime? trainedThrough = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            log ??= Console.WriteLine;

            var model = JsonSerializer.Deserialize<TrainedModel>(File.ReadAllText(modelPath))
                ?? throw new InvalidOperationException("Could not deserialize the model.");
            var modelDirectory = Path.GetDirectoryName(modelPath);
            var memberModels = model.Members is { Count: > 0 }
                ? model.Members
                : new List<TrainedModel> { model };
            var members = new List<TrainedModelRuntime>();
            foreach (var member in memberModels)
            {
                var runtime = TrainedModelRuntime.FromModel(member, modelDirectory, out var status);
                if (runtime is null)
                {
                    throw new InvalidOperationException($"Could not load ensemble member: {status}");
                }

                members.Add(runtime);
            }

            log($"[calibration] {Path.GetFileName(modelPath)}: {members.Count} member(s)");

            var devIds = new HashSet<int>(repository.GetRaceIdsBetweenDates(devStart, devEnd));
            var testIds = new HashSet<int>(repository.GetRaceIdsBetweenDates(testStart, testEnd));
            var included = new HashSet<int>(devIds);
            included.UnionWith(testIds);
            log($"[calibration] preparing {devIds.Count} dev and {testIds.Count} test races; full history replay");
            var prepared = trainer.PrepareDataset(
                includeRaceIds: included,
                stateRaceWhitelist: null,
                includeIdentifiers: true,
                minimumRaceDate: null);

            var dev = new List<Observation>();
            var test = new List<Observation>();
            int skipped = 0;
            foreach (var race in prepared.Races)
            {
                var observation = BuildObservation(race, members, model.EnsembleCombination);
                if (observation is null)
                {
                    skipped++;
                    continue;
                }

                if (devIds.Contains(race.RaceId))
                {
                    dev.Add(observation);
                }
                else if (testIds.Contains(race.RaceId))
                {
                    test.Add(observation);
                }
            }

            // The persisted final artifact is retrained on train+dev, so its
            // recorded dev window is in-sample for it. Calibration must be
            // fitted only on races strictly after the artifact's training
            // cutoff; when no such dev races remain, split the untouched
            // test window chronologically (first 70% fit, rest confirm).
            if (trainedThrough.HasValue && devStart <= trainedThrough.Value)
            {
                var outOfSampleDev = dev
                    .Where(observation => observation.RaceDate.Date > trainedThrough.Value.Date)
                    .ToList();
                if (outOfSampleDev.Count > 0)
                {
                    log($"[calibration] fit window restricted to {outOfSampleDev.Count} dev races after training cutoff {trainedThrough.Value:yyyy-MM-dd}");
                    dev = outOfSampleDev;
                }
                else if (test.Count >= 2)
                {
                    int fitCount = Math.Max(1, (int)Math.Ceiling(test.Count * 0.7));
                    if (fitCount >= test.Count)
                    {
                        fitCount = test.Count - 1;
                    }

                    log($"[calibration] dev window is in-sample for this artifact; fitting on first {fitCount} test races and confirming on the remaining {test.Count - fitCount}");
                    dev = test.Take(fitCount).ToList();
                    test = test.Skip(fitCount).ToList();
                }
            }

            log($"[calibration] observations: dev {dev.Count}, test {test.Count}, skipped {skipped}");
            if (dev.Count == 0 || test.Count == 0)
            {
                throw new InvalidOperationException("Calibration evaluation produced an empty dev or test set.");
            }

            var report = new Report
            {
                ModelFile = Path.GetFileName(modelPath),
                DevStart = devStart,
                DevEnd = devEnd,
                TestStart = testStart,
                TestEnd = testEnd,
                DevRaces = dev.Count,
                TestRaces = test.Count,
                BaselineDev = Evaluate(dev),
                BaselineTest = Evaluate(test)
            };

            var global = FitPlatt(dev, (_, _) => true, "all");
            report.GlobalParameters.Add(global);
            report.GlobalPlattDev = EvaluateWithCalibration(dev, _ => new[] { global });
            report.GlobalPlattTest = EvaluateWithCalibration(test, _ => new[] { global });

            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, runnerIndex) =>
                        RankBucketForRank(observation.MarketRanks[runnerIndex]) == bucket,
                    $"rank-{bucket}",
                    fallback: global);
                report.RankBucketParameters.Add(parameters);
            }

            report.RankBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));
            report.RankBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));

            foreach (int bucket in new[] { 0, 1, 2 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, _) => FieldBucket(observation.FieldSize) == bucket,
                    $"field-{bucket}",
                    fallback: global);
                report.FieldBucketParameters.Add(parameters);
            }

            report.FieldBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));
            report.FieldBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));

            PopulateDiagnosticsAndMarketBuckets(
                report,
                dev,
                test,
                global,
                model.ProbabilityExponent > 0f ? model.ProbabilityExponent : 1d);

            // Context-dependent model-vs-market blend: the log-linear blend
            // exponents double as the model temperature and market weight.
            // Fit globally on dev, then per context bucket with shrinkage
            // toward the global fit; freeze all parameters for the out-of-time
            // test window.
            var globalBlend = FitBlend(dev, _ => true, "global", globalFallback: null, shrinkage: 0d);
            report.GlobalBlendParameters = globalBlend;
            report.GlobalBlendDev = EvaluateWithBlend(dev, _ => globalBlend);
            report.GlobalBlendTest = EvaluateWithBlend(test, _ => globalBlend);
            foreach (var bucket in BuildContextBuckets(dev).Keys.OrderBy(key => key, StringComparer.Ordinal))
            {
                var fitted = FitBlend(
                    dev,
                    observation => ContextBucketKey(observation) == bucket,
                    bucket,
                    globalFallback: globalBlend,
                    shrinkage: 0.01d);
                report.ContextBlendParameters.Add(fitted);
            }
            var contextBlendMap = report.ContextBlendParameters
                .ToDictionary(item => item.Bucket, StringComparer.Ordinal);
            report.ContextBlendDev = EvaluateWithBlend(
                dev,
                observation =>
                {
                    string key = ContextBucketKey(observation);
                    return contextBlendMap.TryGetValue(key, out var parameters) ? parameters : globalBlend;
                });
            report.ContextBlendTest = EvaluateWithBlend(
                test,
                observation =>
                {
                    string key = ContextBucketKey(observation);
                    return contextBlendMap.TryGetValue(key, out var parameters) ? parameters : globalBlend;
                });
            log($"[calibration] context blend global dev LL {report.GlobalBlendDev.RunnerLogLoss:F6}, test LL {report.GlobalBlendTest.RunnerLogLoss:F6} " +
                $"(a={globalBlend.ModelWeight:F3}, b={globalBlend.MarketWeight:F3}); context test LL {report.ContextBlendTest.RunnerLogLoss:F6} " +
                $"({report.ContextBlendParameters.Count} buckets)");

            log($"[calibration] baseline dev LL {report.BaselineDev.RunnerLogLoss:F6}, Brier {report.BaselineDev.Brier:F6}, race {report.BaselineDev.RaceLogLoss:F6}, top1 {report.BaselineDev.Top1Accuracy:P2}");
            log($"[calibration] global dev LL {report.GlobalPlattDev.RunnerLogLoss:F6}, Brier {report.GlobalPlattDev.Brier:F6}, test LL {report.GlobalPlattTest.RunnerLogLoss:F6}, Brier {report.GlobalPlattTest.Brier:F6}");
            log($"[calibration] rank-bucket dev LL {report.RankBucketPlattDev.RunnerLogLoss:F6}, Brier {report.RankBucketPlattDev.Brier:F6}, test LL {report.RankBucketPlattTest.RunnerLogLoss:F6}, Brier {report.RankBucketPlattTest.Brier:F6}");
            log($"[calibration] field-bucket dev LL {report.FieldBucketPlattDev.RunnerLogLoss:F6}, Brier {report.FieldBucketPlattDev.Brier:F6}, test LL {report.FieldBucketPlattTest.RunnerLogLoss:F6}, Brier {report.FieldBucketPlattTest.Brier:F6}");
            log($"[calibration] market-band dev LL {report.MarketProbabilityBucketPlattDev?.RunnerLogLoss:F6}, test LL {report.MarketProbabilityBucketPlattTest?.RunnerLogLoss:F6}");
            log($"[calibration] refined rank-bucket dev LL {report.RefinedRankBucketPlattDev?.RunnerLogLoss:F6}, test LL {report.RefinedRankBucketPlattTest?.RunnerLogLoss:F6}, test race {report.RefinedRankBucketPlattTest?.RaceLogLoss:F6}");
            log($"[calibration] rank->market stack dev LL {report.RankThenMarketBucketPlattDev?.RunnerLogLoss:F6}, test LL {report.RankThenMarketBucketPlattTest?.RunnerLogLoss:F6}, test race {report.RankThenMarketBucketPlattTest?.RaceLogLoss:F6}");
            log($"[calibration] field->rank stack dev LL {report.FieldThenRankBucketPlattDev?.RunnerLogLoss:F6}, test LL {report.FieldThenRankBucketPlattTest?.RunnerLogLoss:F6}, test race {report.FieldThenRankBucketPlattTest?.RaceLogLoss:F6}");
            log($"[calibration] field->rank->market stack dev LL {report.FieldThenRankThenMarketBucketPlattDev?.RunnerLogLoss:F6}, test LL {report.FieldThenRankThenMarketBucketPlattTest?.RunnerLogLoss:F6}, test race {report.FieldThenRankThenMarketBucketPlattTest?.RaceLogLoss:F6}");
            log($"[calibration] model-rank buckets dev LL {report.ModelRankBucketPlattDev?.RunnerLogLoss:F6}, test LL {report.ModelRankBucketPlattTest?.RunnerLogLoss:F6}, test race {report.ModelRankBucketPlattTest?.RaceLogLoss:F6}");
            foreach (var exponent in report.ProbabilityExponents)
            {
                log($"[calibration] exponent {exponent.Exponent:0.00} (current {report.CurrentProbabilityExponent:0.00}): " +
                    $"base test race {exponent.BaselineTest?.RaceLogLoss:F6}, runner {exponent.BaselineTest?.RunnerLogLoss:F6}; " +
                    $"rank test race {exponent.RankCalibratedTest?.RaceLogLoss:F6}, runner {exponent.RankCalibratedTest?.RunnerLogLoss:F6}, " +
                    $"dev runner {exponent.RankCalibratedDev?.RunnerLogLoss:F6}; " +
                    $"model-rank test race {exponent.ModelRankCalibratedTest?.RaceLogLoss:F6}, runner {exponent.ModelRankCalibratedTest?.RunnerLogLoss:F6}, " +
                    $"dev runner {exponent.ModelRankCalibratedDev?.RunnerLogLoss:F6}");
            }

            foreach (var source in report.SourceCalibrations)
            {
                log($"[calibration] source {source.Source}: dev/test races {source.DevRaces}/{source.TestRaces}; " +
                    $"baseline test race {source.BaselineTest?.RaceLogLoss:F6}, runner {source.BaselineTest?.RunnerLogLoss:F6}; " +
                    $"source-rank test race {source.RankCalibratedTest?.RaceLogLoss:F6}, runner {source.RankCalibratedTest?.RunnerLogLoss:F6}; " +
                    $"source-blend test race {source.BlendTest?.RaceLogLoss:F6}, runner {source.BlendTest?.RunnerLogLoss:F6} " +
                    $"(a={source.BlendParameters?.ModelWeight:F3}, b={source.BlendParameters?.MarketWeight:F3}); " +
                    $"model-rank test race {source.ModelRankBaselineTest?.RaceLogLoss:F6}, runner {source.ModelRankBaselineTest?.RunnerLogLoss:F6}; " +
                    $"model-rank-blend test race {source.ModelRankBlendTest?.RaceLogLoss:F6}, runner {source.ModelRankBlendTest?.RunnerLogLoss:F6} " +
                    $"(a={source.ModelRankBlendParameters?.ModelWeight:F3}, b={source.ModelRankBlendParameters?.MarketWeight:F3})");
            }

            log($"[calibration] model-rank + source blends dev race {report.ModelRankWithSourceBlendDev?.RaceLogLoss:F6}, " +
                $"runner {report.ModelRankWithSourceBlendDev?.RunnerLogLoss:F6}; " +
                $"test race {report.ModelRankWithSourceBlendTest?.RaceLogLoss:F6}, " +
                $"runner {report.ModelRankWithSourceBlendTest?.RunnerLogLoss:F6}");
            log($"[calibration] explanatory power: dev model R2 {report.BaselineDevInformation?.PseudoR2:F5} vs market {report.BaselineDevInformation?.MarketPseudoR2:F5} (delta {report.BaselineDevInformation?.DeltaR2:+0.00000;-0.00000;0.00000}); " +
                $"test model R2 {report.BaselineTestInformation?.PseudoR2:F5} vs market {report.BaselineTestInformation?.MarketPseudoR2:F5} (delta {report.BaselineTestInformation?.DeltaR2:+0.00000;-0.00000;0.00000})");
            log($"[calibration] starting-price baseline: dev race LL {report.StartingPriceDev?.RaceLogLoss:F6}, test race LL {report.StartingPriceTest?.RaceLogLoss:F6}; " +
                $"model-vs-SP delta R2 dev {report.StartingPriceDevInformation?.DeltaR2:+0.00000;-0.00000;0.00000}, test {report.StartingPriceTestInformation?.DeltaR2:+0.00000;-0.00000;0.00000}");
            LogMarketSourceBreakdown(report.TestByMarketSource, "test", log);
            log($"[calibration] closing-line: dev residual-vs-SP-move corr {report.DevClosingLine?.ResidualVsSpMoveCorrelation:F4}, " +
                $"test corr {report.TestClosingLine?.ResidualVsSpMoveCorrelation:F4}; " +
                $"test model top-pick mean SP log-odds move {report.TestClosingLine?.ModelTopPickAverageSpMoveLogOdds:+0.0000;-0.0000;0.0000} " +
                $"vs market favourite {report.TestClosingLine?.MarketFavouriteAverageSpMoveLogOdds:+0.0000;-0.0000;0.0000}, " +
                $"positive-move rate {report.TestClosingLine?.ModelTopPickPositiveMoveRate:P1}");
            log("[calibration] note: Anchor/Live rows use the T-N decision price; OpeningFallback rows use weaker opening odds. Judge live edge on Anchor/Live rows and against starting price.");

            return report;
        }

        /// <summary>
        /// Trains one fresh seed from a saved parameter template on the same
        /// train+dev window as the final artifact, then evaluates calibration
        /// on the test window using the same chronological 70/30 fit/confirm
        /// split as <see cref="Run"/>. Nothing is persisted or activated.
        /// </summary>
        public static Report RunFreshSeed(
            IConfiguration configuration,
            RacingRepository repository,
            MLParameter template,
            int seed,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var trainingStart = template.TrainingStartDate
                ?? configuration.GetValue<DateTime?>("Training:MinimumRaceDate")
                ?? new DateTime(2017, 1, 1);
            var dataEnd = template.TestEndDate ?? DateTime.Today;
            var allRaceIds = repository.GetRaceIdsWithOpeningPrice(trainingStart, dataEnd);
            if (allRaceIds.Count < 4)
            {
                throw new InvalidOperationException("Not enough eligible races for a fresh-seed calibration run.");
            }

            int testCount = template.TestRaceCount is > 0
                ? template.TestRaceCount.Value
                : Math.Max(1, (int)Math.Round(allRaceIds.Count * configuration.GetValue<double>("Training:TestFraction", 0.10)));
            int devCount = template.DevRaceCount is > 0
                ? template.DevRaceCount.Value
                : Math.Max(1, (int)Math.Round(allRaceIds.Count * configuration.GetValue<double>("Training:DevFraction", 0.10)));
            if (testCount + devCount >= allRaceIds.Count)
            {
                devCount = Math.Max(1, (allRaceIds.Count - testCount) / 2);
            }

            int testStartIndex = allRaceIds.Count - testCount;
            int devStartIndex = testStartIndex - devCount;
            if (devStartIndex <= 0)
            {
                throw new InvalidOperationException("Fresh-seed split has no training races.");
            }

            var trainingRaceIds = new HashSet<int>(allRaceIds.Take(devStartIndex));
            var devRaceIds = new HashSet<int>(allRaceIds.Skip(devStartIndex).Take(Math.Max(0, testStartIndex - devStartIndex)));
            var trainDevRaceIds = new HashSet<int>(trainingRaceIds);
            trainDevRaceIds.UnionWith(devRaceIds);
            var testRaceIds = new HashSet<int>(allRaceIds.Skip(testStartIndex));
            var allIncluded = new HashSet<int>(allRaceIds);

            log(
                $"[seed-cal] template row {template.Id}, seed {seed}: {allRaceIds.Count} eligible races " +
                $"(train {trainingRaceIds.Count}, dev {devRaceIds.Count}, train+dev {trainDevRaceIds.Count}, test {testRaceIds.Count})");

            var seedConfigBuilder = new ConfigurationBuilder().AddConfiguration(configuration);
            if (!string.IsNullOrWhiteSpace(template.FeatureBlocks))
            {
                seedConfigBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Training:FeatureBlocks"] = template.FeatureBlocks
                });
            }

            var seedConfig = seedConfigBuilder.Build();
            var trainer = new HyperparameterTrainer(seedConfig);
            bool keepUnpriced = configuration.GetValue<bool?>("Training:KeepUnpricedRunners") ?? false;
            var full = trainer.LoadEncodedTrainingDataset(
                includeRaceIds: allIncluded,
                includeIdentifiers: false,
                minimumRaceDate: null,
                requireMarketPrice: !keepUnpriced,
                metadataRaceIds: trainingRaceIds,
                marketBlind: template.MarketBlind ?? false);
            var finalView = HyperparameterTrainer.SplitDataset(full, trainDevRaceIds, testRaceIds);
            log(
                $"[seed-cal] encoded features {full.FeatureCount}; rows train+dev {finalView.TrainingRowCount}, test {finalView.ValidationRowCount}");

            var parameter = new MLParameter
            {
                RunDate = DateTime.UtcNow,
                Units = template.Units,
                Layers = template.Layers,
                Dropout = template.Dropout,
                LearningRate = template.LearningRate,
                Epochs = Math.Max(1, template.Epochs),
                BatchSize = template.BatchSize,
                Folds = 1,
                Objective = string.IsNullOrWhiteSpace(template.Objective) ? "RaceSoftmax" : template.Objective,
                MarketOffsetMode = template.MarketOffsetMode ?? "LogProb",
                MarketBlind = template.MarketBlind ?? false,
                RaceBatchSize = template.RaceBatchSize ?? 64,
                WinRateAlpha = template.WinRateAlpha,
                WinRateBeta = template.WinRateBeta,
                FeatureBlocks = template.FeatureBlocks,
                NormalizationMode = string.IsNullOrWhiteSpace(template.NormalizationMode)
                    ? "PerRaceSoftmax"
                    : template.NormalizationMode,
                Seed = seed
            };

            log(
                $"[seed-cal] training fresh seed {seed}: layers {parameter.Layers}, units {parameter.Units}, " +
                $"dropout {parameter.Dropout}, lr {parameter.LearningRate}, epochs {parameter.Epochs}");
            var started = DateTime.UtcNow;
            var training = trainer.Train(
                parameter,
                0,
                1,
                finalView,
                persistWeights: false,
                temperatureOverride: (float)(template.DevTemperature ?? template.TestTemperature ?? 1.0),
                earlyStopOnValidation: false);
            log($"[seed-cal] training finished in {(DateTime.UtcNow - started).TotalMinutes:F1} min; temperature {training.ValidationTemperature:F4}, offset {training.MarketOffsetScale:F4}");
            if (training.Model is null)
            {
                throw new InvalidOperationException("Fresh-seed training did not produce an in-memory model.");
            }

            var runtime = TrainedModelRuntime.FromModel(training.Model, out var status)
                ?? throw new InvalidOperationException($"Fresh-seed model could not be loaded for scoring: {status}");
            log($"[seed-cal] {status}");

            var observations = new List<Observation>();
            int skipped = 0;
            foreach (var race in finalView.ValidationRaces)
            {
                var observation = BuildObservationFromEncodedRace(race, runtime);
                if (observation is null)
                {
                    skipped++;
                    continue;
                }

                observations.Add(observation);
            }

            if (observations.Count < 2)
            {
                throw new InvalidOperationException("Fresh-seed calibration produced an empty test set.");
            }

            int fitCount = Math.Max(1, (int)Math.Ceiling(observations.Count * 0.7));
            if (fitCount >= observations.Count)
            {
                fitCount = observations.Count - 1;
            }

            var dev = observations.Take(fitCount).ToList();
            var test = observations.Skip(fitCount).ToList();
            log(
                $"[seed-cal] observations: test total {observations.Count}, fit {dev.Count}, confirm {test.Count}, skipped {skipped}");

            var report = new Report
            {
                ModelFile = $"fresh-seed-{seed}",
                FreshSeed = seed,
                TemplateParameterId = template.Id,
                DevStart = template.DevStartDate ?? trainingStart,
                DevEnd = template.DevEndDate ?? dataEnd,
                TestStart = template.TestStartDate ?? dataEnd,
                TestEnd = dataEnd,
                DevRaces = dev.Count,
                TestRaces = test.Count,
                BaselineDev = Evaluate(dev),
                BaselineTest = Evaluate(test)
            };

            var global = FitPlatt(dev, (_, _) => true, "all");
            report.GlobalParameters.Add(global);
            report.GlobalPlattDev = EvaluateWithCalibration(dev, _ => new[] { global });
            report.GlobalPlattTest = EvaluateWithCalibration(test, _ => new[] { global });

            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, runnerIndex) =>
                        RankBucketForRank(observation.MarketRanks[runnerIndex]) == bucket,
                    $"rank-{bucket}",
                    fallback: global);
                report.RankBucketParameters.Add(parameters);
            }

            report.RankBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));
            report.RankBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));

            foreach (int bucket in new[] { 0, 1, 2 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, _) => FieldBucket(observation.FieldSize) == bucket,
                    $"field-{bucket}",
                    fallback: global);
                report.FieldBucketParameters.Add(parameters);
            }

            report.FieldBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));
            report.FieldBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));

            PopulateDiagnosticsAndMarketBuckets(
                report,
                dev,
                test,
                global,
                training.Model.ProbabilityExponent > 0f ? training.Model.ProbabilityExponent : 1d);

            log($"[seed-cal] baseline fit raceLL {report.BaselineDev.RaceLogLoss:F6}, top1 {report.BaselineDev.Top1Accuracy:P2}, confirm raceLL {report.BaselineTest.RaceLogLoss:F6}, top1 {report.BaselineTest.Top1Accuracy:P2}");
            log($"[seed-cal] global confirm raceLL {report.GlobalPlattTest.RaceLogLoss:F6}, top1 {report.GlobalPlattTest.Top1Accuracy:P2}");
            log($"[seed-cal] field-bucket confirm raceLL {report.FieldBucketPlattTest.RaceLogLoss:F6}, top1 {report.FieldBucketPlattTest.Top1Accuracy:P2}");
            log($"[seed-cal] rank-bucket confirm raceLL {report.RankBucketPlattTest.RaceLogLoss:F6}, top1 {report.RankBucketPlattTest.Top1Accuracy:P2}");
            log($"[seed-cal] market-band confirm raceLL {report.MarketProbabilityBucketPlattTest?.RaceLogLoss:F6}, " +
                $"prior-vs-actual confirm delta {report.BaselineTestInformation?.DeltaR2:+0.00000;-0.00000;0.00000}");
            log($"[seed-cal] starting-price confirm raceLL {report.StartingPriceTest?.RaceLogLoss:F6}, " +
                $"model-vs-SP delta R2 {report.StartingPriceTestInformation?.DeltaR2:+0.00000;-0.00000;0.00000}");
            LogMarketSourceBreakdown(report.TestByMarketSource, "seed-cal", log);
            log($"[seed-cal] closing-line confirm corr {report.TestClosingLine?.ResidualVsSpMoveCorrelation:F4}, " +
                $"top-pick mean SP move {report.TestClosingLine?.ModelTopPickAverageSpMoveLogOdds:+0.0000;-0.0000;0.0000}");
            return report;
        }

        private static Observation? BuildObservationFromEncodedRace(
            HyperparameterTrainer.RaceExample race,
            TrainedModelRuntime runtime)
        {
            var runners = race.Runners;
            if (runners.Count < 2)
            {
                return null;
            }

            if (!runtime.TryPredictEncodedRace(runners, out var probabilities) ||
                probabilities.Length != runners.Count)
            {
                return null;
            }

            var indices = new List<int>(runners.Count);
            var market = new List<double>(runners.Count);
            for (int i = 0; i < runners.Count; i++)
            {
                var runner = runners[i];
                if (!runner.HasMarketPrice || runner.MarketProbability <= 1e-6)
                {
                    continue;
                }

                indices.Add(i);
                market.Add(runner.MarketProbability);
            }

            if (indices.Count < 2)
            {
                return null;
            }

            bool hasWinner = indices.Any(index => runners[index].FinishPosition == 1);
            if (!hasWinner)
            {
                return null;
            }

            double modelSum = indices.Sum(index => Math.Max(0d, probabilities[index]));
            double marketSum = market.Sum();
            if (modelSum <= 0d || marketSum <= 0d || !double.IsFinite(modelSum) || !double.IsFinite(marketSum))
            {
                return null;
            }

            var modelProbabilities = new double[indices.Count];
            var marketProbabilities = new double[indices.Count];
            var startingPriceProbabilities = new double[indices.Count];
            var labels = new double[indices.Count];

            for (int k = 0; k < indices.Count; k++)
            {
                int index = indices[k];
                modelProbabilities[k] = Math.Max(0d, probabilities[index]) / modelSum;
                marketProbabilities[k] = market[k] / marketSum;
                labels[k] = runners[index].FinishPosition == 1 ? 1d : 0d;
            }

            var startingPrices = new decimal?[indices.Count];
            for (int k = 0; k < indices.Count; k++)
            {
                int index = indices[k];
                startingPrices[k] = runners[index].StartingPriceDecimal is decimal sp && sp > 1m
                    ? sp
                    : null;
            }

            var spBook = MarketBookProbabilities.FromDecimalPrices(startingPrices);
            for (int k = 0; k < spBook.Length; k++)
            {
                startingPriceProbabilities[k] = spBook[k];
            }

            var ranks = Enumerable.Range(0, marketProbabilities.Length)
                .OrderByDescending(i => marketProbabilities[i])
                .Select((index, rank) => (index, rank))
                .ToArray();
            var marketRanks = new int[marketProbabilities.Length];
            foreach (var (index, rank) in ranks)
            {
                marketRanks[index] = rank + 1;
            }

            return new Observation
            {
                RaceId = race.RaceId,
                RaceDate = race.RaceDate,
                ModelProbabilities = modelProbabilities,
                MarketProbabilities = marketProbabilities,
                Labels = labels,
                MarketRanks = marketRanks,
                StartingPriceProbabilities = startingPriceProbabilities,
                MarketSourceCode = -1,
                MarketAnchorCoverage = 0d
            };
        }

        public static MarketBlendBenchmarkReport RunMarketBlendAndErrorAnalysis(
            IConfiguration configuration,
            RacingRepository repository,
            HyperparameterTrainer trainer,
            MLParameter template,
            string modelPath,
            DateTime testStart,
            DateTime testEnd,
            Action<string>? log = null)
        {
            if (configuration is null) throw new ArgumentNullException(nameof(configuration));
            if (repository is null) throw new ArgumentNullException(nameof(repository));
            if (trainer is null) throw new ArgumentNullException(nameof(trainer));
            if (template is null) throw new ArgumentNullException(nameof(template));
            log ??= Console.WriteLine;

            var model = JsonSerializer.Deserialize<TrainedModel>(File.ReadAllText(modelPath))
                ?? throw new InvalidOperationException("Could not deserialize the model.");
            var modelDirectory = Path.GetDirectoryName(modelPath);
            var memberModels = model.Members is { Count: > 0 }
                ? model.Members
                : new List<TrainedModel> { model };
            var members = new List<TrainedModelRuntime>();
            foreach (var member in memberModels)
            {
                var runtime = TrainedModelRuntime.FromModel(member, modelDirectory, out var status);
                if (runtime is null)
                {
                    throw new InvalidOperationException($"Could not load ensemble member: {status}");
                }

                members.Add(runtime);
            }

            var testIds = new HashSet<int>(repository.GetRaceIdsBetweenDates(testStart, testEnd));
            log($"[market-test] {Path.GetFileName(modelPath)}: {members.Count} member(s), {testIds.Count} test races; full history replay");
            var prepared = trainer.PrepareDataset(
                includeRaceIds: testIds,
                stateRaceWhitelist: null,
                includeIdentifiers: false,
                minimumRaceDate: null);

            var observations = new List<Observation>();
            int skipped = 0;
            foreach (var race in prepared.Races)
            {
                var observation = BuildObservation(race, members, model.EnsembleCombination);
                if (observation is null)
                {
                    skipped++;
                    continue;
                }

                observations.Add(observation);
            }

            if (observations.Count < 4)
            {
                throw new InvalidOperationException("Market blend/error analysis produced too few observations.");
            }

            int fitCount = Math.Max(1, (int)Math.Ceiling(observations.Count * 0.7d));
            if (fitCount >= observations.Count)
            {
                fitCount = observations.Count - 1;
            }

            var fit = observations.Take(fitCount).ToList();
            var confirm = observations.Skip(fitCount).ToList();
            log($"[market-test] observations: full {observations.Count}, fit {fit.Count}, confirm {confirm.Count}, skipped {skipped}");

            var baselineFit = EvaluateBlendMetrics(fit, 1d, 0d);
            var baselineConfirm = EvaluateBlendMetrics(confirm, 1d, 0d);
            var candidates = new List<(double A, double C)>();
            for (double a = 0; a <= 150; a += 10)
            {
                for (double c = 0; c <= 150; c += 10)
                {
                    if (a == 0 && c == 0)
                    {
                        continue;
                    }

                    candidates.Add((a / 100d, c / 100d));
                }
            }

            var bestRaceLoss = (A: 1d, C: 0d, Metrics: baselineFit);
            foreach (var candidate in candidates)
            {
                var metrics = EvaluateBlendMetrics(fit, candidate.A, candidate.C);
                if (metrics.RaceLogLoss < bestRaceLoss.Metrics.RaceLogLoss)
                {
                    bestRaceLoss = (candidate.A, candidate.C, metrics);
                }
            }

            for (double da = -0.08; da <= 0.081; da += 0.02)
            {
                for (double dc = -0.08; dc <= 0.081; dc += 0.02)
                {
                    double a = Math.Max(0d, bestRaceLoss.A + da);
                    double c = Math.Max(0d, bestRaceLoss.C + dc);
                    if (a <= 0 && c <= 0)
                    {
                        continue;
                    }

                    var metrics = EvaluateBlendMetrics(fit, a, c);
                    if (metrics.RaceLogLoss < bestRaceLoss.Metrics.RaceLogLoss)
                    {
                        bestRaceLoss = (a, c, metrics);
                    }
                }
            }

            var constrainedFit = (A: 1d, C: 0d, Metrics: baselineFit);
            foreach (var candidate in candidates)
            {
                var metrics = EvaluateBlendMetrics(fit, candidate.A, candidate.C);
                if (metrics.RaceLogLoss > baselineFit.RaceLogLoss + 1e-9 ||
                    metrics.RunnerLogLoss > baselineFit.RunnerLogLoss + 1e-9)
                {
                    continue;
                }

                if (metrics.Top1Accuracy > constrainedFit.Metrics.Top1Accuracy + 1e-9 ||
                    (Math.Abs(metrics.Top1Accuracy - constrainedFit.Metrics.Top1Accuracy) <= 1e-9 &&
                     metrics.RaceLogLoss < constrainedFit.Metrics.RaceLogLoss))
                {
                    constrainedFit = (candidate.A, candidate.C, metrics);
                }
            }

            var bestRaceConfirm = EvaluateBlendMetrics(confirm, bestRaceLoss.A, bestRaceLoss.C);
            var constrainedConfirm = EvaluateBlendMetrics(confirm, constrainedFit.A, constrainedFit.C);
            log($"[market-test] fit baseline race LL {baselineFit.RaceLogLoss:F6}, top1 {baselineFit.Top1Accuracy:P2}");
            log($"[market-test] best LL blend (a={bestRaceLoss.A:F2}, market={bestRaceLoss.C:F2}) confirm race LL {bestRaceConfirm.RaceLogLoss:F6}, top1 {bestRaceConfirm.Top1Accuracy:P2}, runner LL {bestRaceConfirm.RunnerLogLoss:F6}");
            log($"[market-test] constrained top1 blend (a={constrainedFit.A:F2}, market={constrainedFit.C:F2}) confirm race LL {constrainedConfirm.RaceLogLoss:F6}, top1 {constrainedConfirm.Top1Accuracy:P2}, runner LL {constrainedConfirm.RunnerLogLoss:F6}, confirm raw top1 {baselineConfirm.Top1Accuracy:P2}");

            var errorAnalysis = BuildErrorAnalysis(observations);
            log($"[market-test] full test top1 {errorAnalysis.ModelTop1Accuracy:P2} vs market {errorAnalysis.MarketTop1Accuracy:P2}, top3 {errorAnalysis.ModelTop3Accuracy:P2} vs {errorAnalysis.MarketTop3Accuracy:P2}; winner in top3 not top1 {errorAnalysis.WinnerInTop3NotTop1}; disagree {errorAnalysis.DisagreementRaces}, model correct {errorAnalysis.ModelCorrectWhenDisagree:P2} vs market {errorAnalysis.MarketCorrectWhenDisagree:P2}");

            var rerankers = new List<RerankerVariantReport>();
            foreach (int k in new[] { 3, 5 })
            {
                var reranker = EvaluateTopKReranker(fit, confirm, k);
                rerankers.Add(reranker);
                log($"[market-test] reranker top{k}: confirm top1 {reranker.RerankerConfirmTop1Accuracy:P2} vs baseline {reranker.BaselineConfirmTop1Accuracy:P2} (delta {reranker.DeltaConfirmTop1:+0.00%;-0.00%;0.00%}) over {reranker.ConfirmRaces} races; train races {reranker.TrainRaces}");
            }

            return new MarketBlendBenchmarkReport
            {
                ModelFile = Path.GetFileName(modelPath),
                TemplateParameterId = template.Id,
                TestStart = testStart,
                TestEnd = testEnd,
                FitRaces = fit.Count,
                ConfirmRaces = confirm.Count,
                BaselineFit = ToBlendCandidate(1d, 0d, baselineFit),
                BaselineConfirm = ToBlendCandidate(1d, 0d, baselineConfirm),
                BestRaceLogLossFit = ToBlendCandidate(bestRaceLoss.A, bestRaceLoss.C, bestRaceLoss.Metrics),
                BestRaceLogLossConfirm = ToBlendCandidate(bestRaceLoss.A, bestRaceLoss.C, bestRaceConfirm),
                ConstrainedFit = ToBlendCandidate(constrainedFit.A, constrainedFit.C, constrainedFit.Metrics),
                ConstrainedConfirm = ToBlendCandidate(constrainedFit.A, constrainedFit.C, constrainedConfirm),
                ErrorAnalysisFullTest = errorAnalysis,
                Rerankers = rerankers
            };
        }

        private static BlendCandidateMetrics ToBlendCandidate(
            double a,
            double c,
            RaceEvaluationMetrics metrics)
        {
            return new BlendCandidateMetrics
            {
                ModelWeight = a,
                MarketWeight = c,
                Metrics = metrics
            };
        }

        private static RerankerVariantReport EvaluateTopKReranker(
            IReadOnlyList<Observation> fit,
            IReadOnlyList<Observation> confirm,
            int k)
        {
            const int featureCount = 7;
            var weights = new double[featureCount];
            int trainRaces = 0;
            for (int epoch = 0; epoch < 120; epoch++)
            {
                foreach (var observation in fit)
                {
                    var candidates = GetTopCandidates(observation, k);
                    int winnerPos = -1;
                    for (int i = 0; i < candidates.Count; i++)
                    {
                        if (observation.Labels[candidates[i]] >= 0.5)
                        {
                            winnerPos = i;
                            break;
                        }
                    }

                    if (winnerPos < 0)
                    {
                        continue;
                    }

                    if (epoch == 0)
                    {
                        trainRaces++;
                    }

                    var features = candidates.Select(index => BuildRerankerFeatures(observation, index, k)).ToList();
                    var scores = features.Select(vector => Dot(weights, vector)).ToArray();
                    double max = scores.Max();
                    double sum = scores.Sum(score => Math.Exp(score - max));
                    for (int i = 0; i < features.Count; i++)
                    {
                        double gradient = Math.Exp(scores[i] - max) / sum - (i == winnerPos ? 1d : 0d);
                        for (int f = 0; f < featureCount; f++)
                        {
                            weights[f] -= 0.05 * (gradient * features[i][f] + (f == 0 ? 0d : 0.001 * weights[f]));
                        }
                    }
                }
            }

            int baselineCorrect = 0;
            int rerankerCorrect = 0;
            foreach (var observation in confirm)
            {
                int baselineTop = Enumerable.Range(0, observation.Labels.Length)
                    .OrderByDescending(index => observation.ModelProbabilities[index])
                    .First();
                if (observation.Labels[baselineTop] >= 0.5)
                {
                    baselineCorrect++;
                }

                var candidates = GetTopCandidates(observation, k);
                int chosen = candidates
                    .OrderByDescending(index => Dot(weights, BuildRerankerFeatures(observation, index, k)))
                    .First();
                if (observation.Labels[chosen] >= 0.5)
                {
                    rerankerCorrect++;
                }
            }

            double baseline = confirm.Count == 0 ? 0d : (double)baselineCorrect / confirm.Count;
            double reranker = confirm.Count == 0 ? 0d : (double)rerankerCorrect / confirm.Count;
            return new RerankerVariantReport
            {
                CandidateCount = k,
                TrainRaces = trainRaces,
                ConfirmRaces = confirm.Count,
                BaselineConfirmTop1Accuracy = baseline,
                RerankerConfirmTop1Accuracy = reranker,
                DeltaConfirmTop1 = reranker - baseline,
                BaselineConfirmCorrect = baselineCorrect,
                RerankerConfirmCorrect = rerankerCorrect,
                Weights = weights.ToList()
            };
        }

        private static List<int> GetTopCandidates(Observation observation, int k)
        {
            return Enumerable.Range(0, observation.Labels.Length)
                .OrderByDescending(index => observation.ModelProbabilities[index])
                .Take(Math.Min(k, observation.Labels.Length))
                .ToList();
        }

        private static double[] BuildRerankerFeatures(Observation observation, int candidateIndex, int k)
        {
            var ranked = Enumerable.Range(0, observation.Labels.Length)
                .OrderByDescending(index => observation.ModelProbabilities[index])
                .ToList();
            int modelRank = ranked.IndexOf(candidateIndex) + 1;
            int marketRank = observation.MarketRanks[candidateIndex];
            double modelProbability = Math.Max(observation.ModelProbabilities[candidateIndex], 1e-12);
            double marketProbability = Math.Max(observation.MarketProbabilities[candidateIndex], 1e-12);
            return new[]
            {
                1d,
                Math.Log(modelProbability),
                Math.Log(marketProbability),
                modelRank == 1 ? 1d : 0d,
                marketRank == 1 ? 1d : 0d,
                modelProbability,
                marketProbability
            };
        }

        private static double Dot(double[] left, double[] right)
        {
            double sum = 0d;
            for (int i = 0; i < left.Length && i < right.Length; i++)
            {
                sum += left[i] * right[i];
            }

            return sum;
        }

        private static RaceEvaluationMetrics EvaluateBlendMetrics(
            IReadOnlyList<Observation> observations,
            double modelWeight,
            double marketWeight)
        {
            var raceIds = new List<int>();
            var predictions = new List<float>();
            var labels = new List<float>();
            foreach (var observation in observations)
            {
                int count = observation.Labels.Length;
                var logs = new double[count];
                double max = double.NegativeInfinity;
                for (int i = 0; i < count; i++)
                {
                    double value = modelWeight * Math.Log(Math.Max(observation.ModelProbabilities[i], 1e-12)) +
                                   marketWeight * Math.Log(Math.Max(observation.MarketProbabilities[i], 1e-12));
                    logs[i] = value;
                    if (value > max)
                    {
                        max = value;
                    }
                }

                double sum = 0;
                for (int i = 0; i < count; i++)
                {
                    logs[i] = Math.Exp(logs[i] - max);
                    sum += logs[i];
                }

                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    continue;
                }

                for (int i = 0; i < count; i++)
                {
                    raceIds.Add(observation.RaceId);
                    predictions.Add((float)(logs[i] / sum));
                    labels.Add((float)observation.Labels[i]);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static ErrorAnalysisReport BuildErrorAnalysis(IReadOnlyList<Observation> observations)
        {
            int top1 = 0;
            int top3 = 0;
            int marketTop1 = 0;
            int marketTop3 = 0;
            int winnerInTop3NotTop1 = 0;
            int winnerOutsideTop3 = 0;
            int disagreement = 0;
            int modelCorrectDisagree = 0;
            int marketCorrectDisagree = 0;
            int modelOnly = 0;
            int marketOnly = 0;
            var topGapBuckets = new Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)>
            {
                ["<0.02"] = default,
                ["0.02-0.05"] = default,
                ["0.05-0.10"] = default,
                [">=0.10"] = default
            };
            var rankBuckets = new Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)>
            {
                ["1"] = default,
                ["2"] = default,
                ["3"] = default,
                ["4-6"] = default,
                ["7+"] = default
            };
            var fieldBuckets = new Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)>
            {
                ["<=8"] = default,
                ["9-12"] = default,
                ["13+"] = default
            };

            static void Increment(Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)> dict,
                string key, bool modelCorrect, bool marketCorrect, bool inTop3NotTop1)
            {
                var current = dict[key];
                dict[key] = (
                    current.Races + 1,
                    current.Model + (modelCorrect ? 1 : 0),
                    current.Market + (marketCorrect ? 1 : 0),
                    current.Top3NotTop1 + (inTop3NotTop1 ? 1 : 0));
            }

            foreach (var observation in observations)
            {
                int count = observation.Labels.Length;
                var ranked = Enumerable.Range(0, count)
                    .OrderByDescending(i => observation.ModelProbabilities[i])
                    .ToList();
                var marketRanked = Enumerable.Range(0, count)
                    .OrderByDescending(i => observation.MarketProbabilities[i])
                    .ToList();
                int winner = -1;
                for (int i = 0; i < count; i++)
                {
                    if (observation.Labels[i] >= 0.5)
                    {
                        winner = i;
                        break;
                    }
                }

                if (winner < 0)
                {
                    continue;
                }

                bool modelCorrect = ranked[0] == winner;
                bool modelTop3 = ranked.Take(Math.Min(3, count)).Contains(winner);
                bool marketCorrect = marketRanked[0] == winner;
                bool marketInTop3 = marketRanked.Take(Math.Min(3, count)).Contains(winner);
                bool inTop3NotTop1 = modelTop3 && !modelCorrect;
                if (modelCorrect) top1++;
                if (modelTop3) top3++;
                if (marketCorrect) marketTop1++;
                if (marketInTop3) marketTop3++;
                if (inTop3NotTop1) winnerInTop3NotTop1++;
                if (!modelTop3) winnerOutsideTop3++;
                bool disagree = ranked[0] != marketRanked[0];
                if (disagree)
                {
                    disagreement++;
                    if (modelCorrect) modelCorrectDisagree++;
                    if (marketCorrect) marketCorrectDisagree++;
                }

                if (modelCorrect && !marketCorrect) modelOnly++;
                if (!modelCorrect && marketCorrect) marketOnly++;

                double p1 = observation.ModelProbabilities[ranked[0]];
                double p2 = count > 1 ? observation.ModelProbabilities[ranked[1]] : 0d;
                double gap = p1 - p2;
                string gapKey = gap < 0.02 ? "<0.02" : gap < 0.05 ? "0.02-0.05" : gap < 0.10 ? "0.05-0.10" : ">=0.10";
                string rankKey = observation.MarketRanks[winner] switch
                {
                    1 => "1",
                    2 => "2",
                    3 => "3",
                    <= 6 => "4-6",
                    _ => "7+"
                };
                string fieldKey = count <= 8 ? "<=8" : count <= 12 ? "9-12" : "13+";
                Increment(topGapBuckets, gapKey, modelCorrect, marketCorrect, inTop3NotTop1);
                Increment(rankBuckets, rankKey, modelCorrect, marketCorrect, inTop3NotTop1);
                Increment(fieldBuckets, fieldKey, modelCorrect, marketCorrect, inTop3NotTop1);
            }

            static List<ErrorBucket> BuildBuckets(Dictionary<string, (int Races, int Model, int Market, int Top3NotTop1)> source)
            {
                return source.Select(pair => new ErrorBucket
                {
                    Bucket = pair.Key,
                    RaceCount = pair.Value.Races,
                    ModelTop1Accuracy = pair.Value.Races == 0 ? 0 : (double)pair.Value.Model / pair.Value.Races,
                    MarketTop1Accuracy = pair.Value.Races == 0 ? 0 : (double)pair.Value.Market / pair.Value.Races,
                    WinnerInTop3NotTop1 = pair.Value.Top3NotTop1
                }).ToList();
            }

            return new ErrorAnalysisReport
            {
                RaceCount = observations.Count,
                ModelTop1Accuracy = observations.Count == 0 ? 0 : (double)top1 / observations.Count,
                ModelTop3Accuracy = observations.Count == 0 ? 0 : (double)top3 / observations.Count,
                MarketTop1Accuracy = observations.Count == 0 ? 0 : (double)marketTop1 / observations.Count,
                MarketTop3Accuracy = observations.Count == 0 ? 0 : (double)marketTop3 / observations.Count,
                Top1GivenTop3 = top3 == 0 ? 0 : (double)top1 / top3,
                Top1Wrong = observations.Count - top1,
                WinnerInTop3NotTop1 = winnerInTop3NotTop1,
                WinnerOutsideTop3 = winnerOutsideTop3,
                DisagreementRaces = disagreement,
                ModelCorrectWhenDisagree = disagreement == 0 ? 0 : (double)modelCorrectDisagree / disagreement,
                MarketCorrectWhenDisagree = disagreement == 0 ? 0 : (double)marketCorrectDisagree / disagreement,
                ModelOnlyCorrect = modelOnly,
                MarketOnlyCorrect = marketOnly,
                ByTopGap = BuildBuckets(topGapBuckets),
                ByWinnerMarketRank = BuildBuckets(rankBuckets),
                ByFieldSize = BuildBuckets(fieldBuckets)
            };
        }

        private static Observation? BuildObservation(
            HyperparameterTrainer.TrainingDataset.PreparedDataset.PreparedRace race,
            IReadOnlyList<TrainedModelRuntime> members,
            string? ensembleCombination)
        {
            var rows = race.Rows;
            if (rows.Count < 2 || members.Count == 0)
            {
                return null;
            }

            var rowDicts = rows
                .Select(row => (IDictionary<string, object?>)row)
                .ToList();
            var memberProbabilities = new List<double[]>(members.Count);
            foreach (var member in members)
            {
                if (!member.TryPredictRace(rowDicts, out var probabilities) ||
                    probabilities.Length != rows.Count)
                {
                    return null;
                }

                memberProbabilities.Add(probabilities);
            }

            var indices = new List<int>(rows.Count);
            var market = new List<double>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].TryGetValue("MarketProbMissing", out var missing) &&
                    missing is bool isMissing && isMissing)
                {
                    continue;
                }

                if (!TryGetDouble(rows[i], "MarketImpliedProb", out var probability) ||
                    probability <= 1e-6)
                {
                    continue;
                }

                indices.Add(i);
                market.Add(probability);
            }

            if (indices.Count < 2)
            {
                return null;
            }

            bool hasWinner = indices.Any(index =>
                rows[index].TryGetValue("FinishPos", out var finish) &&
                finish is not null &&
                HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(
                    finish,
                    out var position) &&
                position == 1);
            if (!hasWinner)
            {
                return null;
            }

            // Match live inference: combine member probabilities with the
            // artifact's configured rule (arithmetic or geometric), after each
            // member is first renormalised over the priced subset.
            var normalizedMembers = new List<double[]>(memberProbabilities.Count);
            foreach (var member in memberProbabilities)
            {
                double memberSum = 0;
                foreach (int index in indices)
                {
                    memberSum += Math.Max(0, member[index]);
                }

                if (memberSum <= 0)
                {
                    return null;
                }

                var normalized = new double[indices.Count];
                for (int k = 0; k < indices.Count; k++)
                {
                    normalized[k] = Math.Max(0, member[indices[k]]) / memberSum;
                }

                normalizedMembers.Add(normalized);
            }

            bool arithmetic = string.Equals(
                ensembleCombination,
                TrainedModel.ArithmeticEnsembleCombination,
                StringComparison.OrdinalIgnoreCase);
            var modelProbabilities = new double[indices.Count];
            double maxLog = double.NegativeInfinity;
            for (int k = 0; k < indices.Count; k++)
            {
                if (arithmetic)
                {
                    double sum = 0;
                    foreach (var member in normalizedMembers)
                    {
                        sum += member[k];
                    }

                    modelProbabilities[k] = sum / normalizedMembers.Count;
                }
                else
                {
                    double logSum = 0;
                    foreach (var member in normalizedMembers)
                    {
                        logSum += Math.Log(Math.Max(member[k], 1e-12));
                    }

                    modelProbabilities[k] = logSum / normalizedMembers.Count;
                    if (modelProbabilities[k] > maxLog)
                    {
                        maxLog = modelProbabilities[k];
                    }
                }
            }

            double modelSum = 0;
            if (arithmetic)
            {
                for (int k = 0; k < modelProbabilities.Length; k++)
                {
                    modelSum += modelProbabilities[k];
                }
            }
            else
            {
                for (int k = 0; k < modelProbabilities.Length; k++)
                {
                    modelProbabilities[k] = Math.Exp(modelProbabilities[k] - maxLog);
                    modelSum += modelProbabilities[k];
                }
            }

            if (modelSum <= 0 || !double.IsFinite(modelSum))
            {
                return null;
            }

            for (int k = 0; k < modelProbabilities.Length; k++)
            {
                modelProbabilities[k] /= modelSum;
            }

            double marketSum = market.Sum();
            if (marketSum <= 0)
            {
                return null;
            }

            var marketProbabilities = market.Select(value => value / marketSum).ToArray();
            var ranks = Enumerable.Range(0, marketProbabilities.Length)
                .OrderByDescending(i => marketProbabilities[i])
                .Select((index, rank) => (index, rank))
                .ToArray();
            var marketRanks = new int[marketProbabilities.Length];
            foreach (var (index, rank) in ranks)
            {
                marketRanks[index] = rank + 1;
            }

            var labels = new double[indices.Count];
            for (int k = 0; k < indices.Count; k++)
            {
                int index = indices[k];
                labels[k] = rows[index].TryGetValue("FinishPos", out var finish) &&
                            finish is not null &&
                            HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(
                                finish,
                                out var position) &&
                            position == 1
                    ? 1d
                    : 0d;
            }

            DateTime raceDate = rows[0].TryGetValue("RaceDate", out var raceDateValue) &&
                                raceDateValue is DateTime parsedRaceDate
                ? parsedRaceDate
                : default;
            int marketSourceCode = -1;
            if (rows[0].TryGetValue("MarketPriceSourceCode", out var sourceValue) &&
                sourceValue is not null &&
                HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(
                    sourceValue,
                    out var parsedSource))
            {
                marketSourceCode = parsedSource;
            }

            double marketAnchorCoverage = 0d;
            if (TryGetDouble(rows[0], "MarketAnchorCoverage", out var coverageValue))
            {
                marketAnchorCoverage = coverageValue;
            }

            var startingPriceBook = new List<decimal?>(indices.Count);
            for (int k = 0; k < indices.Count; k++)
            {
                int index = indices[k];
                startingPriceBook.Add(
                    TryGetDouble(rows[index], "SP_Decimal", out var spValue) && spValue > 1d
                        ? (decimal)spValue
                        : null);
            }

            var startingPriceProbabilities = MarketBookProbabilities.FromDecimalPrices(startingPriceBook);
            string raceType = rows[0].TryGetValue("RaceType", out var raceTypeValue)
                ? (raceTypeValue?.ToString() ?? "unknown").Trim().ToLowerInvariant()
                : "unknown";
            string surfaceRaw = rows[0].TryGetValue("Surface", out var surfaceValue)
                ? (surfaceValue?.ToString() ?? "unknown").Trim().ToLowerInvariant()
                : "unknown";
            string surface = surfaceRaw.Contains("all") || surfaceRaw.Contains("standard") || surfaceRaw.Contains("dirt")
                ? "allweather"
                : surfaceRaw.Contains("turf") ? "turf" : "unknown";
            int raceClass = 0;
            if (rows[0].TryGetValue("Class", out var classValue) && classValue is not null)
            {
                HyperparameterTrainer.TrainingDataset.PreparedDataset.TryConvertToInt32(classValue, out raceClass);
            }
            double entropy = 0d;
            if (marketProbabilities.Length > 1)
            {
                double maxEntropy = Math.Log(marketProbabilities.Length);
                foreach (var probability in marketProbabilities)
                {
                    if (probability > 0d)
                    {
                        entropy -= probability * Math.Log(probability);
                    }
                }
                entropy = maxEntropy > 0d ? Math.Clamp(entropy / maxEntropy, 0d, 1d) : 0d;
            }
            return new Observation
            {
                RaceId = race.RaceId,
                RaceDate = raceDate,
                ModelProbabilities = modelProbabilities,
                MarketProbabilities = marketProbabilities,
                Labels = labels,
                MarketRanks = marketRanks,
                RaceType = string.IsNullOrWhiteSpace(raceType) ? "unknown" : raceType,
                Surface = surface,
                RaceClass = raceClass,
                MarketEntropy = entropy,
                StartingPriceProbabilities = startingPriceProbabilities,
                MarketSourceCode = marketSourceCode,
                MarketAnchorCoverage = marketAnchorCoverage
            };
        }

        private static Dictionary<string, int> BuildContextBuckets(IReadOnlyList<Observation> observations)
        {
            var buckets = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var observation in observations)
            {
                string key = ContextBucketKey(observation);
                buckets[key] = buckets.TryGetValue(key, out var count) ? count + 1 : 1;
            }
            return buckets;
        }

        private static string ContextBucketKey(Observation observation)
        {
            // Concatenate the transparent context families so one shrunk
            // blend parameter can capture interactions (for example big
            // competitive handicaps vs small-field conditions races).
            string field = observation.FieldSize <= 6 ? "f<=6"
                : observation.FieldSize <= 9 ? "f7-9"
                : observation.FieldSize <= 12 ? "f10-12"
                : "f13+";
            string entropy = observation.MarketEntropy < 0.55 ? "eLow"
                : observation.MarketEntropy < 0.75 ? "eMid"
                : "eHigh";
            string raceType = observation.RaceType switch
            {
                "flat" => "flat",
                "hurdle" => "hurdle",
                "chase" => "chase",
                "nh flat" => "nhflat",
                _ => "other"
            };
            string raceClass = observation.RaceClass switch
            {
                1 or 2 => "c12",
                3 or 4 => "c34",
                5 or 6 or 7 => "c57",
                _ => "cOther"
            };
            return $"{field}|{entropy}|{raceType}|{observation.Surface}|{raceClass}";
        }

        private static ContextBlendParameters FitBlend(
            IReadOnlyList<Observation> observations,
            Func<Observation, bool> predicate,
            string bucket,
            ContextBlendParameters? globalFallback,
            double shrinkage)
        {
            var selected = observations.Where(predicate).ToList();
            if (selected.Count == 0 ||
                (globalFallback is not null && selected.Count < 60))
            {
                return globalFallback is not null
                    ? new ContextBlendParameters
                    {
                        Bucket = bucket,
                        Races = selected.Count,
                        ModelWeight = globalFallback.ModelWeight,
                        MarketWeight = globalFallback.MarketWeight
                    }
                    : new ContextBlendParameters { Bucket = bucket, Races = 0, ModelWeight = 1d, MarketWeight = 1d };
            }

            double fallbackA = globalFallback?.ModelWeight ?? 1d;
            double fallbackB = globalFallback?.MarketWeight ?? 1d;
            double bestLoss = double.MaxValue;
            double bestA = fallbackA;
            double bestB = fallbackB;

            double Evaluate(double a, double b)
            {
                double loss = BlendRaceLogLoss(selected, a, b);
                if (!double.IsFinite(loss))
                {
                    return double.MaxValue;
                }
                if (shrinkage > 0d && globalFallback is not null)
                {
                    loss += shrinkage * ((a - fallbackA) * (a - fallbackA) + (b - fallbackB) * (b - fallbackB));
                }
                return loss;
            }

            for (double a = 0d; a <= 1.5001d; a += 0.1d)
            {
                for (double b = 0d; b <= 1.5001d; b += 0.1d)
                {
                    double loss = Evaluate(a, b);
                    if (loss < bestLoss)
                    {
                        bestLoss = loss;
                        bestA = a;
                        bestB = b;
                    }
                }
            }
            double coarseA = bestA;
            double coarseB = bestB;
            for (double a = Math.Max(0d, coarseA - 0.1d); a <= coarseA + 0.1001d; a += 0.02d)
            {
                for (double b = Math.Max(0d, coarseB - 0.1d); b <= coarseB + 0.1001d; b += 0.02d)
                {
                    double loss = Evaluate(a, b);
                    if (loss < bestLoss)
                    {
                        bestLoss = loss;
                        bestA = a;
                        bestB = b;
                    }
                }
            }

            return new ContextBlendParameters
            {
                Bucket = bucket,
                Races = selected.Count,
                ModelWeight = Math.Round(bestA, 4),
                MarketWeight = Math.Round(bestB, 4)
            };
        }

        private static double BlendRaceLogLoss(IReadOnlyList<Observation> observations, double a, double b)
        {
            double loss = 0d;
            int count = 0;
            foreach (var observation in observations)
            {
                int length = observation.ModelProbabilities.Length;
                if (length == 0)
                {
                    continue;
                }
                var logits = new double[length];
                double max = double.NegativeInfinity;
                for (int i = 0; i < length; i++)
                {
                    double pModel = Math.Clamp(observation.ModelProbabilities[i], 1e-12, 1d);
                    double pMarket = Math.Clamp(observation.MarketProbabilities[i], 1e-12, 1d);
                    double value = a * Math.Log(pModel) + b * Math.Log(pMarket);
                    logits[i] = value;
                    if (value > max) max = value;
                }
                double sum = 0d;
                for (int i = 0; i < length; i++)
                {
                    logits[i] = Math.Exp(logits[i] - max);
                    sum += logits[i];
                }
                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    continue;
                }
                double winnerMass = 0d;
                for (int i = 0; i < length; i++)
                {
                    if (observation.Labels[i] >= 0.5d)
                    {
                        winnerMass += logits[i] / sum;
                    }
                }
                if (winnerMass <= double.Epsilon)
                {
                    continue;
                }
                loss -= Math.Log(Math.Clamp(winnerMass, 1e-12, 1d));
                count++;
            }
            return count == 0 ? double.MaxValue : loss / count;
        }

        private static double[] BlendProbabilities(
            Observation observation,
            ContextBlendParameters parameters)
        {
            int length = observation.ModelProbabilities.Length;
            if (length == 0)
            {
                return Array.Empty<double>();
            }

            var logits = new double[length];
            double max = double.NegativeInfinity;
            for (int i = 0; i < length; i++)
            {
                double pModel = Math.Clamp(observation.ModelProbabilities[i], 1e-12, 1d);
                double pMarket = Math.Clamp(observation.MarketProbabilities[i], 1e-12, 1d);
                double value = parameters.ModelWeight * Math.Log(pModel) +
                               parameters.MarketWeight * Math.Log(pMarket);
                logits[i] = value;
                if (value > max)
                {
                    max = value;
                }
            }

            double sum = 0d;
            for (int i = 0; i < length; i++)
            {
                logits[i] = Math.Exp(logits[i] - max);
                sum += logits[i];
            }

            if (sum <= double.Epsilon || !double.IsFinite(sum))
            {
                return Array.Empty<double>();
            }

            for (int i = 0; i < length; i++)
            {
                logits[i] /= sum;
            }

            return logits;
        }

        private static RaceEvaluationMetrics EvaluateWithBlend(
            IReadOnlyList<Observation> observations,
            Func<Observation, ContextBlendParameters> parametersFor)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var observation in observations)
            {
                var parameters = parametersFor(observation);
                int length = observation.ModelProbabilities.Length;
                if (length == 0)
                {
                    continue;
                }
                var logits = new double[length];
                double max = double.NegativeInfinity;
                for (int i = 0; i < length; i++)
                {
                    double pModel = Math.Clamp(observation.ModelProbabilities[i], 1e-12, 1d);
                    double pMarket = Math.Clamp(observation.MarketProbabilities[i], 1e-12, 1d);
                    double value = parameters.ModelWeight * Math.Log(pModel) +
                                   parameters.MarketWeight * Math.Log(pMarket);
                    logits[i] = value;
                    if (value > max) max = value;
                }
                double sum = 0d;
                for (int i = 0; i < length; i++)
                {
                    logits[i] = Math.Exp(logits[i] - max);
                    sum += logits[i];
                }
                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    continue;
                }
                for (int i = 0; i < length; i++)
                {
                    predictions.Add((float)(logits[i] / sum));
                    labels.Add((float)observation.Labels[i]);
                    raceIds.Add(observation.RaceId);
                }
            }
            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static RaceEvaluationMetrics Evaluate(IReadOnlyList<Observation> observations)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var observation in observations)
            {
                double sum = observation.ModelProbabilities.Sum();
                if (sum <= 0)
                {
                    continue;
                }

                for (int i = 0; i < observation.ModelProbabilities.Length; i++)
                {
                    predictions.Add((float)(observation.ModelProbabilities[i] / sum));
                    labels.Add((float)observation.Labels[i]);
                    raceIds.Add(observation.RaceId);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        // Probability bands used by Benter's public-vs-actual calibration
        // tables. The upper edge of the last band includes 1.0.
        private static readonly double[] CalibrationBinEdges =
        {
            0.010, 0.025, 0.050, 0.100, 0.150, 0.200, 0.250, 0.300, 0.400, 1.000001
        };

        private static string CalibrationBinLabel(int bucket)
        {
            double lower = bucket == 0 ? 0d : CalibrationBinEdges[bucket - 1];
            double upper = CalibrationBinEdges[bucket];
            return $"{lower:0.000}-{upper:0.000}";
        }

        private static void PopulateDiagnosticsAndMarketBuckets(
            Report report,
            IReadOnlyList<Observation> dev,
            IReadOnlyList<Observation> test,
            PlattParameters global,
            double currentProbabilityExponent = 1d)
        {
            report.BaselineDevInformation = EvaluateInformation(dev);
            report.BaselineTestInformation = EvaluateInformation(test);
            report.StartingPriceDev = EvaluateStartingPrice(dev);
            report.StartingPriceTest = EvaluateStartingPrice(test);
            report.StartingPriceDevInformation = EvaluateInformationVersusStartingPrice(dev);
            report.StartingPriceTestInformation = EvaluateInformationVersusStartingPrice(test);
            report.DevByMarketSource = BuildMarketSourceBreakdown(dev);
            report.TestByMarketSource = BuildMarketSourceBreakdown(test);
            report.DevClosingLine = BuildClosingLineDiagnostics(dev);
            report.TestClosingLine = BuildClosingLineDiagnostics(test);

            // Benter-style reliability tables overall and conditioned on the
            // model disagreeing with the public odds. The conditioned tables
            // expose raw-model overconfidence: when the model is above the
            // market its actual win rate is usually lower than predicted.
            report.DevReliability = BuildCalibrationBins(dev, (_, _) => true);
            report.TestReliability = BuildCalibrationBins(test, (_, _) => true);
            report.DevModelAboveMarket = BuildCalibrationBins(
                dev, (observation, index) => observation.ModelProbabilities[index] > observation.MarketProbabilities[index]);
            report.DevModelBelowMarket = BuildCalibrationBins(
                dev, (observation, index) => observation.ModelProbabilities[index] < observation.MarketProbabilities[index]);
            report.TestModelAboveMarket = BuildCalibrationBins(
                test, (observation, index) => observation.ModelProbabilities[index] > observation.MarketProbabilities[index]);
            report.TestModelBelowMarket = BuildCalibrationBins(
                test, (observation, index) => observation.ModelProbabilities[index] < observation.MarketProbabilities[index]);

            // Favourite-longshot calibration: a separate Platt slope/intercept
            // for each no-vig market-probability band. Fitted strictly on dev
            // and frozen for the out-of-time test window.
            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                var parameters = FitPlatt(
                    dev,
                    (observation, runnerIndex) =>
                        MarketProbabilityBucketFor(observation.MarketProbabilities[runnerIndex]) == bucket,
                    $"market-{bucket}",
                    fallback: global);
                report.MarketProbabilityBucketParameters.Add(parameters);
            }

            report.MarketProbabilityBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => MarketProbabilityBucketParametersFor(observation, report.MarketProbabilityBucketParameters));
            report.MarketProbabilityBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => MarketProbabilityBucketParametersFor(observation, report.MarketProbabilityBucketParameters));

            // Finer Newton/IRLS fit of the rank-bucket Platt parameters.
            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                report.RefinedRankBucketParameters.Add(FitPlattRefined(
                    dev,
                    (observation, runnerIndex) =>
                        RankBucketForRank(observation.MarketRanks[runnerIndex]) == bucket,
                    $"rank-{bucket}",
                    fallback: global));
            }

            report.RefinedRankBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => RankBucketParametersFor(observation, report.RefinedRankBucketParameters));
            report.RefinedRankBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => RankBucketParametersFor(observation, report.RefinedRankBucketParameters));

            // Sequential rank -> market-band calibration. The second stage is
            // fitted on the rank-calibrated dev probabilities, matching the
            // runtime order (rank buckets then market-probability bands).
            var rankDevProbabilities = BuildPipelineProbabilities(
                dev,
                observation => RankBucketParametersFor(observation, report.RankBucketParameters));
            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                report.RankThenMarketBucketParameters.Add(FitPlatt(
                    dev,
                    (observation, runnerIndex) =>
                        MarketProbabilityBucketFor(observation.MarketProbabilities[runnerIndex]) == bucket,
                    $"rank-then-market-{bucket}",
                    fallback: global,
                    probabilitySelector: (observation, runnerIndex) =>
                        rankDevProbabilities[observation][runnerIndex]));
            }

            report.RankThenMarketBucketPlattDev = EvaluateProbabilities(
                dev,
                BuildPipelineProbabilities(
                    dev,
                    observation => RankBucketParametersFor(observation, report.RankBucketParameters),
                    observation => MarketProbabilityBucketParametersFor(
                        observation,
                        report.RankThenMarketBucketParameters)));
            report.RankThenMarketBucketPlattTest = EvaluateProbabilities(
                test,
                BuildPipelineProbabilities(
                    test,
                    observation => RankBucketParametersFor(observation, report.RankBucketParameters),
                    observation => MarketProbabilityBucketParametersFor(
                        observation,
                        report.RankThenMarketBucketParameters)));

            // Sequential field -> rank calibration (runtime order: field then rank).
            var fieldDevProbabilities = BuildPipelineProbabilities(
                dev,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters));
            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                report.FieldThenRankBucketParameters.Add(FitPlatt(
                    dev,
                    (observation, runnerIndex) =>
                        RankBucketForRank(observation.MarketRanks[runnerIndex]) == bucket,
                    $"field-rank-{bucket}",
                    fallback: global,
                    probabilitySelector: (observation, runnerIndex) =>
                        fieldDevProbabilities[observation][runnerIndex]));
            }

            report.FieldThenRankBucketPlattDev = EvaluateProbabilities(
                dev,
                BuildPipelineProbabilities(
                    dev,
                    observation => FieldBucketParametersFor(observation, report.FieldBucketParameters),
                    observation => RankBucketParametersFor(observation, report.FieldThenRankBucketParameters)));
            report.FieldThenRankBucketPlattTest = EvaluateProbabilities(
                test,
                BuildPipelineProbabilities(
                    test,
                    observation => FieldBucketParametersFor(observation, report.FieldBucketParameters),
                    observation => RankBucketParametersFor(observation, report.FieldThenRankBucketParameters)));

            // Sequential field -> rank -> market calibration.
            var fieldRankDevProbabilities = BuildPipelineProbabilities(
                dev,
                observation => FieldBucketParametersFor(observation, report.FieldBucketParameters),
                observation => RankBucketParametersFor(observation, report.FieldThenRankBucketParameters));
            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                report.FieldThenRankThenMarketBucketParameters.Add(FitPlatt(
                    dev,
                    (observation, runnerIndex) =>
                        MarketProbabilityBucketFor(observation.MarketProbabilities[runnerIndex]) == bucket,
                    $"field-rank-then-market-{bucket}",
                    fallback: global,
                    probabilitySelector: (observation, runnerIndex) =>
                        fieldRankDevProbabilities[observation][runnerIndex]));
            }

            report.FieldThenRankThenMarketBucketPlattDev = EvaluateProbabilities(
                dev,
                BuildPipelineProbabilities(
                    dev,
                    observation => FieldBucketParametersFor(observation, report.FieldBucketParameters),
                    observation => RankBucketParametersFor(observation, report.FieldThenRankBucketParameters),
                    observation => MarketProbabilityBucketParametersFor(
                        observation,
                        report.FieldThenRankThenMarketBucketParameters)));
            report.FieldThenRankThenMarketBucketPlattTest = EvaluateProbabilities(
                test,
                BuildPipelineProbabilities(
                    test,
                    observation => FieldBucketParametersFor(observation, report.FieldBucketParameters),
                    observation => RankBucketParametersFor(observation, report.FieldThenRankBucketParameters),
                    observation => MarketProbabilityBucketParametersFor(
                        observation,
                        report.FieldThenRankThenMarketBucketParameters)));

            // Calibration buckets selected by the model's own probability rank.
            var modelRanksDev = BuildModelRanks(dev);
            var modelRanksTest = BuildModelRanks(test);
            foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
            {
                report.ModelRankBucketParameters.Add(FitPlattRefined(
                    dev,
                    (observation, runnerIndex) =>
                        RankBucketForRank(modelRanksDev[observation][runnerIndex]) == bucket,
                    $"model-rank-{bucket}",
                    fallback: global));
            }

            report.ModelRankBucketPlattDev = EvaluateWithCalibration(
                dev,
                observation => RankBucketParametersForRanks(
                    observation,
                    modelRanksDev[observation],
                    report.ModelRankBucketParameters));
            report.ModelRankBucketPlattTest = EvaluateWithCalibration(
                test,
                observation => RankBucketParametersForRanks(
                    observation,
                    modelRanksTest[observation],
                    report.ModelRankBucketParameters));

            // Final probability-exponent grid. Observations already include the
            // artifact's current exponent, so candidate e maps to a relative
            // power ratio e/current before refitting rank calibration.
            double normalizedCurrentExponent = currentProbabilityExponent > 0d
                ? currentProbabilityExponent
                : 1d;
            report.CurrentProbabilityExponent = normalizedCurrentExponent;
            var exponentCandidates = new List<double>();
            for (double exponent = 0.86; exponent <= 1.1001; exponent += 0.02)
            {
                exponentCandidates.Add(Math.Round(exponent, 2));
            }

            if (!exponentCandidates.Any(exponent =>
                    Math.Abs(exponent - normalizedCurrentExponent) < 1e-6))
            {
                exponentCandidates.Add(Math.Round(normalizedCurrentExponent, 4));
            }

            foreach (double exponent in exponentCandidates
                .Distinct()
                .OrderBy(exponent => exponent))
            {
                double ratio = exponent / normalizedCurrentExponent;
                var scaledDev = RescaleModelProbabilities(dev, ratio);
                var scaledTest = RescaleModelProbabilities(test, ratio);
                var candidate = new ProbabilityExponentCandidate
                {
                    Exponent = exponent,
                    BaselineDev = Evaluate(scaledDev),
                    BaselineTest = Evaluate(scaledTest)
                };
                var candidateRankParams = FitRankBucketParameters(
                    scaledDev,
                    global,
                    $"exp-{exponent:0.00}");
                candidate.RankBucketParameters.AddRange(candidateRankParams);
                candidate.RankCalibratedDev = EvaluateWithCalibration(
                    scaledDev,
                    observation => RankBucketParametersFor(observation, candidateRankParams));
                candidate.RankCalibratedTest = EvaluateWithCalibration(
                    scaledTest,
                    observation => RankBucketParametersFor(observation, candidateRankParams));

                var scaledModelRanksDev = BuildModelRanks(scaledDev);
                var scaledModelRanksTest = BuildModelRanks(scaledTest);
                foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
                {
                    candidate.ModelRankBucketParameters.Add(FitPlattRefined(
                        scaledDev,
                        (observation, runnerIndex) =>
                            RankBucketForRank(scaledModelRanksDev[observation][runnerIndex]) == bucket,
                        $"exp-{exponent:0.00}-model-rank-{bucket}",
                        fallback: global));
                }

                candidate.ModelRankCalibratedDev = EvaluateWithCalibration(
                    scaledDev,
                    observation => RankBucketParametersForRanks(
                        observation,
                        scaledModelRanksDev[observation],
                        candidate.ModelRankBucketParameters));
                candidate.ModelRankCalibratedTest = EvaluateWithCalibration(
                    scaledTest,
                    observation => RankBucketParametersForRanks(
                        observation,
                        scaledModelRanksTest[observation],
                        candidate.ModelRankBucketParameters));

                report.ProbabilityExponents.Add(candidate);
            }

            var modelRankDevProbabilities = BuildPipelineProbabilities(
                dev,
                observation => RankBucketParametersForRanks(
                    observation,
                    modelRanksDev[observation],
                    report.ModelRankBucketParameters));
            var modelRankTestProbabilities = BuildPipelineProbabilities(
                test,
                observation => RankBucketParametersForRanks(
                    observation,
                    modelRanksTest[observation],
                    report.ModelRankBucketParameters));

            // Per-market-source calibration and model-vs-market blend.
            var sourceCodes = dev.Concat(test)
                .Select(observation => observation.MarketSourceCode)
                .Distinct()
                .OrderBy(code => MarketSourceRank(MarketSourceLabelFor(code)))
                .ToList();
            foreach (int code in sourceCodes)
            {
                var sourceDev = dev.Where(observation => observation.MarketSourceCode == code).ToList();
                var sourceTest = test.Where(observation => observation.MarketSourceCode == code).ToList();
                if (sourceDev.Count == 0 && sourceTest.Count == 0)
                {
                    continue;
                }

                var sourceReport = new SourceCalibrationReport
                {
                    SourceCode = code,
                    Source = MarketSourceLabelFor(code),
                    DevRaces = sourceDev.Count,
                    TestRaces = sourceTest.Count,
                    BaselineDev = sourceDev.Count > 0 ? Evaluate(sourceDev) : null,
                    BaselineTest = sourceTest.Count > 0 ? Evaluate(sourceTest) : null,
                    ModelRankBaselineDev = sourceDev.Count > 0
                        ? EvaluateProbabilities(sourceDev, modelRankDevProbabilities)
                        : null,
                    ModelRankBaselineTest = sourceTest.Count > 0
                        ? EvaluateProbabilities(sourceTest, modelRankTestProbabilities)
                        : null
                };
                if (sourceDev.Count > 0)
                {
                    foreach (int bucket in new[] { 0, 1, 2, 3, 4 })
                    {
                        var fallback = report.RefinedRankBucketParameters.Count > bucket
                            ? report.RefinedRankBucketParameters[bucket]
                            : global;
                        sourceReport.RankBucketParameters.Add(FitPlattRefined(
                            sourceDev,
                            (observation, runnerIndex) =>
                                RankBucketForRank(observation.MarketRanks[runnerIndex]) == bucket,
                            $"source-{code}-rank-{bucket}",
                            fallback: fallback));
                    }

                    sourceReport.RankCalibratedDev = EvaluateWithCalibration(
                        sourceDev,
                        observation => RankBucketParametersFor(observation, sourceReport.RankBucketParameters));
                    if (sourceTest.Count > 0)
                    {
                        sourceReport.RankCalibratedTest = EvaluateWithCalibration(
                            sourceTest,
                            observation => RankBucketParametersFor(observation, sourceReport.RankBucketParameters));
                    }

                    if (sourceDev.Count >= 20)
                    {
                        var blendParameters = FitBlend(
                            sourceDev,
                            _ => true,
                            $"source-{code}",
                            globalFallback: null,
                            shrinkage: 0d);
                        sourceReport.BlendParameters = blendParameters;
                        sourceReport.BlendDev = EvaluateWithBlend(sourceDev, _ => blendParameters);
                        if (sourceTest.Count > 0)
                        {
                            sourceReport.BlendTest = EvaluateWithBlend(sourceTest, _ => blendParameters);
                        }

                        var modelRankSourceDev = sourceDev
                            .Select(observation => CloneObservationWithProbabilities(
                                observation,
                                modelRankDevProbabilities[observation]))
                            .ToList();
                        var modelRankSourceTest = sourceTest
                            .Select(observation => CloneObservationWithProbabilities(
                                observation,
                                modelRankTestProbabilities[observation]))
                            .ToList();
                        var modelRankBlend = FitBlend(
                            modelRankSourceDev,
                            _ => true,
                            $"model-rank-source-{code}",
                            globalFallback: null,
                            shrinkage: 0d);
                        sourceReport.ModelRankBlendParameters = modelRankBlend;
                        sourceReport.ModelRankBlendDev = EvaluateWithBlend(
                            modelRankSourceDev,
                            _ => modelRankBlend);
                        if (modelRankSourceTest.Count > 0)
                        {
                            sourceReport.ModelRankBlendTest = EvaluateWithBlend(
                                modelRankSourceTest,
                                _ => modelRankBlend);
                        }
                    }
                }

                report.SourceCalibrations.Add(sourceReport);
            }

            // Combined model-rank calibration with each source's fitted blend.
            var sourceBlendByCode = report.SourceCalibrations
                .Where(source => source.ModelRankBlendParameters is not null)
                .ToDictionary(
                    source => source.SourceCode,
                    source => source.ModelRankBlendParameters!);
            var combinedDev = new Dictionary<Observation, double[]>(dev.Count);
            foreach (var observation in dev)
            {
                var modelRankProbabilities = modelRankDevProbabilities[observation];
                if (sourceBlendByCode.TryGetValue(observation.MarketSourceCode, out var blend))
                {
                    var calibratedObservation = CloneObservationWithProbabilities(
                        observation,
                        modelRankProbabilities);
                    var blended = BlendProbabilities(calibratedObservation, blend);
                    combinedDev[observation] = blended.Length == observation.ModelProbabilities.Length
                        ? blended
                        : modelRankProbabilities;
                }
                else
                {
                    combinedDev[observation] = modelRankProbabilities;
                }
            }

            var combinedTest = new Dictionary<Observation, double[]>(test.Count);
            foreach (var observation in test)
            {
                var modelRankProbabilities = modelRankTestProbabilities[observation];
                if (sourceBlendByCode.TryGetValue(observation.MarketSourceCode, out var blend))
                {
                    var calibratedObservation = CloneObservationWithProbabilities(
                        observation,
                        modelRankProbabilities);
                    var blended = BlendProbabilities(calibratedObservation, blend);
                    combinedTest[observation] = blended.Length == observation.ModelProbabilities.Length
                        ? blended
                        : modelRankProbabilities;
                }
                else
                {
                    combinedTest[observation] = modelRankProbabilities;
                }
            }

            report.ModelRankWithSourceBlendDev = EvaluateProbabilities(dev, combinedDev);
            report.ModelRankWithSourceBlendTest = EvaluateProbabilities(test, combinedTest);
        }

        internal static RaceInformationMetrics EvaluateInformation(IReadOnlyList<Observation> observations)
        {
            return EvaluateInformationWithReference(
                       observations,
                       observation => observation.MarketProbabilities)
                   ?? new RaceInformationMetrics(0d, null, null, 0d, 0);
        }

        internal static RaceInformationMetrics? EvaluateInformationVersusStartingPrice(
            IReadOnlyList<Observation> observations)
        {
            return EvaluateInformationWithReference(
                observations,
                observation => observation.StartingPriceProbabilities);
        }

        private static RaceInformationMetrics? EvaluateInformationWithReference(
            IReadOnlyList<Observation> observations,
            Func<Observation, double[]> referenceSelector)
        {
            var raceIds = new List<int>();
            var model = new List<float>();
            var reference = new List<float>();
            var labels = new List<float>();
            foreach (var observation in observations)
            {
                var referenceValues = referenceSelector(observation);
                if (referenceValues is null ||
                    referenceValues.Length != observation.ModelProbabilities.Length ||
                    referenceValues.Length != observation.Labels.Length ||
                    !referenceValues.Any(value => double.IsFinite(value) && value > 0d))
                {
                    continue;
                }

                for (int i = 0; i < observation.ModelProbabilities.Length; i++)
                {
                    raceIds.Add(observation.RaceId);
                    model.Add((float)observation.ModelProbabilities[i]);
                    reference.Add((float)(double.IsFinite(referenceValues[i]) && referenceValues[i] > 0d
                        ? referenceValues[i]
                        : 0d));
                    labels.Add((float)observation.Labels[i]);
                }
            }

            if (raceIds.Count == 0)
            {
                return null;
            }

            var result = RaceMetrics.ComputeInformationMetrics(raceIds, model, labels, reference);
            return result.RaceCount > 0 ? result : null;
        }

        internal static RaceEvaluationMetrics? EvaluateStartingPrice(
            IReadOnlyList<Observation> observations)
        {
            return EvaluateVariant(observations, observation => observation.StartingPriceProbabilities);
        }

        internal static List<MarketSourceBreakdown> BuildMarketSourceBreakdown(
            IReadOnlyList<Observation> observations)
        {
            var breakdown = new List<MarketSourceBreakdown>();
            foreach (var group in observations
                .GroupBy(observation => MarketSourceLabelFor(observation.MarketSourceCode))
                .OrderBy(group => MarketSourceRank(group.Key)))
            {
                var items = group.ToList();
                breakdown.Add(new MarketSourceBreakdown
                {
                    Source = group.Key,
                    Races = items.Count,
                    Model = EvaluateVariant(items, observation => observation.ModelProbabilities),
                    Market = EvaluateVariant(items, observation => observation.MarketProbabilities),
                    StartingPrice = EvaluateVariant(items, observation => observation.StartingPriceProbabilities),
                    InformationVsMarket = EvaluateInformationWithReference(
                        items,
                        observation => observation.MarketProbabilities),
                    InformationVsStartingPrice = EvaluateInformationWithReference(
                        items,
                        observation => observation.StartingPriceProbabilities)
                });
            }

            return breakdown;
        }

        internal static string MarketSourceLabelFor(int sourceCode)
        {
            return sourceCode switch
            {
                1 => "Anchor",
                2 => "Live",
                3 => "OpeningFallback",
                0 => "None",
                _ => "Unknown"
            };
        }

        private static int MarketSourceRank(string label)
        {
            return label switch
            {
                "Anchor" => 0,
                "Live" => 1,
                "OpeningFallback" => 2,
                "None" => 3,
                _ => 4
            };
        }

        private static RaceEvaluationMetrics? EvaluateVariant(
            IReadOnlyList<Observation> observations,
            Func<Observation, double[]> selector)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var observation in observations)
            {
                var values = selector(observation);
                if (values is null || values.Length != observation.Labels.Length)
                {
                    continue;
                }

                double sum = 0d;
                for (int i = 0; i < values.Length; i++)
                {
                    if (double.IsFinite(values[i]) && values[i] > 0d)
                    {
                        sum += values[i];
                    }
                }

                if (sum <= double.Epsilon || !double.IsFinite(sum))
                {
                    continue;
                }

                for (int i = 0; i < values.Length; i++)
                {
                    predictions.Add((float)(double.IsFinite(values[i]) && values[i] > 0d
                        ? values[i] / sum
                        : 0d));
                    labels.Add((float)observation.Labels[i]);
                    raceIds.Add(observation.RaceId);
                }
            }

            var metrics = RaceMetrics.Compute(raceIds, predictions, labels);
            return metrics.RunnerCount > 0 ? metrics : null;
        }

        internal static ClosingLineDiagnostics BuildClosingLineDiagnostics(
            IReadOnlyList<Observation> observations)
        {
            var residualValues = new List<double>();
            var moveValues = new List<double>();
            double modelTopMoveSum = 0d;
            double marketFavouriteMoveSum = 0d;
            int raceCount = 0;
            int topPickCount = 0;
            int positiveTopPickMoves = 0;

            static double Logit(double probability)
            {
                double clamped = Math.Clamp(probability, 1e-9, 1d - 1e-9);
                return Math.Log(clamped / (1d - clamped));
            }

            foreach (var observation in observations)
            {
                int count = observation.ModelProbabilities.Length;
                if (count < 2 ||
                    observation.MarketProbabilities.Length != count ||
                    observation.StartingPriceProbabilities.Length != count)
                {
                    continue;
                }

                bool hasCompleteSp = true;
                for (int i = 0; i < count; i++)
                {
                    double sp = observation.StartingPriceProbabilities[i];
                    if (!(sp > 1e-9d) || !double.IsFinite(sp))
                    {
                        hasCompleteSp = false;
                        break;
                    }
                }

                if (!hasCompleteSp)
                {
                    continue;
                }

                raceCount++;
                int modelPick = -1;
                int marketFavourite = -1;
                double bestModel = double.NegativeInfinity;
                double bestMarket = double.NegativeInfinity;
                for (int i = 0; i < count; i++)
                {
                    double pModel = Math.Clamp(observation.ModelProbabilities[i], 1e-9, 1d - 1e-9);
                    double pMarket = Math.Clamp(observation.MarketProbabilities[i], 1e-9, 1d - 1e-9);
                    double pSp = Math.Clamp(observation.StartingPriceProbabilities[i], 1e-9, 1d - 1e-9);
                    double marketLogit = Logit(pMarket);
                    double spLogit = Logit(pSp);
                    residualValues.Add(Logit(pModel) - marketLogit);
                    moveValues.Add(spLogit - marketLogit);
                    if (pModel > bestModel)
                    {
                        bestModel = pModel;
                        modelPick = i;
                    }

                    if (pMarket > bestMarket)
                    {
                        bestMarket = pMarket;
                        marketFavourite = i;
                    }
                }

                if (modelPick >= 0)
                {
                    double move = Logit(observation.StartingPriceProbabilities[modelPick]) -
                                  Logit(observation.MarketProbabilities[modelPick]);
                    modelTopMoveSum += move;
                    topPickCount++;
                    if (move > 0d)
                    {
                        positiveTopPickMoves++;
                    }
                }

                if (marketFavourite >= 0)
                {
                    marketFavouriteMoveSum +=
                        Logit(observation.StartingPriceProbabilities[marketFavourite]) -
                        Logit(observation.MarketProbabilities[marketFavourite]);
                }
            }

            double correlation = 0d;
            if (residualValues.Count > 1 && residualValues.Count == moveValues.Count)
            {
                double meanResidual = residualValues.Average();
                double meanMove = moveValues.Average();
                double covariance = 0d;
                double residualVariance = 0d;
                double moveVariance = 0d;
                for (int i = 0; i < residualValues.Count; i++)
                {
                    double dr = residualValues[i] - meanResidual;
                    double dm = moveValues[i] - meanMove;
                    covariance += dr * dm;
                    residualVariance += dr * dr;
                    moveVariance += dm * dm;
                }

                double denominator = Math.Sqrt(residualVariance * moveVariance);
                if (denominator > 1e-12 && double.IsFinite(denominator))
                {
                    correlation = covariance / denominator;
                }
            }

            return new ClosingLineDiagnostics
            {
                Races = raceCount,
                Runners = residualValues.Count,
                ResidualVsSpMoveCorrelation = correlation,
                ModelTopPickAverageSpMoveLogOdds = topPickCount > 0 ? modelTopMoveSum / topPickCount : 0d,
                MarketFavouriteAverageSpMoveLogOdds = raceCount > 0 ? marketFavouriteMoveSum / raceCount : 0d,
                ModelTopPickPositiveMoveRate = topPickCount > 0
                    ? (double)positiveTopPickMoves / topPickCount
                    : 0d
            };
        }

        private static void LogMarketSourceBreakdown(
            IReadOnlyList<MarketSourceBreakdown> rows,
            string label,
            Action<string> log)
        {
            foreach (var row in rows)
            {
                log($"[calibration] {label} source {row.Source}: races {row.Races}, " +
                    $"model raceLL {row.Model?.RaceLogLoss:F5}, market {row.Market?.RaceLogLoss:F5}, " +
                    $"SP {row.StartingPrice?.RaceLogLoss:F5}, " +
                    $"model-vs-market delta R2 {row.InformationVsMarket?.DeltaR2:+0.00000;-0.00000;0.00000}, " +
                    $"model-vs-SP delta R2 {row.InformationVsStartingPrice?.DeltaR2:+0.00000;-0.00000;0.00000}");
            }
        }

        private static List<CalibrationBin> BuildCalibrationBins(
            IReadOnlyList<Observation> observations,
            Func<Observation, int, bool> predicate)
        {
            int binCount = CalibrationBinEdges.Length;
            var counts = new int[binCount];
            var predictedSums = new double[binCount];
            var wins = new int[binCount];
            foreach (var observation in observations)
            {
                for (int i = 0; i < observation.ModelProbabilities.Length; i++)
                {
                    if (!predicate(observation, i))
                    {
                        continue;
                    }

                    double probability = Math.Clamp(observation.ModelProbabilities[i], 0d, 1d);
                    int bucket = binCount - 1;
                    for (int b = 0; b < binCount; b++)
                    {
                        if (probability < CalibrationBinEdges[b])
                        {
                            bucket = b;
                            break;
                        }
                    }

                    counts[bucket]++;
                    predictedSums[bucket] += probability;
                    if (observation.Labels[i] >= 0.5d)
                    {
                        wins[bucket]++;
                    }
                }
            }

            var rows = new List<CalibrationBin>(binCount);
            for (int b = 0; b < binCount; b++)
            {
                double meanPredicted = counts[b] > 0 ? predictedSums[b] / counts[b] : 0d;
                double actual = counts[b] > 0 ? (double)wins[b] / counts[b] : 0d;
                rows.Add(new CalibrationBin
                {
                    Bucket = CalibrationBinLabel(b),
                    Runners = counts[b],
                    MeanPredicted = meanPredicted,
                    ActualWinRate = actual,
                    Difference = actual - meanPredicted
                });
            }

            return rows;
        }

        private static int MarketProbabilityBucketFor(double marketProbability)
        {
            return marketProbability switch
            {
                <= 0.03 => 0,
                <= 0.08 => 1,
                <= 0.15 => 2,
                <= 0.28 => 3,
                _ => 4
            };
        }

        private static IReadOnlyList<PlattParameters> MarketProbabilityBucketParametersFor(
            Observation observation,
            IReadOnlyList<PlattParameters> parameters)
        {
            var output = new PlattParameters[observation.FieldSize];
            for (int i = 0; i < output.Length; i++)
            {
                int bucket = MarketProbabilityBucketFor(observation.MarketProbabilities[i]);
                output[i] = parameters[Math.Clamp(bucket, 0, parameters.Count - 1)];
            }

            return output;
        }

        private static RaceEvaluationMetrics EvaluateWithCalibration(
            IReadOnlyList<Observation> observations,
            Func<Observation, IReadOnlyList<PlattParameters>> parametersFor)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var observation in observations)
            {
                var parameters = parametersFor(observation);
                var calibrated = new double[observation.ModelProbabilities.Length];
                double sum = 0;
                for (int i = 0; i < calibrated.Length; i++)
                {
                    var bucket = parameters[Math.Min(i, parameters.Count - 1)];
                    double p = Math.Clamp(observation.ModelProbabilities[i], 1e-6, 1 - 1e-6);
                    double logit = Math.Log(p / (1 - p));
                    double calibratedLogit = bucket.Intercept + bucket.Slope * logit;
                    double calibratedProbability = 1.0 / (1.0 + Math.Exp(-calibratedLogit));
                    calibrated[i] = Math.Clamp(calibratedProbability, 1e-9, 1 - 1e-9);
                    sum += calibrated[i];
                }

                if (sum <= 0)
                {
                    continue;
                }

                for (int i = 0; i < calibrated.Length; i++)
                {
                    predictions.Add((float)(calibrated[i] / sum));
                    labels.Add((float)observation.Labels[i]);
                    raceIds.Add(observation.RaceId);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static Dictionary<Observation, double[]> BuildPipelineProbabilities(
            IReadOnlyList<Observation> observations,
            params Func<Observation, IReadOnlyList<PlattParameters>>[] stages)
        {
            var calibratedByObservation = new Dictionary<Observation, double[]>(observations.Count);
            foreach (var observation in observations)
            {
                var probabilities = (double[])observation.ModelProbabilities.Clone();
                foreach (var stage in stages)
                {
                    probabilities = ApplyPlattStage(probabilities, stage(observation));
                }

                calibratedByObservation[observation] = probabilities;
            }

            return calibratedByObservation;
        }

        private static double[] ApplyPlattStage(
            double[] probabilities,
            IReadOnlyList<PlattParameters> parameters)
        {
            if (probabilities.Length == 0 || parameters.Count == 0)
            {
                return (double[])probabilities.Clone();
            }

            var calibrated = new double[probabilities.Length];
            double sum = 0d;
            for (int i = 0; i < probabilities.Length; i++)
            {
                var bucket = parameters[Math.Min(i, parameters.Count - 1)];
                double p = Math.Clamp(probabilities[i], 1e-6, 1d - 1e-6);
                double logit = Math.Log(p / (1d - p));
                double calibratedLogit = bucket.Intercept + bucket.Slope * logit;
                double calibratedProbability = 1d / (1d + Math.Exp(-Math.Clamp(calibratedLogit, -30d, 30d)));
                calibrated[i] = Math.Clamp(calibratedProbability, 1e-9, 1d - 1e-9);
                sum += calibrated[i];
            }

            if (sum <= double.Epsilon || !double.IsFinite(sum))
            {
                return (double[])probabilities.Clone();
            }

            for (int i = 0; i < calibrated.Length; i++)
            {
                calibrated[i] /= sum;
            }

            return calibrated;
        }

        private static RaceEvaluationMetrics EvaluateProbabilities(
            IReadOnlyList<Observation> observations,
            IReadOnlyDictionary<Observation, double[]> calibratedByObservation)
        {
            var predictions = new List<float>();
            var labels = new List<float>();
            var raceIds = new List<int>();
            foreach (var observation in observations)
            {
                if (!calibratedByObservation.TryGetValue(observation, out var calibrated))
                {
                    continue;
                }

                for (int i = 0; i < calibrated.Length; i++)
                {
                    predictions.Add((float)calibrated[i]);
                    labels.Add((float)observation.Labels[i]);
                    raceIds.Add(observation.RaceId);
                }
            }

            return RaceMetrics.Compute(raceIds, predictions, labels);
        }

        private static IReadOnlyList<PlattParameters> RankBucketParametersFor(
            Observation observation,
            IReadOnlyList<PlattParameters> parameters)
        {
            return RankBucketParametersForRanks(observation, observation.MarketRanks, parameters);
        }

        private static IReadOnlyList<PlattParameters> RankBucketParametersForRanks(
            Observation observation,
            int[] ranks,
            IReadOnlyList<PlattParameters> parameters)
        {
            var output = new PlattParameters[observation.FieldSize];
            for (int i = 0; i < output.Length; i++)
            {
                int bucket = RankBucketForRank(ranks[i]);
                output[i] = parameters[Math.Clamp(bucket, 0, parameters.Count - 1)];
            }

            return output;
        }

        private static Dictionary<Observation, int[]> BuildModelRanks(
            IReadOnlyList<Observation> observations)
        {
            var ranksByObservation = new Dictionary<Observation, int[]>(observations.Count);
            foreach (var observation in observations)
            {
                var ranks = new int[observation.ModelProbabilities.Length];
                var ordered = Enumerable.Range(0, observation.ModelProbabilities.Length)
                    .OrderByDescending(index => observation.ModelProbabilities[index])
                    .ThenBy(index => index)
                    .ToList();
                for (int position = 0; position < ordered.Count; position++)
                {
                    ranks[ordered[position]] = position + 1;
                }

                ranksByObservation[observation] = ranks;
            }

            return ranksByObservation;
        }

        private static Observation CloneObservationWithProbabilities(
            Observation source,
            double[] probabilities)
        {
            return new Observation
            {
                RaceId = source.RaceId,
                RaceDate = source.RaceDate,
                ModelProbabilities = probabilities,
                MarketProbabilities = source.MarketProbabilities,
                Labels = source.Labels,
                MarketRanks = source.MarketRanks,
                RaceType = source.RaceType,
                Surface = source.Surface,
                RaceClass = source.RaceClass,
                MarketEntropy = source.MarketEntropy,
                StartingPriceProbabilities = source.StartingPriceProbabilities,
                MarketSourceCode = source.MarketSourceCode,
                MarketAnchorCoverage = source.MarketAnchorCoverage
            };
        }

        private static List<Observation> RescaleModelProbabilities(
            IReadOnlyList<Observation> observations,
            double exponentRatio)
        {
            if (Math.Abs(exponentRatio - 1d) < 1e-12)
            {
                return observations.ToList();
            }

            var scaled = new List<Observation>(observations.Count);
            foreach (var observation in observations)
            {
                var probabilities = new double[observation.ModelProbabilities.Length];
                double sum = 0d;
                for (int i = 0; i < probabilities.Length; i++)
                {
                    double value = Math.Pow(
                        Math.Max(observation.ModelProbabilities[i], 1e-12),
                        exponentRatio);
                    probabilities[i] = value;
                    sum += value;
                }

                if (sum > double.Epsilon && double.IsFinite(sum))
                {
                    for (int i = 0; i < probabilities.Length; i++)
                    {
                        probabilities[i] /= sum;
                    }
                }
                else
                {
                    probabilities = (double[])observation.ModelProbabilities.Clone();
                }

                scaled.Add(CloneObservationWithProbabilities(observation, probabilities));
            }

            return scaled;
        }

        private static List<PlattParameters> FitRankBucketParameters(
            IReadOnlyList<Observation> observations,
            PlattParameters globalFallback,
            string prefix)
        {
            var parameters = new List<PlattParameters>();
            for (int bucket = 0; bucket < 5; bucket++)
            {
                int bucketIndex = bucket;
                parameters.Add(FitPlattRefined(
                    observations,
                    (observation, runnerIndex) =>
                        RankBucketForRank(observation.MarketRanks[runnerIndex]) == bucketIndex,
                    $"{prefix}-rank-{bucketIndex}",
                    fallback: globalFallback));
            }

            return parameters;
        }

        private static IReadOnlyList<PlattParameters> FieldBucketParametersFor(
            Observation observation,
            IReadOnlyList<PlattParameters> parameters)
        {
            int bucket = FieldBucket(observation.FieldSize);
            var output = new PlattParameters[observation.FieldSize];
            for (int i = 0; i < output.Length; i++)
            {
                output[i] = parameters[Math.Clamp(bucket, 0, parameters.Count - 1)];
            }

            return output;
        }

        private static PlattParameters FitPlatt(
            IReadOnlyList<Observation> observations,
            Func<Observation, int, bool> bucketPredicate,
            string bucketName,
            PlattParameters? fallback = null,
            Func<Observation, int, double>? probabilitySelector = null)
        {
            var rows = new List<(double Logit, double Label)>();
            foreach (var observation in observations)
            {
                for (int i = 0; i < observation.ModelProbabilities.Length; i++)
                {
                    if (!bucketPredicate(observation, i))
                    {
                        continue;
                    }

                    double rawProbability = probabilitySelector is null
                        ? observation.ModelProbabilities[i]
                        : probabilitySelector(observation, i);
                    double p = Math.Clamp(rawProbability, 1e-6, 1 - 1e-6);
                    rows.Add((Math.Log(p / (1 - p)), observation.Labels[i]));
                }
            }

            if (rows.Count < 200)
            {
                return new PlattParameters
                {
                    Bucket = bucketName,
                    Runners = rows.Count,
                    Intercept = fallback?.Intercept ?? 0,
                    Slope = fallback?.Slope ?? 1
                };
            }

            double bestLoss = double.MaxValue;
            double bestA = 0;
            double bestB = 1;
            for (double a = -0.8; a <= 0.8001; a += 0.05)
            {
                for (double b = 0.5; b <= 1.5001; b += 0.05)
                {
                    double loss = 0;
                    foreach (var (logit, label) in rows)
                    {
                        double z = a + b * logit;
                        double p = 1.0 / (1.0 + Math.Exp(-z));
                        p = Math.Clamp(p, 1e-7, 1 - 1e-7);
                        loss -= label * Math.Log(p) + (1 - label) * Math.Log(1 - p);
                    }

                    if (loss < bestLoss)
                    {
                        bestLoss = loss;
                        bestA = a;
                        bestB = b;
                    }
                }
            }

            return new PlattParameters
            {
                Bucket = bucketName,
                Runners = rows.Count,
                Intercept = Math.Round(bestA, 4),
                Slope = Math.Round(bestB, 4)
            };
        }

        private static PlattParameters FitPlattRefined(
            IReadOnlyList<Observation> observations,
            Func<Observation, int, bool> bucketPredicate,
            string bucketName,
            PlattParameters? fallback = null,
            Func<Observation, int, double>? probabilitySelector = null)
        {
            var rows = new List<(double Logit, double Label)>();
            foreach (var observation in observations)
            {
                for (int i = 0; i < observation.ModelProbabilities.Length; i++)
                {
                    if (!bucketPredicate(observation, i))
                    {
                        continue;
                    }

                    double rawProbability = probabilitySelector is null
                        ? observation.ModelProbabilities[i]
                        : probabilitySelector(observation, i);
                    double p = Math.Clamp(rawProbability, 1e-6, 1 - 1e-6);
                    rows.Add((Math.Log(p / (1 - p)), observation.Labels[i]));
                }
            }

            if (rows.Count < 200)
            {
                return new PlattParameters
                {
                    Bucket = bucketName,
                    Runners = rows.Count,
                    Intercept = fallback?.Intercept ?? 0,
                    Slope = fallback?.Slope ?? 1
                };
            }

            static double Loss(IReadOnlyList<(double Logit, double Label)> data, double a, double b)
            {
                double loss = 0d;
                foreach (var (logit, label) in data)
                {
                    double z = Math.Clamp(a + b * logit, -30d, 30d);
                    loss += Math.Log(1d + Math.Exp(z)) - label * z;
                }

                return loss;
            }

            double intercept = 0d;
            double slope = 1d;
            double currentLoss = Loss(rows, intercept, slope);
            for (int iteration = 0; iteration < 25; iteration++)
            {
                double ga = 0d;
                double gb = 0d;
                double haa = 1e-6;
                double hab = 0d;
                double hbb = 1e-6;
                foreach (var (logit, label) in rows)
                {
                    double z = Math.Clamp(intercept + slope * logit, -30d, 30d);
                    double probability = 1d / (1d + Math.Exp(-z));
                    double difference = probability - label;
                    double weight = Math.Max(probability * (1d - probability), 1e-9);
                    ga += difference;
                    gb += difference * logit;
                    haa += weight;
                    hab += weight * logit;
                    hbb += weight * logit * logit;
                }

                double determinant = haa * hbb - hab * hab;
                if (determinant <= 1e-12 || !double.IsFinite(determinant))
                {
                    break;
                }

                double deltaA = (hbb * ga - hab * gb) / determinant;
                double deltaB = (-hab * ga + haa * gb) / determinant;
                if (!double.IsFinite(deltaA) || !double.IsFinite(deltaB))
                {
                    break;
                }

                double step = 1d;
                bool accepted = false;
                for (int lineSearch = 0; lineSearch < 20; lineSearch++)
                {
                    double nextA = intercept - step * deltaA;
                    double nextB = slope - step * deltaB;
                    if (!double.IsFinite(nextA) || !double.IsFinite(nextB))
                    {
                        step *= 0.5d;
                        continue;
                    }

                    double nextLoss = Loss(rows, nextA, nextB);
                    if (nextLoss <= currentLoss)
                    {
                        intercept = nextA;
                        slope = nextB;
                        currentLoss = nextLoss;
                        accepted = true;
                        break;
                    }

                    step *= 0.5d;
                }

                if (!accepted || step * (Math.Abs(deltaA) + Math.Abs(deltaB)) < 1e-10)
                {
                    break;
                }
            }

            if (!double.IsFinite(intercept) || !double.IsFinite(slope) ||
                slope < 0.05d || slope > 5d)
            {
                return new PlattParameters
                {
                    Bucket = bucketName,
                    Runners = rows.Count,
                    Intercept = fallback?.Intercept ?? 0,
                    Slope = fallback?.Slope ?? 1
                };
            }

            return new PlattParameters
            {
                Bucket = bucketName,
                Runners = rows.Count,
                Intercept = Math.Round(intercept, 4),
                Slope = Math.Round(slope, 4)
            };
        }

        private static int RankBucketForRank(int rank)
        {
            return rank switch
            {
                1 => 0,
                2 => 1,
                3 => 2,
                <= 6 => 3,
                _ => 4
            };
        }

        private static int FieldBucket(int fieldSize)
        {
            return fieldSize <= 8 ? 0 : fieldSize <= 12 ? 1 : 2;
        }

        private static bool TryGetDouble(
            IReadOnlyDictionary<string, object?> row,
            string key,
            out double value)
        {
            value = 0;
            if (!row.TryGetValue(key, out var raw) || raw is null)
            {
                return false;
            }

            try
            {
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                return double.IsFinite(value);
            }
            catch
            {
                return false;
            }
        }
    }
}
