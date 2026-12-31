using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Models;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Replays the cached evaluation predictions with an arbitrary set of
    /// betting filters. This is deliberately separate from the trainer: no
    /// TensorFlow work happens here, so the page can re-price a filter change
    /// in milliseconds.
    /// </summary>
    public static class BettingSimulationEngine
    {
        public static BettingSimulationResult Simulate(
            BettingSimulationSnapshot snapshot,
            SimulatorFilterRequest filter,
            bool collectDetails = true)
        {
            if (snapshot is null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            filter ??= new SimulatorFilterRequest();
            var portfolioLegs = BuildPortfolioLegs(filter);
            // The historical simulator evaluates one side at a time. Both is a
            // Day Report recommendation mode; if it reaches the simulator,
            // fall back to Back rather than silently treating it as Lay.
            var betSide = filter.BetSide == SimulatorBetSide.Both
                ? SimulatorBetSide.Back
                : filter.BetSide;

            decimal bankroll = Math.Max(0m, filter.StartingBankroll);
            decimal startingBankroll = bankroll;
            decimal totalStaked = 0m;
            decimal grossWinnings = 0m;
            decimal grossLosses = 0m;
            decimal peakBankroll = startingBankroll;
            decimal maxDrawdown = 0m;
            decimal maxDrawdownPercent = 0m;
            decimal expectedProfit = 0m;
            double expectedWins = 0d;
            int wins = 0;
            int betCount = 0;
            int longestWinStreak = 0;
            int longestLosingStreak = 0;
            int currentWinStreak = 0;
            int currentLosingStreak = 0;
            decimal sumEdge = 0m;
            decimal sumOdds = 0m;
            decimal sumEffectiveOdds = 0m;
            decimal sumAiProbability = 0m;
            decimal sumMarketProbability = 0m;
            decimal sumStake = 0m;
            decimal breakEvenWeightedReturn = 0m;

            decimal commission = Math.Clamp(filter.CommissionPercent / 100m, 0m, 1m);
            decimal maxKelly = Math.Clamp(filter.MaxKellyPercent / 100m, 0m, 1m);
            decimal kellyMultiplier = Math.Clamp(filter.KellyMultiplier, 0m, 1m);
            double uncertaintyShrinkScale = Math.Clamp((double)filter.UncertaintyShrinkScale, 0d, 10d);
            double uncertaintyZ = Math.Clamp((double)filter.UncertaintyZScore, 0d, 5d);
            decimal minEdge = filter.MinEdgePercent / 100m;
            decimal? maxEdge = filter.MaxEdgePercent.HasValue
                ? filter.MaxEdgePercent.Value / 100m
                : null;
            decimal minAiProbability = Math.Clamp(filter.MinAiProbabilityPercent / 100m, 0m, 1m);
            decimal? maxAiProbability = filter.MaxAiProbabilityPercent.HasValue
                ? Math.Clamp(filter.MaxAiProbabilityPercent.Value / 100m, 0m, 1m)
                : null;
            decimal slippage = Math.Clamp(filter.PriceSlippagePercent / 100m, 0m, 0.90m);
            decimal maxStakePercent = Math.Clamp(filter.MaxStakePercent, 0m, 100m) / 100m;
            decimal maxDailyStakePercent = Math.Clamp(filter.MaxDailyStakePercent, 0m, 100m) / 100m;
            decimal maxDailyLossPercent = Math.Clamp(filter.MaxDailyLossPercent, 0m, 100m) / 100m;

            var bets = new List<SimulatorBet>();
            var equity = collectDetails
                ? new List<SimulatorEquityPoint>
                {
                    new()
                    {
                        BetNumber = 0,
                        Bankroll = startingBankroll,
                        Profit = 0m
                    }
                }
                : new List<SimulatorEquityPoint>();

            var betDays = new HashSet<DateTime>();
            var betCourses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ulong selectionHash = 14695981039346656037UL;
            static void HashInt(ref ulong hash, int value)
            {
                hash ^= (ulong)(uint)value;
                hash *= 1099511628211UL;
            }

            static void HashText(ref ulong hash, string? value)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    foreach (char character in value.ToUpperInvariant())
                    {
                        hash ^= character;
                        hash *= 1099511628211UL;
                    }
                }

                hash ^= 0xFFFFUL;
                hash *= 1099511628211UL;
            }

            HashInt(ref selectionHash, (int)betSide);

            int racesConsidered = 0;
            int racesPassedRaceFilter = 0;
            int racesSkippedLowSpread = 0;
            int racesWithCandidate = 0;
            int racesWithStake = 0;
            int unpricedRunnerRows = 0;
            bool stoppedForBankroll = false;

            DateTime? currentDay = null;
            decimal dayStartBankroll = startingBankroll;
            decimal dayStaked = 0m;
            decimal dayProfit = 0m;

            if (bankroll > 0m)
            {
                var orderedRaces = snapshot.RacesPreSorted && snapshot.Races.Count > 0
                    ? (IEnumerable<SimulatorRace>)snapshot.Races
                    : GetRaces(snapshot)
                        .OrderBy(race => race.RaceDate ?? DateTime.MaxValue)
                        .ThenBy(race => race.RaceId);
                foreach (var race in orderedRaces)
                {
                    if (bankroll <= 0m)
                    {
                        stoppedForBankroll = true;
                        break;
                    }

                    racesConsidered++;
                    var rows = race.Runners;
                    if (rows.Count == 0)
                    {
                        continue;
                    }

                    List<SimulatorCandidate> candidates;
                    if (portfolioLegs is null)
                    {
                        if (!PassesRaceFilter(race, rows.Count, filter))
                        {
                            continue;
                        }

                        racesPassedRaceFilter++;

                        double rawMin = rows.Min(row => row.RawProbability);
                        double rawMax = rows.Max(row => row.RawProbability);
                        if (rawMax - rawMin < (double)filter.MinProbabilitySpread)
                        {
                            // Match the live normaliser: do not turn an
                            // uninformative near-uniform vector into bets.
                            racesSkippedLowSpread++;
                            continue;
                        }

                        candidates = new List<SimulatorCandidate>(rows.Count);
                        foreach (var row in rows)
                        {
                            var candidate = BuildCandidate(
                                row,
                                commission,
                                slippage,
                                maxKelly,
                                kellyMultiplier,
                                filter.PriceSource,
                                betSide,
                                uncertaintyShrinkScale,
                                uncertaintyZ);
                            if (candidate is null)
                            {
                                if (ResolvePrice(row, filter.PriceSource, betSide) is null)
                                {
                                    unpricedRunnerRows++;
                                }

                                continue;
                            }

                            if (candidate.Edge < (double)minEdge)
                            {
                                continue;
                            }

                            if (maxEdge.HasValue && candidate.Edge > (double)maxEdge.Value)
                            {
                                continue;
                            }

                            if ((decimal)candidate.ModelWinProbability < minAiProbability ||
                                (maxAiProbability.HasValue &&
                                 (decimal)candidate.ModelWinProbability > maxAiProbability.Value))
                            {
                                continue;
                            }

                            if (candidate.DecimalOdds < filter.MinOdds ||
                                (filter.MaxOdds.HasValue &&
                                 candidate.DecimalOdds > filter.MaxOdds.Value))
                            {
                                continue;
                            }

                            candidates.Add(candidate);
                        }
                    }
                    else
                    {
                        if (!PassesOuterDateFilter(race, filter))
                        {
                            continue;
                        }

                        bool anyPassedRaceFilter = false;
                        bool rawComputed = false;
                        double rawMin = 0d;
                        double rawMax = 0d;
                        List<PortfolioLegSpec>? eligibleLegs = null;
                        foreach (var leg in portfolioLegs)
                        {
                            if (!PassesRaceFilter(race, rows.Count, leg.Filter))
                            {
                                continue;
                            }

                            if (!rawComputed)
                            {
                                rawMin = rows.Min(row => row.RawProbability);
                                rawMax = rows.Max(row => row.RawProbability);
                                rawComputed = true;
                            }

                            anyPassedRaceFilter = true;
                            if (rawMax - rawMin < leg.MinProbabilitySpread)
                            {
                                continue;
                            }

                            eligibleLegs ??= new List<PortfolioLegSpec>();
                            eligibleLegs.Add(leg);
                        }

                        if (!anyPassedRaceFilter)
                        {
                            continue;
                        }

                        racesPassedRaceFilter++;
                        if (eligibleLegs is null)
                        {
                            racesSkippedLowSpread++;
                            continue;
                        }

                        candidates = new List<SimulatorCandidate>(rows.Count);
                        foreach (var row in rows)
                        {
                            var candidate = BuildCandidate(
                                row,
                                commission,
                                slippage,
                                maxKelly,
                                kellyMultiplier,
                                filter.PriceSource,
                                betSide,
                                uncertaintyShrinkScale,
                                uncertaintyZ);
                            if (candidate is null)
                            {
                                if (ResolvePrice(row, filter.PriceSource, betSide) is null)
                                {
                                    unpricedRunnerRows++;
                                }

                                continue;
                            }

                            bool eligibleForAnyLeg = false;
                            foreach (var leg in eligibleLegs)
                            {
                                if (candidate.Edge < (double)leg.MinEdge)
                                {
                                    continue;
                                }

                                if (leg.MaxEdge.HasValue &&
                                    candidate.Edge > (double)leg.MaxEdge.Value)
                                {
                                    continue;
                                }

                                if ((decimal)candidate.ModelWinProbability < leg.MinAiProbability ||
                                    (leg.MaxAiProbability.HasValue &&
                                     (decimal)candidate.ModelWinProbability > leg.MaxAiProbability.Value))
                                {
                                    continue;
                                }

                                if (candidate.DecimalOdds < leg.MinOdds ||
                                    (leg.MaxOdds.HasValue &&
                                     candidate.DecimalOdds > leg.MaxOdds.Value))
                                {
                                    continue;
                                }

                                eligibleForAnyLeg = true;
                                break;
                            }

                            if (eligibleForAnyLeg)
                            {
                                candidates.Add(candidate);
                            }
                        }
                    }

                    if (candidates.Count == 0)
                    {
                        continue;
                    }

                    racesWithCandidate++;

                    var ordered = OrderCandidates(candidates, filter.SelectionStrategy);
                    int raceBets = 0;
                    int betsToPlace = Math.Clamp(filter.BetsPerRace, 1, 10);

                    foreach (var candidate in ordered)
                    {
                        if (raceBets >= betsToPlace || bankroll <= 0m)
                        {
                            break;
                        }

                        var raceDay = race.RaceDate?.Date;
                        if (currentDay != raceDay)
                        {
                            currentDay = raceDay;
                            dayStartBankroll = bankroll;
                            dayStaked = 0m;
                            dayProfit = 0m;
                        }

                        if (maxDailyStakePercent > 0m &&
                            dayStaked >= dayStartBankroll * maxDailyStakePercent)
                        {
                            break;
                        }

                        if (maxDailyLossPercent > 0m &&
                            dayStartBankroll > 0m &&
                            dayProfit <= -dayStartBankroll * maxDailyLossPercent)
                        {
                            break;
                        }

                        var stake = CalculateStake(bankroll, candidate, filter, maxKelly, kellyMultiplier);
                        if (stake <= 0m)
                        {
                            continue;
                        }

                        if (maxStakePercent > 0m)
                        {
                            stake = Math.Min(stake, bankroll * maxStakePercent);
                        }

                        if (filter.MaxStakeAmount.HasValue)
                        {
                            stake = Math.Min(stake, Math.Max(0m, filter.MaxStakeAmount.Value));
                        }

                        if (maxDailyStakePercent > 0m)
                        {
                            var remainingDaily = dayStartBankroll * maxDailyStakePercent - dayStaked;
                            stake = Math.Min(stake, Math.Max(0m, remainingDaily));
                        }

                        stake = Math.Min(stake, bankroll);
                        stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
                        if (stake <= 0m || stake < filter.MinStake)
                        {
                            continue;
                        }

                        bankroll -= stake;
                        totalStaked += stake;
                        dayStaked += stake;

                        // Back wins only when the horse wins; lay wins when the
                        // horse loses. EffectiveDecimalOdds is expressed on the
                        // risk stake (back stake or lay liability), so settlement
                        // and bankroll updates are identical for both sides.
                        bool won = betSide == SimulatorBetSide.Lay
                            ? !candidate.Row.Won
                            : candidate.Row.Won;
                        decimal profit;
                        if (won)
                        {
                            wins++;
                            currentWinStreak++;
                            currentLosingStreak = 0;
                            longestWinStreak = Math.Max(longestWinStreak, currentWinStreak);
                            profit = stake * (candidate.EffectiveDecimalOdds - 1m);
                            grossWinnings += profit;
                            bankroll += stake * candidate.EffectiveDecimalOdds;
                        }
                        else
                        {
                            currentLosingStreak++;
                            currentWinStreak = 0;
                            longestLosingStreak = Math.Max(longestLosingStreak, currentLosingStreak);
                            profit = -stake;
                            grossLosses += stake;
                        }

                        dayProfit += profit;
                        raceBets++;

                        var betExpectedProfit = stake *
                            ((decimal)candidate.Probability * candidate.EffectiveDecimalOdds - 1m);
                        expectedProfit += betExpectedProfit;
                        expectedWins += candidate.Probability;

                        peakBankroll = Math.Max(peakBankroll, bankroll);
                        decimal drawdown = peakBankroll - bankroll;
                        if (drawdown > maxDrawdown)
                        {
                            maxDrawdown = drawdown;
                            maxDrawdownPercent = peakBankroll > 0m
                                ? drawdown / peakBankroll
                                : 0m;
                        }

                        betCount++;
                        sumEdge += (decimal)candidate.Edge;
                        sumOdds += candidate.DecimalOdds;
                        sumEffectiveOdds += candidate.EffectiveDecimalOdds;
                        sumAiProbability += (decimal)candidate.RawProbability;
                        sumMarketProbability += (decimal)candidate.MarketProbability;
                        sumStake += stake;
                        breakEvenWeightedReturn += stake * candidate.EffectiveDecimalOdds;
                        betDays.Add(race.RaceDate?.Date ?? DateTime.MinValue);
                        if (!string.IsNullOrWhiteSpace(race.CourseName))
                        {
                            betCourses.Add(race.CourseName.Trim());
                        }

                        HashInt(ref selectionHash, race.RaceId);
                        HashText(ref selectionHash, candidate.Row.HorseName);
                        HashInt(ref selectionHash, candidate.Row.FinishPosition ?? 0);

                        if (collectDetails)
                        {
                            bets.Add(new SimulatorBet
                            {
                                RaceId = candidate.Row.RaceId,
                                RaceDate = candidate.Row.RaceDate,
                                RaceTitle = candidate.Row.RaceTitle,
                                CourseName = candidate.Row.CourseName,
                                HorseName = candidate.Row.HorseName,
                                RaceType = candidate.Row.RaceType,
                                Class = candidate.Row.Class,
                                AgeRestriction = candidate.Row.AgeRestriction,
                                Surface = candidate.Row.Surface,
                                Going = candidate.Row.Going,
                                DistanceYards = candidate.Row.DistanceYards,
                                DistanceText = candidate.Row.DistanceText,
                                RunnerCount = candidate.Row.RunnerCount,
                                FinishPosition = candidate.Row.FinishPosition,
                                BetSide = betSide,
                                DecimalOdds = candidate.DecimalOdds,
                                EffectiveDecimalOdds = candidate.EffectiveDecimalOdds,
                                ExchangeStake = decimal.Round(
                                    BettingMath.CalculateExchangeStake(
                                        stake,
                                        candidate.DecimalOdds,
                                        betSide),
                                    2,
                                    MidpointRounding.ToZero),
                                BetfairSp = candidate.Row.BetfairSp,
                                BetfairLastTradedPrice = candidate.Row.BetfairLastTradedPrice,
                                PriceSource = filter.PriceSource,
                                ClvPercent = CalculateClv(candidate.DecimalOdds, candidate.Row.BetfairSp, betSide),
                                AiProbability = candidate.RawProbability,
                                AdjustedProbability = candidate.Probability,
                                MemberProbabilityStdDev = candidate.Row.MemberProbabilityStdDev,
                                MarketProbability = candidate.MarketProbability,
                                Differential = candidate.Differential,
                                Edge = candidate.Edge,
                                Stake = stake,
                                Won = won,
                                Profit = profit,
                                ExpectedProfit = betExpectedProfit,
                                BankrollAfter = bankroll
                            });

                            equity.Add(new SimulatorEquityPoint
                            {
                                BetNumber = betCount,
                                RaceDate = candidate.Row.RaceDate,
                                Bankroll = bankroll,
                                Profit = bankroll - startingBankroll
                            });
                        }
                    }

                    if (raceBets > 0)
                    {
                        racesWithStake++;
                    }
                }
            }

            if (bankroll <= 0m && racesConsidered > 0)
            {
                stoppedForBankroll = true;
            }

            var statistics = collectDetails
                ? CalculateStatistics(bets, filter)
                : new SimulatorStatistics();
            double averageEdge = collectDetails
                ? (bets.Count == 0 ? 0d : bets.Average(bet => bet.Edge))
                : (betCount == 0 ? 0d : (double)(sumEdge / betCount));
            double averageOdds = collectDetails
                ? (bets.Count == 0 ? 0d : bets.Average(bet => (double)bet.DecimalOdds))
                : (betCount == 0 ? 0d : (double)(sumOdds / betCount));
            double averageEffectiveOdds = collectDetails
                ? (bets.Count == 0 ? 0d : bets.Average(bet => (double)bet.EffectiveDecimalOdds))
                : (betCount == 0 ? 0d : (double)(sumEffectiveOdds / betCount));
            double averageAiProbability = collectDetails
                ? (bets.Count == 0 ? 0d : bets.Average(bet => bet.AiProbability))
                : (betCount == 0 ? 0d : (double)(sumAiProbability / betCount));
            double averageMarketProbability = collectDetails
                ? (bets.Count == 0 ? 0d : bets.Average(bet => bet.MarketProbability))
                : (betCount == 0 ? 0d : (double)(sumMarketProbability / betCount));
            decimal averageStake = collectDetails
                ? (bets.Count == 0 ? 0m : bets.Average(bet => bet.Stake))
                : (betCount == 0 ? 0m : sumStake / betCount);
            double breakEvenStrikeRate = collectDetails
                ? CalculateBreakEvenStrikeRate(bets)
                : breakEvenWeightedReturn <= 0m
                    ? 0d
                    : (double)(totalStaked / breakEvenWeightedReturn);

            return new BettingSimulationResult
            {
                StartingBankroll = startingBankroll,
                EndingBankroll = bankroll,
                TotalStaked = totalStaked,
                BetCount = betCount,
                WinCount = wins,
                LongestWinStreak = longestWinStreak,
                LongestLosingStreak = longestLosingStreak,
                MaxDrawdown = maxDrawdown,
                MaxDrawdownPercent = maxDrawdownPercent,
                AverageEdge = averageEdge,
                AverageOdds = averageOdds,
                AverageEffectiveOdds = averageEffectiveOdds,
                AverageAiProbability = averageAiProbability,
                AverageMarketProbability = averageMarketProbability,
                AverageStake = averageStake,
                GrossWinnings = grossWinnings,
                GrossLosses = grossLosses,
                RacesConsidered = racesConsidered,
                RacesPassedRaceFilter = racesPassedRaceFilter,
                RacesSkippedLowSpread = racesSkippedLowSpread,
                RacesWithCandidate = racesWithCandidate,
                RacesWithStake = racesWithStake,
                UnpricedRunnerRows = unpricedRunnerRows,
                StoppedForBankroll = stoppedForBankroll,
                ExpectedProfit = expectedProfit,
                ExpectedWins = expectedWins,
                BreakEvenStrikeRate = breakEvenStrikeRate,
                RoiConfidenceLow = statistics.RoiLow,
                RoiConfidenceHigh = statistics.RoiHigh,
                ProfitConfidenceLow = statistics.ProfitLow,
                ProfitConfidenceHigh = statistics.ProfitHigh,
                ProbabilityOfProfit = statistics.ProbabilityOfProfit,
                StandardError = statistics.StandardError,
                TStatistic = statistics.TStatistic,
                BootstrapSamples = statistics.Samples,
                PriceSource = filter.PriceSource,
                BetSide = betSide,
                SnapshotKey = filter.SnapshotKey,
                SelectionSignature = $"{betCount}:{selectionHash:X16}",
                DistinctBetDays = betDays.Count,
                DistinctCourses = betCourses.Count,
                Bets = bets,
                EquityCurve = equity
            };
        }

        private static IEnumerable<SimulatorRace> GetRaces(BettingSimulationSnapshot snapshot)
        {
            if (snapshot.Races is { Count: > 0 })
            {
                return snapshot.Races;
            }

            return snapshot.Runners
                .GroupBy(row => row.RaceId)
                .Select(group =>
                {
                    var first = group.First();
                    return new SimulatorRace
                    {
                        RaceId = group.Key,
                        RaceDate = first.RaceDate,
                        RaceTitle = first.RaceTitle,
                        CourseName = first.CourseName,
                        RaceType = first.RaceType,
                        Class = first.Class,
                        AgeRestriction = first.AgeRestriction,
                        Surface = first.Surface,
                        Going = first.Going,
                        DistanceYards = first.DistanceYards,
                        DistanceText = first.DistanceText,
                        RunnerCount = first.RunnerCount,
                        Runners = group.ToList()
                    };
                });
        }

        internal static bool PassesRaceFilter(
            SimulatorRace race,
            int rowCount,
            SimulatorFilterRequest filter)
        {
            int runnerCount = race.RunnerCount > 0 ? race.RunnerCount : rowCount;
            if (filter.MinRunners.HasValue && runnerCount < filter.MinRunners.Value)
            {
                return false;
            }

            if (filter.MaxRunners.HasValue && runnerCount > filter.MaxRunners.Value)
            {
                return false;
            }

            if (!IsAny(filter.RaceType) &&
                !string.Equals(Normalise(race.RaceType), Normalise(filter.RaceType), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!IsAny(filter.Surface) &&
                !string.Equals(Normalise(race.Surface), Normalise(filter.Surface), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!IsAny(filter.Going) &&
                !string.Equals(Normalise(race.Going), Normalise(filter.Going), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!IsAny(filter.AgeRestriction) &&
                !string.Equals(
                    Normalise(race.AgeRestriction),
                    Normalise(filter.AgeRestriction),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (filter.ClassMin.HasValue &&
                (!race.Class.HasValue || race.Class.Value < filter.ClassMin.Value))
            {
                return false;
            }

            if (filter.ClassMax.HasValue &&
                (!race.Class.HasValue || race.Class.Value > filter.ClassMax.Value))
            {
                return false;
            }

            var selectedCourses = (filter.Courses ?? new List<string>())
                .Where(course => !IsAny(course))
                .ToList();
            if (selectedCourses.Count > 0 &&
                !selectedCourses.Any(course => string.Equals(
                    course.Trim(),
                    Normalise(race.CourseName),
                    StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(filter.CourseContains) &&
                (race.CourseName ?? string.Empty).IndexOf(
                    filter.CourseContains.Trim(),
                    StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            if (filter.MinDistanceYards.HasValue &&
                (!race.DistanceYards.HasValue ||
                 race.DistanceYards.Value < filter.MinDistanceYards.Value))
            {
                return false;
            }

            if (filter.MaxDistanceYards.HasValue &&
                (!race.DistanceYards.HasValue ||
                 race.DistanceYards.Value > filter.MaxDistanceYards.Value))
            {
                return false;
            }

            if (filter.FromDate.HasValue &&
                (!race.RaceDate.HasValue || race.RaceDate.Value.Date < filter.FromDate.Value.Date))
            {
                return false;
            }

            if (filter.ToDate.HasValue &&
                (!race.RaceDate.HasValue || race.RaceDate.Value.Date > filter.ToDate.Value.Date))
            {
                return false;
            }

            return true;
        }

        private static PortfolioLegSpec[]? BuildPortfolioLegs(SimulatorFilterRequest filter)
        {
            if (filter.PortfolioFilters is not { Count: > 0 })
            {
                return null;
            }

            var legs = new List<PortfolioLegSpec>();
            foreach (var leg in filter.PortfolioFilters)
            {
                if (leg is null)
                {
                    continue;
                }

                legs.Add(new PortfolioLegSpec
                {
                    Filter = leg,
                    MinEdge = leg.MinEdgePercent / 100m,
                    MaxEdge = leg.MaxEdgePercent.HasValue
                        ? leg.MaxEdgePercent.Value / 100m
                        : null,
                    MinAiProbability = Math.Clamp(
                        leg.MinAiProbabilityPercent / 100m,
                        0m,
                        1m),
                    MaxAiProbability = leg.MaxAiProbabilityPercent.HasValue
                        ? Math.Clamp(leg.MaxAiProbabilityPercent.Value / 100m, 0m, 1m)
                        : null,
                    MinOdds = leg.MinOdds,
                    MaxOdds = leg.MaxOdds,
                    MinProbabilitySpread = (double)leg.MinProbabilitySpread
                });
            }

            return legs.Count == 0 ? null : legs.ToArray();
        }

        private static bool PassesOuterDateFilter(
            SimulatorRace race,
            SimulatorFilterRequest filter)
        {
            if (filter.FromDate.HasValue &&
                (!race.RaceDate.HasValue || race.RaceDate.Value.Date < filter.FromDate.Value.Date))
            {
                return false;
            }

            if (filter.ToDate.HasValue &&
                (!race.RaceDate.HasValue || race.RaceDate.Value.Date > filter.ToDate.Value.Date))
            {
                return false;
            }

            return true;
        }

        private static SimulatorCandidate? BuildCandidate(
            SimulatorRunnerRow row,
            decimal commission,
            decimal slippage,
            decimal maxKelly,
            decimal kellyMultiplier,
            SimulatorPriceSource priceSource,
            SimulatorBetSide betSide,
            double uncertaintyShrinkScale = 0d,
            double uncertaintyZ = 0d)
        {
            var selectedBackOdds = ResolvePrice(row, priceSource, betSide);
            if (!selectedBackOdds.HasValue || selectedBackOdds.Value <= 1m)
            {
                return null;
            }

            decimal adjustedOdds;
            decimal effectiveOdds;
            double marketWinProbability;
            if (betSide == SimulatorBetSide.Back)
            {
                // Model a worse-than-quoted fill before commission. The selected
                // price shown on the bet is the executable price used here.
                adjustedOdds = BettingMath.ApplyPriceSlippage(
                    selectedBackOdds.Value,
                    slippage,
                    SimulatorBetSide.Back);
                if (adjustedOdds <= 1m)
                {
                    return null;
                }

                effectiveOdds = BettingMath.CalculateEffectiveDecimalOdds(adjustedOdds, commission);
                if (effectiveOdds <= 1m)
                {
                    return null;
                }

                marketWinProbability = BettingMath.CalculateMarketWinProbability(
                    effectiveOdds,
                    SimulatorBetSide.Back);
            }
            else
            {
                // Historical snapshots have no lay ladder, so derive the fair
                // lay price from the selected back price's implied win
                // probability (the inverse probability is the back price).
                var rawLayOdds = BettingMath.CalculateDerivedLayDecimalOdds(selectedBackOdds.Value);
                if (!rawLayOdds.HasValue || rawLayOdds.Value <= 1m)
                {
                    return null;
                }

                adjustedOdds = BettingMath.ApplyPriceSlippage(
                    rawLayOdds.Value,
                    slippage,
                    SimulatorBetSide.Lay);
                if (adjustedOdds <= 1m)
                {
                    return null;
                }

                effectiveOdds = BettingMath.CalculateEffectiveLayDecimalOdds(adjustedOdds, commission);
                if (effectiveOdds <= 1m)
                {
                    return null;
                }

                marketWinProbability = BettingMath.CalculateMarketWinProbability(
                    effectiveOdds,
                    SimulatorBetSide.Lay);
            }

            if (!double.IsFinite(marketWinProbability) || marketWinProbability <= 0d)
            {
                return null;
            }

            double rawProbability = Math.Clamp(row.Probability, 1e-9d, 1d - 1e-9d);

            // Uncertainty-aware decision probability. The defaults leave the
            // historical point-estimate path untouched. Shrinkage moves the
            // model win probability toward the decision-time no-vig prior
            // when ensemble members disagree; the z-term takes a lower
            // confidence bound for the bet's success probability (for a lay
            // that means a higher bound on the horse's win probability).
            double modelWinProbability = rawProbability;
            double memberStdDev = double.IsFinite(row.MemberProbabilityStdDev)
                ? Math.Max(0d, row.MemberProbabilityStdDev)
                : 0d;
            if (memberStdDev > 0d && uncertaintyShrinkScale > 0d)
            {
                double priorProbability = double.IsFinite(row.MarketProbability) &&
                                          row.MarketProbability > 1e-9d &&
                                          row.MarketProbability < 1d - 1e-9d
                    ? row.MarketProbability
                    : marketWinProbability;
                double relativeStdDev = memberStdDev / Math.Max(0.01d, rawProbability);
                double weight = Math.Clamp(
                    uncertaintyShrinkScale * relativeStdDev,
                    0d,
                    0.95d);
                modelWinProbability += weight * (priorProbability - modelWinProbability);
            }

            if (memberStdDev > 0d && uncertaintyZ > 0d)
            {
                if (betSide == SimulatorBetSide.Lay)
                {
                    modelWinProbability = Math.Min(1d, modelWinProbability + uncertaintyZ * memberStdDev);
                }
                else
                {
                    modelWinProbability = Math.Max(0d, modelWinProbability - uncertaintyZ * memberStdDev);
                }
            }

            double betSuccessProbability = betSide == SimulatorBetSide.Lay
                ? Math.Clamp(1d - modelWinProbability, 0d, 1d)
                : modelWinProbability;
            double differential = betSide == SimulatorBetSide.Lay
                ? marketWinProbability - modelWinProbability
                : modelWinProbability - marketWinProbability;

            return new SimulatorCandidate
            {
                Row = row,
                RawProbability = rawProbability,
                ModelWinProbability = modelWinProbability,
                Probability = betSuccessProbability,
                MarketProbability = marketWinProbability,
                Differential = differential,
                Edge = betSuccessProbability * (double)effectiveOdds - 1d,
                DecimalOdds = adjustedOdds,
                EffectiveDecimalOdds = effectiveOdds,
                KellyFraction = BettingMath.CalculateKellyFraction(
                    betSuccessProbability,
                    (double)effectiveOdds,
                    maxKelly,
                    kellyMultiplier)
            };
        }

        private static IEnumerable<SimulatorCandidate> OrderCandidates(
            IEnumerable<SimulatorCandidate> candidates,
            SimulatorSelectionStrategy strategy)
        {
            return strategy switch
            {
                SimulatorSelectionStrategy.HighestEdge => candidates
                    .OrderByDescending(candidate => candidate.Edge)
                    .ThenByDescending(candidate => candidate.ModelWinProbability),
                SimulatorSelectionStrategy.HighestKelly => candidates
                    .OrderByDescending(candidate => candidate.KellyFraction)
                    .ThenByDescending(candidate => candidate.Edge),
                SimulatorSelectionStrategy.ShortestPrice or SimulatorSelectionStrategy.MarketFavourite =>
                    candidates
                        .OrderBy(candidate => candidate.DecimalOdds)
                        .ThenByDescending(candidate => candidate.ModelWinProbability),
                SimulatorSelectionStrategy.ModelTopPick => candidates
                    .OrderByDescending(candidate => candidate.ModelWinProbability)
                    .ThenBy(candidate => candidate.DecimalOdds),
                _ => candidates
                    .OrderByDescending(candidate => candidate.Differential)
                    .ThenByDescending(candidate => candidate.ModelWinProbability)
            };
        }

        private static decimal? ResolvePrice(
            SimulatorRunnerRow row,
            SimulatorPriceSource priceSource,
            SimulatorBetSide betSide = SimulatorBetSide.Back)
        {
            static decimal? Valid(decimal? price) => price is > 1m ? price : null;

            switch (priceSource)
            {
                case SimulatorPriceSource.BetfairSp:
                    return Valid(row.BetfairSp) ?? Valid(row.DecimalOdds);
                case SimulatorPriceSource.LastTraded:
                    return Valid(row.BetfairLastTradedPrice) ?? Valid(row.DecimalOdds);
                case SimulatorPriceSource.BestAvailable:
                    var prices = new[]
                        {
                            Valid(row.DecimalOdds),
                            Valid(row.BetfairSp),
                            Valid(row.BetfairLastTradedPrice)
                        }
                        .Where(price => price.HasValue)
                        .Select(price => price!.Value)
                        .ToList();
                    if (prices.Count == 0)
                    {
                        return null;
                    }

                    // For a lay, a lower derived lay price is the better
                    // (less liability for the same backer stake) quote.
                    return betSide == SimulatorBetSide.Lay
                        ? prices.Min()
                        : prices.Max();
                default:
                    return Valid(row.DecimalOdds);
            }
        }

        private static decimal CalculateStake(
            decimal bankroll,
            SimulatorCandidate candidate,
            SimulatorFilterRequest filter,
            decimal maxKelly,
            decimal kellyMultiplier)
        {
            if (bankroll <= 0m)
            {
                return 0m;
            }

            decimal stake = filter.StakeMode switch
            {
                SimulatorStakeMode.Flat => Math.Max(0m, filter.FlatStake),
                SimulatorStakeMode.BankrollPercent =>
                    bankroll * Math.Clamp(filter.BankrollPercent, 0m, 100m) / 100m,
                _ => BettingMath.CalculateSequentialStake(
                    bankroll,
                    BettingMath.CalculateKellyFraction(
                        candidate.Probability,
                        (double)candidate.EffectiveDecimalOdds,
                        maxKelly,
                        kellyMultiplier))
            };

            if (stake <= 0m)
            {
                return 0m;
            }

            stake = Math.Min(stake, bankroll);
            stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
            return stake;
        }

        private static double CalculateClv(
            decimal decimalOdds,
            decimal? betfairSp,
            SimulatorBetSide betSide)
        {
            if (!betfairSp.HasValue || betfairSp.Value <= 1m || decimalOdds <= 1m)
            {
                return 0d;
            }

            // Back CLV is positive when the taken back price beats the
            // closing back price; lay CLV is positive when the taken lay
            // price is lower than the closing lay price.
            return betSide == SimulatorBetSide.Lay
                ? (double)((betfairSp.Value - decimalOdds) / betfairSp.Value)
                : (double)((decimalOdds / betfairSp.Value) - 1m);
        }

        private static double CalculateBreakEvenStrikeRate(IReadOnlyList<SimulatorBet> bets)
        {
            if (bets.Count == 0)
            {
                return 0d;
            }

            decimal weightedReturn = 0m;
            decimal staked = 0m;
            foreach (var bet in bets)
            {
                weightedReturn += bet.Stake * bet.EffectiveDecimalOdds;
                staked += bet.Stake;
            }

            return weightedReturn <= 0m ? 0d : (double)(staked / weightedReturn);
        }

        private static SimulatorStatistics CalculateStatistics(
            IReadOnlyList<SimulatorBet> bets,
            SimulatorFilterRequest filter)
        {
            if (bets.Count == 0)
            {
                return new SimulatorStatistics();
            }

            int samples = Math.Clamp(filter.BootstrapSamples, 0, 10_000);
            decimal totalStake = bets.Sum(bet => bet.Stake);
            decimal totalProfit = bets.Sum(bet => bet.Profit);
            decimal mean = totalProfit / bets.Count;

            double variance = 0d;
            foreach (var bet in bets)
            {
                double difference = (double)(bet.Profit - mean);
                variance += difference * difference;
            }

            variance = bets.Count > 1 ? variance / (bets.Count - 1) : 0d;
            double standardError = Math.Sqrt(variance / bets.Count);
            double tStatistic = standardError > 0d ? (double)mean / standardError : 0d;

            if (samples <= 0)
            {
                return new SimulatorStatistics
                {
                    Samples = 0,
                    RoiLow = totalStake <= 0m ? 0d : (double)(totalProfit / totalStake),
                    RoiHigh = totalStake <= 0m ? 0d : (double)(totalProfit / totalStake),
                    ProfitLow = totalProfit,
                    ProfitHigh = totalProfit,
                    ProbabilityOfProfit = totalProfit > 0m ? 1d : 0d,
                    StandardError = standardError,
                    TStatistic = tStatistic
                };
            }

            // Resample whole race meetings (race day + course) rather than
            // individual races or bets: results inside one meeting share
            // going, weather and market conditions, so treating races as
            // independent understates the confidence interval. Fall back to
            // race groups when the snapshot has no usable meeting keys.
            var raceGroups = bets
                .GroupBy(bet => bet.RaceId)
                .Select(group => new
                {
                    Stake = group.Sum(bet => bet.Stake),
                    Profit = group.Sum(bet => bet.Profit)
                })
                .ToArray();
            string MeetingKey(SimulatorBet bet)
            {
                if (bet.RaceDate.HasValue && !string.IsNullOrWhiteSpace(bet.CourseName))
                {
                    return $"{bet.RaceDate.Value:yyyy-MM-dd}|{bet.CourseName.Trim().ToUpperInvariant()}";
                }

                return $"race:{bet.RaceId}";
            }

            var meetingGroups = bets
                .GroupBy(MeetingKey)
                .Select(group => new
                {
                    Stake = group.Sum(bet => bet.Stake),
                    Profit = group.Sum(bet => bet.Profit)
                })
                .ToArray();
            var resampleGroups = meetingGroups.Length >= 2 ? meetingGroups : raceGroups;

            var random = new Random(filter.BootstrapSeed);
            var rois = new double[samples];
            var profits = new decimal[samples];
            int profitable = 0;
            for (int sample = 0; sample < samples; sample++)
            {
                decimal sampleStake = 0m;
                decimal sampleProfit = 0m;
                for (int i = 0; i < resampleGroups.Length; i++)
                {
                    var group = resampleGroups[random.Next(resampleGroups.Length)];
                    sampleStake += group.Stake;
                    sampleProfit += group.Profit;
                }

                profits[sample] = sampleProfit;
                rois[sample] = sampleStake <= 0m ? 0d : (double)(sampleProfit / sampleStake);
                if (sampleProfit > 0m)
                {
                    profitable++;
                }
            }

            Array.Sort(rois);
            Array.Sort(profits);

            return new SimulatorStatistics
            {
                Samples = samples,
                RoiLow = Percentile(rois, 0.025d),
                RoiHigh = Percentile(rois, 0.975d),
                ProfitLow = Percentile(profits, 0.025d),
                ProfitHigh = Percentile(profits, 0.975d),
                ProbabilityOfProfit = (double)profitable / samples,
                StandardError = standardError,
                TStatistic = tStatistic
            };
        }

        private static double Percentile(double[] sorted, double percentile)
        {
            if (sorted.Length == 0)
            {
                return 0d;
            }

            double position = Math.Clamp(percentile, 0d, 1d) * (sorted.Length - 1);
            int lower = (int)Math.Floor(position);
            int upper = (int)Math.Ceiling(position);
            if (lower == upper)
            {
                return sorted[lower];
            }

            double weight = position - lower;
            return sorted[lower] * (1d - weight) + sorted[upper] * weight;
        }

        private static decimal Percentile(decimal[] sorted, double percentile)
        {
            if (sorted.Length == 0)
            {
                return 0m;
            }

            double position = Math.Clamp(percentile, 0d, 1d) * (sorted.Length - 1);
            int lower = (int)Math.Floor(position);
            int upper = (int)Math.Ceiling(position);
            if (lower == upper)
            {
                return sorted[lower];
            }

            decimal weight = (decimal)(position - lower);
            return sorted[lower] * (1m - weight) + sorted[upper] * weight;
        }

        private static bool IsAny(string? value) =>
            string.IsNullOrWhiteSpace(value) ||
            string.Equals(value.Trim(), "Any", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value.Trim(), "All", StringComparison.OrdinalIgnoreCase);

        private static string Normalise(string? value) =>
            string.IsNullOrWhiteSpace(value) ? "Unknown" : value.Trim();

        private sealed class PortfolioLegSpec
        {
            public SimulatorFilterRequest Filter { get; init; } = null!;
            public decimal MinEdge { get; init; }
            public decimal? MaxEdge { get; init; }
            public decimal MinAiProbability { get; init; }
            public decimal? MaxAiProbability { get; init; }
            public decimal MinOdds { get; init; }
            public decimal? MaxOdds { get; init; }
            public double MinProbabilitySpread { get; init; }
        }

        private sealed class SimulatorCandidate
        {
            public SimulatorRunnerRow Row { get; init; } = null!;
            public double RawProbability { get; init; }
            /// <summary>Model win probability after uncertainty adjustments.</summary>
            public double ModelWinProbability { get; init; }
            /// <summary>
            /// Probability that the bet wins: model win probability for Back,
            /// one minus that probability for Lay. Used for edge, Kelly and
            /// expected wins.
            /// </summary>
            public double Probability { get; init; }
            /// <summary>Market-implied win probability after commission.</summary>
            public double MarketProbability { get; init; }
            public double Differential { get; init; }
            public double Edge { get; init; }
            public decimal DecimalOdds { get; init; }
            public decimal EffectiveDecimalOdds { get; init; }
            public decimal KellyFraction { get; init; }
        }

        private sealed class SimulatorStatistics
        {
            public int Samples { get; init; }
            public double RoiLow { get; init; }
            public double RoiHigh { get; init; }
            public decimal ProfitLow { get; init; }
            public decimal ProfitHigh { get; init; }
            public double ProbabilityOfProfit { get; init; }
            public double StandardError { get; init; }
            public double TStatistic { get; init; }
        }
    }
}
