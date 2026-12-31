using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Models;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Chooses the runner to prefill and works out the Betfair odds that would
    /// satisfy the active Day Report filter for Back and Lay bets. This only
    /// prepares a manual bet slip; it never places a bet.
    /// </summary>
    public static class BetfairBetSlipPlanner
    {
        public static RunnerDayReport? SelectDefaultBackRunner(
            RaceDayReport? race,
            SimulatorFilterRequest? filter = null)
            => SelectDefaultRunner(race, filter, SimulatorBetSide.Back);

        public static RunnerDayReport? SelectDefaultRunner(
            RaceDayReport? race,
            SimulatorFilterRequest? filter,
            SimulatorBetSide side)
        {
            if (side != SimulatorBetSide.Back && side != SimulatorBetSide.Lay)
            {
                return null;
            }

            if (race?.Runners is null || race.Runners.Count == 0)
            {
                return null;
            }

            var identifiable = race.Runners
                .Where(IsIdentifiable)
                .Where(runner => filter is null || CalculateRequiredOdds(race, runner, filter, side).HasValue)
                .ToList();

            if (identifiable.Count == 0)
            {
                return null;
            }

            var recommended = identifiable
                .Where(runner => runner.IsRecommended && runner.BetSide == side)
                .OrderByDescending(runner => runner.Edge ?? double.NegativeInfinity)
                .FirstOrDefault();

            if (recommended is not null)
            {
                return recommended;
            }

            if (side == SimulatorBetSide.Lay)
            {
                return identifiable
                    .Where(runner => runner.AiProbability.HasValue)
                    .OrderBy(runner => runner.AiProbability!.Value)
                    .ThenByDescending(runner => runner.Differential ?? double.NegativeInfinity)
                    .FirstOrDefault()
                    ?? identifiable.FirstOrDefault();
            }

            return identifiable
                .Where(runner =>
                    runner.AiProbability.HasValue &&
                    (filter is not null ||
                     (runner.MarketDecimalOdds.HasValue && runner.MarketDecimalOdds.Value > 1m)))
                .OrderByDescending(runner => runner.AiProbability!.Value)
                .ThenByDescending(runner => runner.Differential ?? double.NegativeInfinity)
                .FirstOrDefault()
                ?? identifiable
                    .OrderByDescending(runner => runner.AiProbability ?? double.NegativeInfinity)
                    .ThenByDescending(runner => runner.Differential ?? double.NegativeInfinity)
                    .FirstOrDefault();
        }

        /// <summary>
        /// Returns the minimum Betfair back odds that would make the runner
        /// satisfy the active filter's value thresholds (minimum edge,
        /// MinOdds/MaxOdds, AI probability bounds, commission and price
        /// slippage), rounded up to a valid Betfair odds tick. Returns null when
        /// no back price can satisfy those thresholds.
        /// </summary>
        public static decimal? CalculateRequiredBackOdds(
            RaceDayReport? race,
            RunnerDayReport? runner,
            SimulatorFilterRequest? filter)
            => CalculateRequiredOdds(race, runner, filter, SimulatorBetSide.Back);

        /// <summary>
        /// Returns the maximum Betfair lay odds that would make the runner
        /// satisfy the active filter's value thresholds, rounded down to a
        /// valid Betfair odds tick. Higher lay odds reduce the layer's edge, so
        /// any matched lay at or below this price still satisfies those
        /// thresholds. Returns null when no lay price can satisfy them.
        /// </summary>
        public static decimal? CalculateRequiredLayOdds(
            RaceDayReport? race,
            RunnerDayReport? runner,
            SimulatorFilterRequest? filter)
            => CalculateRequiredOdds(race, runner, filter, SimulatorBetSide.Lay);

        public static decimal? CalculateRequiredOdds(
            RaceDayReport? race,
            RunnerDayReport? runner,
            SimulatorFilterRequest? filter,
            SimulatorBetSide side)
        {
            if (runner is null || filter is null)
            {
                return null;
            }

            if (side != SimulatorBetSide.Back && side != SimulatorBetSide.Lay)
            {
                return null;
            }

            if (race is not null && !DayReportRecommendationService.PassesOuterDateFilter(race, filter))
            {
                return null;
            }

            if (filter.PortfolioFilters is { Count: > 0 })
            {
                decimal? selected = null;
                foreach (var leg in filter.PortfolioFilters)
                {
                    if (leg is null)
                    {
                        continue;
                    }

                    if (race is not null &&
                        !DayReportRecommendationService.PassesRaceFilter(race, race.Runners?.Count ?? 0, leg))
                    {
                        continue;
                    }

                    // In a portfolio/union filter the outer filter decides the
                    // evaluated side, commission and slippage, while each leg
                    // supplies its own value/odds thresholds. Saved legs often
                    // still carry the enum default BetSide=Back even when the
                    // active portfolio is Lay, so align the leg to the side
                    // being calculated.
                    var effectiveLeg = leg.Clone();
                    effectiveLeg.BetSide = side;
                    effectiveLeg.CommissionPercent = filter.CommissionPercent;
                    effectiveLeg.PriceSlippagePercent = filter.PriceSlippagePercent;
                    effectiveLeg.PriceSource = filter.PriceSource;

                    var odds = CalculateRequiredOddsForSingleFilter(runner, effectiveLeg, side);
                    if (!odds.HasValue)
                    {
                        continue;
                    }

                    // A back bet qualifies at or above its minimum qualifying
                    // odds; a lay bet qualifies at or below its maximum
                    // qualifying odds. Pick the most permissive matching leg.
                    if (!selected.HasValue ||
                        (side == SimulatorBetSide.Back ? odds.Value < selected.Value : odds.Value > selected.Value))
                    {
                        selected = odds;
                    }
                }

                return selected;
            }

            if (race is not null &&
                !DayReportRecommendationService.PassesRaceFilter(race, filter))
            {
                return null;
            }

            return CalculateRequiredOddsForSingleFilter(runner, filter, side);
        }

        private static decimal? CalculateRequiredOddsForSingleFilter(
            RunnerDayReport runner,
            SimulatorFilterRequest filter,
            SimulatorBetSide side)
        {
            // The user can prefill either side from the modal even when the
            // report filter is evaluating the other side; the side-specific
            // thresholds (edge, odds, commission, slippage, AI probability
            // limits) are still the active filter's requirements.
            return side == SimulatorBetSide.Back
                ? CalculateRequiredBackOddsForSingleFilter(runner, filter)
                : CalculateRequiredLayOddsForSingleFilter(runner, filter);
        }

        private static bool TryReadProbabilityAndFilterBasics(
            RunnerDayReport runner,
            SimulatorFilterRequest filter,
            out double probability,
            out decimal p,
            out decimal commission,
            out decimal slippage,
            out decimal minEdge,
            out decimal? maxEdge)
        {
            probability = 0d;
            p = 0m;
            commission = 0m;
            slippage = 0m;
            minEdge = 0m;
            maxEdge = null;

            if (!runner.AiProbability.HasValue)
            {
                return false;
            }

            probability = runner.AiProbability.Value;
            if (!double.IsFinite(probability) || probability <= 0d || probability > 1d)
            {
                return false;
            }

            p = (decimal)probability;
            commission = Math.Clamp(filter.CommissionPercent / 100m, 0m, 1m);
            slippage = Math.Clamp(filter.PriceSlippagePercent / 100m, 0m, 0.90m);
            if (commission >= 1m)
            {
                return false;
            }

            var minAiProbability = Math.Clamp(filter.MinAiProbabilityPercent / 100m, 0m, 1m);
            if (p < minAiProbability)
            {
                return false;
            }

            if (filter.MaxAiProbabilityPercent.HasValue)
            {
                var maxAiProbability = Math.Clamp(filter.MaxAiProbabilityPercent.Value / 100m, 0m, 1m);
                if (p > maxAiProbability)
                {
                    return false;
                }
            }

            minEdge = filter.MinEdgePercent / 100m;
            maxEdge = filter.MaxEdgePercent.HasValue
                ? filter.MaxEdgePercent.Value / 100m
                : null;
            return !maxEdge.HasValue || minEdge <= maxEdge.Value;
        }

        private static decimal? CalculateRequiredBackOddsForSingleFilter(
            RunnerDayReport runner,
            SimulatorFilterRequest filter)
        {
            if (!TryReadProbabilityAndFilterBasics(
                    runner,
                    filter,
                    out var probability,
                    out var p,
                    out var commission,
                    out var slippage,
                    out var minEdge,
                    out var maxEdge))
            {
                return null;
            }

            // Edge = AI probability * effective odds - 1, where effective odds
            // are after the filter's commission and price slippage.
            var requiredEffectiveOdds = (1m + minEdge) / p;
            var requiredSelectedOdds = 1m + ((requiredEffectiveOdds - 1m) / (1m - commission));
            requiredSelectedOdds = Math.Max(
                requiredSelectedOdds,
                Math.Max(1.01m, filter.MinOdds));
            if (requiredSelectedOdds <= 1m)
            {
                requiredSelectedOdds = 1.01m;
            }

            var requiredBetfairOdds = 1m + ((requiredSelectedOdds - 1m) / (1m - slippage));

            decimal? maxSelectedOdds = filter.MaxOdds;
            if (maxEdge.HasValue)
            {
                var maxEffectiveOdds = (1m + maxEdge.Value) / p;
                var maxEdgeSelectedOdds = 1m + ((maxEffectiveOdds - 1m) / (1m - commission));
                maxSelectedOdds = maxSelectedOdds.HasValue
                    ? Math.Min(maxSelectedOdds.Value, maxEdgeSelectedOdds)
                    : maxEdgeSelectedOdds;
            }

            if (maxSelectedOdds.HasValue)
            {
                var maxBetfairOdds = 1m + ((maxSelectedOdds.Value - 1m) / (1m - slippage));
                if (requiredBetfairOdds > maxBetfairOdds + 0.000001m)
                {
                    return null;
                }
            }

            var candidate = RoundUpToBetfairTick(requiredBetfairOdds);
            if (candidate <= 1m)
            {
                candidate = 1.01m;
            }

            for (var attempt = 0; attempt < 20; attempt++)
            {
                var selectedOdds = BettingMath.ApplyPriceSlippage(
                    candidate,
                    slippage,
                    SimulatorBetSide.Back);
                if (selectedOdds <= 1m)
                {
                    candidate = NextBetfairTick(candidate);
                    continue;
                }

                if (filter.MinOdds > 0m && selectedOdds < filter.MinOdds)
                {
                    candidate = NextBetfairTick(candidate);
                    continue;
                }

                if (filter.MaxOdds.HasValue && selectedOdds > filter.MaxOdds.Value + 0.0000001m)
                {
                    return null;
                }

                var effectiveOdds = BettingMath.CalculateEffectiveDecimalOdds(selectedOdds, commission);
                if (effectiveOdds <= 1m)
                {
                    return null;
                }

                var edge = probability * (double)effectiveOdds - 1d;
                if (edge < (double)minEdge)
                {
                    candidate = NextBetfairTick(candidate);
                    continue;
                }

                if (maxEdge.HasValue && edge > (double)maxEdge.Value)
                {
                    return null;
                }

                return candidate;
            }

            return null;
        }

        private static decimal? CalculateRequiredLayOddsForSingleFilter(
            RunnerDayReport runner,
            SimulatorFilterRequest filter)
        {
            if (!TryReadProbabilityAndFilterBasics(
                    runner,
                    filter,
                    out var probability,
                    out var p,
                    out var commission,
                    out var slippage,
                    out var minEdge,
                    out var maxEdge))
            {
                return null;
            }

            var layWinProbability = 1m - p;
            if (layWinProbability <= 0m)
            {
                return null;
            }

            // Layer effective odds fall as the lay price rises:
            // effective = 1 + (1 - commission) / (layOdds - 1),
            // edge = (1 - AI probability) * effective - 1.
            decimal? maxSelectedOdds = filter.MaxOdds;
            var requiredEffectiveOdds = (1m + minEdge) / layWinProbability;
            if (requiredEffectiveOdds > 1m)
            {
                var maxFromMinEdge = 1m + ((1m - commission) / (requiredEffectiveOdds - 1m));
                maxSelectedOdds = maxSelectedOdds.HasValue
                    ? Math.Min(maxSelectedOdds.Value, maxFromMinEdge)
                    : maxFromMinEdge;
            }

            if (!maxSelectedOdds.HasValue)
            {
                return null;
            }

            var minSelectedOdds = Math.Max(1.01m, filter.MinOdds);
            if (maxEdge.HasValue)
            {
                var maxEffectiveOdds = (1m + maxEdge.Value) / layWinProbability;
                if (maxEffectiveOdds <= 1m)
                {
                    return null;
                }

                var minFromMaxEdge = 1m + ((1m - commission) / (maxEffectiveOdds - 1m));
                minSelectedOdds = Math.Max(minSelectedOdds, minFromMaxEdge);
            }

            if (minSelectedOdds > maxSelectedOdds.Value + 0.000001m)
            {
                return null;
            }

            var maxBetfairOdds = 1m + ((maxSelectedOdds.Value - 1m) / (1m + slippage));
            var minBetfairOdds = 1m + ((minSelectedOdds - 1m) / (1m + slippage));
            if (maxBetfairOdds < minBetfairOdds - 0.000001m)
            {
                return null;
            }

            var candidate = RoundDownToBetfairTick(maxBetfairOdds);
            if (candidate < 1.01m || candidate < minBetfairOdds - 0.000001m)
            {
                return null;
            }

            for (var attempt = 0; attempt < 20; attempt++)
            {
                var selectedOdds = BettingMath.ApplyPriceSlippage(
                    candidate,
                    slippage,
                    SimulatorBetSide.Lay);
                if (selectedOdds <= 1m)
                {
                    return null;
                }

                if (filter.MinOdds > 0m && selectedOdds < filter.MinOdds - 0.0000001m)
                {
                    return null;
                }

                if (filter.MaxOdds.HasValue && selectedOdds > filter.MaxOdds.Value + 0.0000001m)
                {
                    candidate = NextLowerBetfairTick(candidate);
                    if (candidate < minBetfairOdds - 0.000001m)
                    {
                        return null;
                    }

                    continue;
                }

                var effectiveOdds = BettingMath.CalculateEffectiveLayDecimalOdds(selectedOdds, commission);
                if (effectiveOdds <= 1m)
                {
                    return null;
                }

                var edge = (1d - probability) * (double)effectiveOdds - 1d;
                if (edge > (double)minEdge)
                {
                    if (maxEdge.HasValue && edge > (double)maxEdge.Value)
                    {
                        return null;
                    }

                    return candidate;
                }

                if (edge < (double)minEdge)
                {
                    candidate = NextLowerBetfairTick(candidate);
                    if (candidate < minBetfairOdds - 0.000001m)
                    {
                        return null;
                    }

                    continue;
                }

                if (maxEdge.HasValue && edge > (double)maxEdge.Value)
                {
                    return null;
                }

                return candidate;
            }

            return null;
        }

        internal static decimal RoundUpToBetfairTick(decimal odds)
        {
            if (odds <= 1.01m)
            {
                return 1.01m;
            }

            var step = BetfairTickStep(odds);
            var rounded = Math.Ceiling(odds / step) * step;
            return decimal.Round(rounded, 2, MidpointRounding.AwayFromZero);
        }

        internal static decimal RoundDownToBetfairTick(decimal odds)
        {
            if (odds < 1.01m)
            {
                return 0m;
            }

            var step = BetfairTickStep(odds);
            var rounded = Math.Floor(odds / step) * step;
            return decimal.Round(rounded, 2, MidpointRounding.AwayFromZero);
        }

        internal static decimal NextBetfairTick(decimal odds)
        {
            var step = BetfairTickStep(odds + 0.0001m);
            var rounded = decimal.Round(odds, 2, MidpointRounding.AwayFromZero);
            return decimal.Round(rounded + step, 2, MidpointRounding.AwayFromZero);
        }

        internal static decimal NextLowerBetfairTick(decimal odds)
        {
            var step = BetfairTickStep(Math.Max(1.01m, odds - 0.0001m));
            var rounded = decimal.Round(odds, 2, MidpointRounding.AwayFromZero);
            return decimal.Round(rounded - step, 2, MidpointRounding.AwayFromZero);
        }

        private static decimal BetfairTickStep(decimal odds) => odds switch
        {
            <= 2.00m => 0.01m,
            <= 3.00m => 0.02m,
            <= 4.00m => 0.05m,
            <= 6.00m => 0.10m,
            <= 10.00m => 0.20m,
            <= 20.00m => 0.50m,
            <= 30.00m => 1m,
            <= 50.00m => 2m,
            <= 100.00m => 5m,
            _ => 10m
        };

        private static bool IsIdentifiable(RunnerDayReport runner)
            => runner is not null &&
               (!string.IsNullOrWhiteSpace(runner.SelectionId) ||
                !string.IsNullOrWhiteSpace(runner.HorseName));
    }
}
