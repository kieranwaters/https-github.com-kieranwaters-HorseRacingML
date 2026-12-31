using System;
using HorseRacingML.Models;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Provides helper methods for calculating bet sizing and odds
    /// related metrics that are shared between automated betting and
    /// offline simulations.
    /// </summary>
    public static class BettingMath
    {
        public static decimal CalculateAiDecimalOdds(double aiProbability)
        {
            if (!double.IsFinite(aiProbability) || aiProbability <= 0 || aiProbability > 1)
            {
                return 0m;
            }

            var inverted = 1.0 / aiProbability;

            if (!double.IsFinite(inverted) || inverted <= 0)
            {
                return 0m;
            }

            if (inverted > (double)decimal.MaxValue)
            {
                return decimal.MaxValue;
            }

            return (decimal)inverted;
        }

        public static decimal CalculateEffectiveDecimalOdds(decimal decimalOdds, decimal commissionRate)
        {
            if (decimalOdds <= 1m)
            {
                return decimalOdds;
            }

            var rate = commissionRate < 0m ? 0m : commissionRate > 1m ? 1m : commissionRate;
            return 1m + (decimalOdds - 1m) * (1m - rate);
        }

        /// <summary>
        /// Derives a fair lay price from the known back price when no lay
        /// ladder is available. The back price implies a win probability of
        /// 1 / backOdds; the inverse of that implied probability is the fair
        /// lay decimal price, which equals backOdds. This is the price used
        /// for historical simulation and as the live fallback when the
        /// scraper did not capture a lay quote.
        /// </summary>
        public static decimal? CalculateDerivedLayDecimalOdds(decimal backDecimalOdds)
        {
            if (backDecimalOdds <= 1m)
            {
                return null;
            }

            var impliedWinProbability = 1d / (double)backDecimalOdds;
            if (!double.IsFinite(impliedWinProbability) ||
                impliedWinProbability <= 0d ||
                impliedWinProbability >= 1d)
            {
                return null;
            }

            // Validate the reciprocal round-trips to a valid exchange price,
            // then return the original back price without floating-point noise.
            var reciprocal = 1d / impliedWinProbability;
            return double.IsFinite(reciprocal) && reciprocal > 1d
                ? backDecimalOdds
                : null;
        }

        public static decimal ApplyPriceSlippage(
            decimal odds,
            decimal slippageRate,
            SimulatorBetSide betSide)
        {
            if (odds <= 1m)
            {
                return odds;
            }

            var slippage = Math.Clamp(slippageRate, 0m, 0.90m);
            if (slippage <= 0m)
            {
                return odds;
            }

            // A worse back fill lowers the back price; a worse lay fill raises
            // the lay price, increasing liability for the same backer stake.
            return betSide == SimulatorBetSide.Lay
                ? 1m + (odds - 1m) * (1m + slippage)
                : 1m + (odds - 1m) * (1m - slippage);
        }

        /// <summary>
        /// Effective decimal odds for a lay bet when the stake is treated as
        /// the liability at risk. If liability R wins (the horse loses), the
        /// gross profit is R * (1 - commission) / (layOdds - 1); the
        /// effective decimal odds on the risk are therefore
        /// 1 + (1 - commission) / (layOdds - 1).
        /// </summary>
        public static decimal CalculateEffectiveLayDecimalOdds(
            decimal layDecimalOdds,
            decimal commissionRate)
        {
            if (layDecimalOdds <= 1m)
            {
                return 0m;
            }

            var rate = commissionRate < 0m ? 0m : commissionRate > 1m ? 1m : commissionRate;
            if (rate >= 1m)
            {
                return 1m;
            }

            return 1m + (1m - rate) / (layDecimalOdds - 1m);
        }

        /// <summary>
        /// Market-implied probability of the horse winning after commission.
        /// For a back bet this is 1 / effectiveBackOdds; for a lay bet it is
        /// 1 - 1 / effectiveLayOdds, matching the same effective-odds basis.
        /// </summary>
        public static double CalculateMarketWinProbability(
            decimal effectiveDecimalOdds,
            SimulatorBetSide betSide)
        {
            if (effectiveDecimalOdds <= 1m)
            {
                return 0d;
            }

            var inverse = 1d / (double)effectiveDecimalOdds;
            return betSide == SimulatorBetSide.Lay
                ? Math.Clamp(1d - inverse, 0d, 1d)
                : inverse;
        }

        /// <summary>
        /// Converts the risk stake tracked by the simulator (back stake or lay
        /// liability) to the amount to enter on the exchange. For a lay bet
        /// this is the backer stake: liability / (lay odds - 1).
        /// </summary>
        public static decimal CalculateExchangeStake(
            decimal riskStake,
            decimal odds,
            SimulatorBetSide betSide)
        {
            if (riskStake <= 0m)
            {
                return 0m;
            }

            if (betSide != SimulatorBetSide.Lay)
            {
                return riskStake;
            }

            return odds > 1m ? riskStake / (odds - 1m) : 0m;
        }

        public static decimal CalculateKellyFraction(
            double probability,
            double decimalOdds,
            decimal? maxFraction = null,
            decimal fractionMultiplier = 1m)
        {
            if (!double.IsFinite(probability) ||
                !double.IsFinite(decimalOdds) ||
                probability <= 0 ||
                probability >= 1 ||
                decimalOdds <= 1)
            {
                return 0m;
            }

            var b = decimalOdds - 1.0;
            if (Math.Abs(b) < double.Epsilon)
            {
                return 0m;
            }

            var q = 1.0 - probability;
            var fraction = (b * probability - q) / b;

            if (!double.IsFinite(fraction))
            {
                return 0m;
            }

            var result = (decimal)fraction;
            if (result < 0m)
            {
                result = 0m;
            }

            // Fractional Kelly: with parameter uncertainty (estimated rather
            // than known probabilities) full Kelly overbets. Apply the
            // multiplier before the hard bankroll cap so the cap remains the
            // final safety limit.
            var multiplier = Math.Clamp(fractionMultiplier, 0m, 1m);
            result *= multiplier;

            if (maxFraction.HasValue && result > maxFraction.Value)
            {
                result = maxFraction.Value;
            }

            if (result > 1m)
            {
                result = 1m;
            }

            return result;
        }

        /// <summary>
        /// Returns the stake to prefill for a manual Betfair back bet: the
        /// requested stake (default £1) capped at the available account
        /// balance, rounded down to whole pence so it can never exceed the
        /// balance.
        /// </summary>
        public static decimal CalculateAffordableBackStake(decimal bankroll, decimal requestedStake = 1m)
        {
            if (bankroll <= 0m || requestedStake <= 0m)
            {
                return 0m;
            }

            var stake = Math.Min(requestedStake, bankroll);
            return decimal.Round(stake, 2, MidpointRounding.ToZero);
        }

        /// <summary>
        /// Returns the backer's stake to prefill for a manual Betfair lay bet:
        /// the requested stake (default £1) capped so the liability
        /// (stake × (odds − 1)) does not exceed the available balance, rounded
        /// down to whole pence.
        /// </summary>
        public static decimal CalculateAffordableLayStake(
            decimal bankroll,
            decimal decimalOdds,
            decimal requestedStake = 1m)
        {
            if (bankroll <= 0m || requestedStake <= 0m || decimalOdds <= 1m)
            {
                return 0m;
            }

            var liabilityPerUnit = decimalOdds - 1m;
            if (liabilityPerUnit <= 0m)
            {
                return 0m;
            }

            var maxAffordableStake = bankroll / liabilityPerUnit;
            var stake = Math.Min(requestedStake, maxAffordableStake);
            return decimal.Round(stake, 2, MidpointRounding.ToZero);
        }

        public static decimal CalculateSequentialStake(decimal bankroll, decimal kellyFraction)
        {
            if (bankroll <= 0m || kellyFraction <= 0m)
            {
                return 0m;
            }

            var stake = bankroll * kellyFraction;
            if (stake <= 0m)
            {
                return 0m;
            }

            if (stake > bankroll)
            {
                stake = bankroll;
            }

            stake = decimal.Round(stake, 2, MidpointRounding.ToZero);

            return stake;
        }
    }
}
