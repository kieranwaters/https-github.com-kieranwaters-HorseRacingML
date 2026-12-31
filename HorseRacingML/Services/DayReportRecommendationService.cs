using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HorseRacingML.Configuration;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Applies the betting-simulator filter combination to the live day report.
    /// Live rows only have a current back price rather than a settled Betfair
    /// SP, so the BetfairSp price source falls back to the current back price,
    /// matching the simulator's historical fallback behaviour.
    /// </summary>
    public static class DayReportRecommendationService
    {
        private static readonly string[] KnownGoings =
        {
            "Standard to Slow", "Standard", "Good to Firm", "Good to Soft", "Good to Yielding",
            "Soft to Heavy", "Yielding to Soft", "Yielding", "Firm", "Good", "Soft", "Heavy"
        };

        public const decimal DefaultStartingBankroll = 1000m;

        public static SimulatorFilterRequest CreateRequestedFilter(
            decimal? startingBankroll = null,
            BettingOptions? betting = null)
        {
            // Keep this aligned with the Day Report default filter shown in
            // the UI: Allweather, 800-1700y, max 16 runners, >=10% edge,
            // 1.01-9.99 odds, HighestEdge, Kelly (100% max, 1.0 multiplier).
            var filter = new SimulatorFilterRequest
            {
                StartingBankroll = startingBankroll.HasValue && startingBankroll.Value > 0m
                    ? startingBankroll.Value
                    : DefaultStartingBankroll,
                RaceType = "Any",
                Surface = "Allweather",
                Going = "Any",
                AgeRestriction = "Any",
                MinRunners = null,
                MaxRunners = 16,
                ClassMin = null,
                ClassMax = null,
                MinDistanceYards = 800,
                MaxDistanceYards = 1700,
                FromDate = null,
                ToDate = null,
                Courses = null,
                CourseContains = null,
                MinEdgePercent = 10m,
                MaxEdgePercent = null,
                MinOdds = 1.01m,
                MaxOdds = 9.99m,
                MinAiProbabilityPercent = 0m,
                MaxAiProbabilityPercent = null,
                MinProbabilitySpread = 0.01m,
                CommissionPercent = 2.00m,
                PriceSlippagePercent = 0m,
                PriceSource = SimulatorPriceSource.BetfairSp,
                // The Day Report evaluates both sides by default and recommends
                // whichever side (Back or Lay) has value.
                BetSide = SimulatorBetSide.Both,
                SelectionStrategy = SimulatorSelectionStrategy.HighestEdge,
                BetsPerRace = 1,
                StakeMode = SimulatorStakeMode.Kelly,
                MaxKellyPercent = 100m,
                KellyMultiplier = 1m,
                FlatStake = 1m,
                BankrollPercent = 1m,
                MaxStakePercent = 100m,
                MaxStakeAmount = null,
                MinStake = 0m,
                MaxDailyStakePercent = 100m,
                MaxDailyLossPercent = 100m,
                ConfirmPercent = 1m,
                BootstrapSamples = 1000,
                Page = 1,
                PageSize = 100
            };

            if (betting is not null)
            {
                filter.CommissionPercent = Math.Clamp(betting.CommissionRate, 0m, 1m) * 100m;
                var maxKellyFraction = betting.MaxKellyFraction ?? 1m;
                filter.MaxKellyPercent = Math.Clamp(maxKellyFraction, 0m, 1m) * 100m;
                filter.KellyMultiplier = Math.Clamp(betting.KellyMultiplier, 0m, 1m);
            }

            return filter;
        }

        /// <summary>
        /// Builds a combined union portfolio from the supplied filters. Nested
        /// portfolios are flattened into individual legs so the result can be
        /// replayed by both the simulator and the live Day Report.
        /// </summary>
        public static SimulatorFilterRequest CreateCombinedPortfolio(
            SimulatorFilterRequest? baseline,
            IEnumerable<SimulatorFilterRequest?>? filters,
            decimal? startingBankroll = null)
        {
            var combined = (baseline ?? new SimulatorFilterRequest()).Clone();
            var legs = new List<SimulatorFilterRequest>();

            void AddLeg(SimulatorFilterRequest? candidate)
            {
                if (candidate is null)
                {
                    return;
                }

                if (candidate.PortfolioFilters is { Count: > 0 })
                {
                    foreach (var nested in candidate.PortfolioFilters)
                    {
                        AddLeg(nested);
                    }
                    return;
                }

                var leg = candidate.Clone();
                leg.PortfolioFilters = new List<SimulatorFilterRequest>();
                legs.Add(leg);
            }

            if (filters is not null)
            {
                foreach (var filter in filters)
                {
                    AddLeg(filter);
                }
            }

            combined.PortfolioFilters = legs;
            combined.FromDate = null;
            combined.ToDate = null;
            combined.ConfirmPercent = 0m;
            combined.BootstrapSamples = 0;
            combined.Page = 1;
            if (startingBankroll.HasValue && startingBankroll.Value > 0m)
            {
                combined.StartingBankroll = startingBankroll.Value;
            }

            return combined;
        }

        public static void Apply(
            DayReportViewModel model,
            SimulatorFilterRequest? filter,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots = null)
        {
            if (model is null) throw new ArgumentNullException(nameof(model));
            filter ??= CreateRequestedFilter(model.Bankroll);

            model.RecommendationFilter = filter;
            model.Bankroll = filter.StartingBankroll;
            model.Recommendations.Clear();
            model.RecommendationRacesConsidered = 0;
            model.RecommendationRacesPassedFilter = 0;
            model.RecommendationRacesSkippedLowSpread = 0;
            model.RecommendationRacesWithCandidate = 0;
            model.RecommendationRacesWithBet = 0;

            var snapshots = bhaSnapshots ?? Array.Empty<RacecardSnapshot>();
            var evaluatedSides = ResolveEvaluatedSides(filter.BetSide);
            var commission = Math.Clamp(filter.CommissionPercent / 100m, 0m, 1m);
            var slippage = Math.Clamp(filter.PriceSlippagePercent / 100m, 0m, 0.90m);
            var minEdge = filter.MinEdgePercent / 100m;
            decimal? maxEdge = filter.MaxEdgePercent.HasValue ? filter.MaxEdgePercent.Value / 100m : null;
            var minAiProb = Math.Clamp(filter.MinAiProbabilityPercent / 100m, 0m, 1m);
            decimal? maxAiProb = filter.MaxAiProbabilityPercent.HasValue
                ? Math.Clamp(filter.MaxAiProbabilityPercent.Value / 100m, 0m, 1m)
                : null;
            var maxStakePercent = Math.Clamp(filter.MaxStakePercent, 0m, 100m) / 100m;
            var maxDailyStakePercent = Math.Clamp(filter.MaxDailyStakePercent, 0m, 100m) / 100m;
            var kellyMultiplier = Math.Clamp(filter.KellyMultiplier, 0m, 1m);
            var bankroll = Math.Max(0m, filter.StartingBankroll);
            var dayStaked = 0m;
            var portfolioLegs = filter.PortfolioFilters is { Count: > 0 }
                ? filter.PortfolioFilters.Where(leg => leg is not null).ToList()
                : null;

            foreach (var race in model.Races)
            {
                race.PassedRaceFilter = false;
                EnrichRaceMetadata(race, snapshots);
                var raceRunnerCandidates = new List<Candidate>();
                foreach (var runner in race.Runners)
                {
                    if (runner.AiProbability.HasValue && !IsValidProbability(runner.AiProbability.Value))
                    {
                        runner.AiProbability = null;
                        runner.AiDecimalOdds = null;
                    }

                    raceRunnerCandidates.AddRange(ComputeRunnerMetrics(
                        runner,
                        bankroll,
                        filter,
                        commission,
                        slippage,
                        filter.PriceSource,
                        kellyMultiplier,
                        evaluatedSides));
                }

                model.RecommendationRacesConsidered++;
                var probabilities = race.Runners
                    .Where(r => IsValidProbability(r.AiProbability))
                    .Select(r => r.AiProbability!.Value)
                    .ToList();
                var hasSpreadSample = probabilities.Count >= 2;
                var probabilitySpread = hasSpreadSample
                    ? probabilities.Max() - probabilities.Min()
                    : 0d;

                List<SimulatorFilterRequest>? eligibleLegs = null;
                if (portfolioLegs is null)
                {
                    if (!PassesRaceFilter(race, filter))
                    {
                        continue;
                    }

                    race.PassedRaceFilter = true;
                    model.RecommendationRacesPassedFilter++;
                    if (!hasSpreadSample ||
                        probabilitySpread < (double)filter.MinProbabilitySpread)
                    {
                        model.RecommendationRacesSkippedLowSpread++;
                        continue;
                    }
                }
                else
                {
                    if (!PassesOuterDateFilter(race, filter))
                    {
                        continue;
                    }

                    bool anyPassedRaceFilter = false;
                    foreach (var leg in portfolioLegs)
                    {
                        if (!PassesRaceFilter(race, race.Runners.Count, leg))
                        {
                            continue;
                        }

                        anyPassedRaceFilter = true;
                        if (!hasSpreadSample ||
                            probabilitySpread < (double)leg.MinProbabilitySpread)
                        {
                            continue;
                        }

                        eligibleLegs ??= new List<SimulatorFilterRequest>();
                        eligibleLegs.Add(leg);
                    }

                    if (!anyPassedRaceFilter)
                    {
                        continue;
                    }

                    race.PassedRaceFilter = true;
                    model.RecommendationRacesPassedFilter++;
                    if (eligibleLegs is null)
                    {
                        model.RecommendationRacesSkippedLowSpread++;
                        continue;
                    }
                }

                var candidates = new List<Candidate>();
                foreach (var candidate in raceRunnerCandidates)
                {
                    var probability = candidate.ModelWinProbability;
                    var edge = candidate.Edge;
                    var adjustedOdds = candidate.DecimalOdds;

                    bool eligible;
                    if (portfolioLegs is null)
                    {
                        eligible =
                            edge >= (double)minEdge &&
                            (!maxEdge.HasValue || edge <= (double)maxEdge.Value) &&
                            (decimal)probability >= minAiProb &&
                            (!maxAiProb.HasValue || (decimal)probability <= maxAiProb.Value) &&
                            adjustedOdds >= filter.MinOdds &&
                            (!filter.MaxOdds.HasValue || adjustedOdds <= filter.MaxOdds.Value);
                    }
                    else
                    {
                        eligible = false;
                        foreach (var leg in eligibleLegs!)
                        {
                            var legMinEdge = leg.MinEdgePercent / 100m;
                            var legMaxEdge = leg.MaxEdgePercent.HasValue
                                ? leg.MaxEdgePercent.Value / 100m
                                : (decimal?)null;
                            var legMinAiProb = Math.Clamp(leg.MinAiProbabilityPercent / 100m, 0m, 1m);
                            var legMaxAiProb = leg.MaxAiProbabilityPercent.HasValue
                                ? Math.Clamp(leg.MaxAiProbabilityPercent.Value / 100m, 0m, 1m)
                                : (decimal?)null;

                            if (edge < (double)legMinEdge)
                            {
                                continue;
                            }

                            if (legMaxEdge.HasValue && edge > (double)legMaxEdge.Value)
                            {
                                continue;
                            }

                            if ((decimal)probability < legMinAiProb)
                            {
                                continue;
                            }

                            if (legMaxAiProb.HasValue && (decimal)probability > legMaxAiProb.Value)
                            {
                                continue;
                            }

                            if (adjustedOdds < leg.MinOdds)
                            {
                                continue;
                            }

                            if (leg.MaxOdds.HasValue && adjustedOdds > leg.MaxOdds.Value)
                            {
                                continue;
                            }

                            eligible = true;
                            break;
                        }
                    }

                    if (eligible)
                    {
                        candidates.Add(candidate);
                    }
                }

                if (candidates.Count == 0)
                {
                    continue;
                }

                model.RecommendationRacesWithCandidate++;
                var betsToPlace = Math.Clamp(filter.BetsPerRace, 1, 10);
                var maxKelly = Math.Clamp(filter.MaxKellyPercent / 100m, 0m, 1m);
                var ordered = OrderCandidates(candidates, filter.SelectionStrategy, maxKelly, kellyMultiplier).Take(betsToPlace);
                var placedInRace = 0;
                var selectedRunners = new HashSet<RunnerDayReport>();
                foreach (var candidate in ordered)
                {
                    if (maxDailyStakePercent > 0m &&
                        dayStaked >= bankroll * maxDailyStakePercent)
                    {
                        break;
                    }

                    if (selectedRunners.Contains(candidate.Runner))
                    {
                        continue;
                    }

                    var stake = CalculateStake(bankroll, candidate, filter, kellyMultiplier);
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
                        stake = Math.Min(
                            stake,
                            Math.Max(0m, bankroll * maxDailyStakePercent - dayStaked));
                    }

                    stake = Math.Min(stake, bankroll);
                    stake = decimal.Round(stake, 2, MidpointRounding.ToZero);
                    if (stake <= 0m || stake < filter.MinStake)
                    {
                        continue;
                    }

                    dayStaked += stake;
                    placedInRace++;
                    selectedRunners.Add(candidate.Runner);
                    candidate.Runner.IsRecommended = true;
                    candidate.Runner.RecommendedStake = stake;
                    ApplyCandidateMetricsToRunner(candidate.Runner, candidate, commission);
                    var exchangeStake = decimal.Round(
                        BettingMath.CalculateExchangeStake(
                            stake,
                            candidate.DecimalOdds,
                            candidate.Side),
                        2,
                        MidpointRounding.ToZero);
                    candidate.Runner.RecommendedExchangeStake = exchangeStake;
                    model.Recommendations.Add(new DayReportRecommendation
                    {
                        MarketId = race.MarketId,
                        RaceTitle = race.RaceTitle,
                        VenueName = race.VenueName,
                        RaceDate = race.RaceDate,
                        OffTime = race.OffTime,
                        RaceDetails = race.RaceDetails,
                        RaceType = race.RaceType,
                        Class = race.Class,
                        DistanceYards = race.DistanceYards,
                        DistanceText = race.DistanceText,
                        SelectionId = candidate.Runner.SelectionId,
                        HorseName = candidate.Runner.HorseName,
                        BetSide = candidate.Side,
                        DecimalOdds = candidate.DecimalOdds,
                        EffectiveDecimalOdds = candidate.EffectiveDecimalOdds,
                        AiProbability = candidate.ModelWinProbability,
                        MarketProbability = candidate.MarketWinProbability,
                        Edge = candidate.Edge,
                        Differential = candidate.Differential,
                        Stake = stake,
                        ExchangeStake = exchangeStake
                    });
                }

                if (placedInRace > 0)
                {
                    model.RecommendationRacesWithBet++;
                }
            }

            model.Recommendations = model.Recommendations
                .OrderBy(r => r.RaceDate ?? DateTime.MaxValue)
                .ThenBy(r => r.OffTime ?? TimeSpan.MaxValue)
                .ThenByDescending(r => r.Differential)
                .ToList();
        }

        /// <summary>
        /// Matches a BHA racecard snapshot to a live race. Both the fixture
        /// date and race time must agree; a snapshot with no race time is not
        /// allowed to match every race at the course on that date.
        /// </summary>
        internal static RacecardSnapshot? FindBestBhaSnapshot(
            DateTime? raceDate,
            string? venueName,
            TimeSpan? offTime,
            IReadOnlyList<RacecardSnapshot>? snapshots)
        {
            if (!raceDate.HasValue ||
                string.IsNullOrWhiteSpace(venueName) ||
                !offTime.HasValue ||
                snapshots is null ||
                snapshots.Count == 0)
            {
                return null;
            }

            var raceDay = raceDate.Value.Date;
            var venueKey = NormalizeVenue(venueName);
            var targetOff = offTime.Value;
            return snapshots
                .Select(snapshot => new
                {
                    Snapshot = snapshot,
                    DifferenceMinutes = snapshot.RaceTime.HasValue
                        ? Math.Abs((snapshot.RaceTime.Value - targetOff).TotalMinutes)
                        : double.PositiveInfinity
                })
                .Where(item => item.Snapshot.FixtureDate.Date == raceDay &&
                    string.Equals(NormalizeVenue(item.Snapshot.CourseName), venueKey, StringComparison.OrdinalIgnoreCase) &&
                    item.DifferenceMinutes <= 1.0)
                .OrderBy(item => item.DifferenceMinutes)
                .ThenByDescending(item => item.Snapshot.CapturedUtc)
                .Select(item => item.Snapshot)
                .FirstOrDefault();
        }

        internal static void ApplySnapshotMetadata(RaceDayReport race, RacecardSnapshot bha)
        {
            race.RaceType = CanonicalRaceType(FeatureText.NormalizeRaceType(bha.RaceType))
                ?? CanonicalRaceType(FeatureText.DeriveRaceType(bha.RaceType, bha.RaceName, bha.Surface))
                ?? race.RaceType;
            if (bha.RaceClass.HasValue)
            {
                race.Class = bha.RaceClass;
            }
            if (!string.IsNullOrWhiteSpace(bha.AgeLimit))
            {
                race.AgeRestriction = bha.AgeLimit;
            }

            var surface = CanonicalSurface(bha.Surface);
            if (!string.IsNullOrWhiteSpace(surface))
            {
                race.Surface = surface;
            }
            var going = ExtractGoing(bha.GoingText);
            if (!string.IsNullOrWhiteSpace(going))
            {
                race.Going = going;
            }
            if (bha.DistanceYards is > 0)
            {
                race.DistanceYards = bha.DistanceYards;
            }
            if (!string.IsNullOrWhiteSpace(bha.DistanceText))
            {
                race.DistanceText = bha.DistanceText;
            }
        }

        internal static void ApplySnapshotMetadata(UpcomingRace upcoming, RacecardSnapshot bha)
        {
            var raceType = CanonicalRaceType(FeatureText.NormalizeRaceType(bha.RaceType))
                ?? CanonicalRaceType(FeatureText.DeriveRaceType(bha.RaceType, bha.RaceName, bha.Surface));
            if (!string.IsNullOrWhiteSpace(raceType))
            {
                upcoming.RaceType = raceType;
            }
            if (bha.RaceClass.HasValue)
            {
                upcoming.Class = bha.RaceClass;
            }
            if (!string.IsNullOrWhiteSpace(bha.AgeLimit))
            {
                upcoming.AgeRestriction = bha.AgeLimit;
            }

            var surface = CanonicalSurface(bha.Surface);
            if (!string.IsNullOrWhiteSpace(surface))
            {
                upcoming.Surface = surface;
            }
            var going = ExtractGoing(bha.GoingText);
            if (!string.IsNullOrWhiteSpace(going))
            {
                upcoming.Going = going;
            }
            if (bha.DistanceYards is > 0)
            {
                upcoming.DistanceYards = (short)Math.Min(bha.DistanceYards.Value, short.MaxValue);
            }
            if (!string.IsNullOrWhiteSpace(bha.DistanceText))
            {
                upcoming.DistanceText = bha.DistanceText;
            }
        }

        internal static void EnrichRaceMetadata(RaceDayReport race, IReadOnlyList<RacecardSnapshot> snapshots)
        {
            var parsed = BetfairMarketScraper.ParseRaceMetadata(race);
            var bha = FindBestBhaSnapshot(race.RaceDate, race.VenueName, race.OffTime, snapshots);
            if (bha != null)
            {
                ApplySnapshotMetadata(race, bha);
            }

            race.RaceType ??= CanonicalRaceType(ResolveRaceTypeFromText(race));
            race.Class ??= parsed.Class ?? FeatureText.TryParseRaceClass(race.RaceDetails) ??
                FeatureText.TryParseRaceClass(race.RaceTitle);
            race.AgeRestriction ??= parsed.AgeRestriction;
            race.Surface ??= CanonicalSurface(parsed.Surface);
            race.Going ??= parsed.Going;
            if (parsed.DistanceYards > 0)
            {
                race.DistanceYards ??= parsed.DistanceYards;
                race.DistanceText ??= parsed.DistanceText;
            }
        }

        private static string ResolveRaceTypeFromText(RaceDayReport race)
        {
            var combined = $"{race.RaceTitle} {race.RaceDetails}";
            var normalized = FeatureText.NormalizeRaceType(combined);
            if (!string.Equals(normalized, "unknown", StringComparison.Ordinal))
            {
                return normalized;
            }

            var lower = combined.ToLowerInvariant();
            if (lower.Contains("hcap") || lower.Contains("handicap") ||
                lower.Contains("stks") || lower.Contains("stakes") ||
                lower.Contains("nov") || lower.Contains("mdn") || lower.Contains("maiden") ||
                lower.Contains("claim") || lower.Contains("sell"))
            {
                return "flat";
            }

            return FeatureText.NormalizeRaceType(race.RaceType);
        }

        private static string? CanonicalRaceType(string? normalized)
        {
            return (normalized ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "flat" => "Flat",
                "hurdle" => "Hurdle",
                "chase" => "Chase",
                "nh flat" => "NH Flat",
                _ => null
            };
        }

        private static string? CanonicalSurface(string? value)
        {
            return FeatureText.NormalizeSurface(value) switch
            {
                "allweather" => "Allweather",
                "turf" => "Turf",
                "dirt" => "Dirt",
                _ => string.IsNullOrWhiteSpace(value) ? null : value.Trim()
            };
        }

        private static string? ExtractGoing(string? goingText)
        {
            if (string.IsNullOrWhiteSpace(goingText))
            {
                return null;
            }

            var upper = goingText.ToUpperInvariant();
            foreach (var going in KnownGoings)
            {
                if (upper.Contains(going.ToUpperInvariant(), StringComparison.Ordinal))
                {
                    return going;
                }
            }

            return null;
        }

        private static string NormalizeVenue(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return Regex.Replace(value, @"[^A-Za-z0-9]+", " ").Trim();
        }

        private static List<SimulatorBetSide> ResolveEvaluatedSides(SimulatorBetSide betSide)
        {
            if (betSide == SimulatorBetSide.Both)
            {
                return new List<SimulatorBetSide>
                {
                    SimulatorBetSide.Back,
                    SimulatorBetSide.Lay
                };
            }

            return new List<SimulatorBetSide>
            {
                betSide == SimulatorBetSide.Lay
                    ? SimulatorBetSide.Lay
                    : SimulatorBetSide.Back
            };
        }

        private static List<Candidate> ComputeRunnerMetrics(
            RunnerDayReport runner,
            decimal bankroll,
            SimulatorFilterRequest filter,
            decimal commission,
            decimal slippage,
            SimulatorPriceSource priceSource,
            decimal kellyMultiplier,
            IReadOnlyList<SimulatorBetSide> evaluatedSides)
        {
            runner.IsRecommended = false;
            runner.RecommendedStake = null;
            ClearDerivedMetrics(runner);

            var candidates = new List<Candidate>(evaluatedSides.Count);
            Candidate? displayCandidate = null;
            foreach (var side in evaluatedSides)
            {
                var candidate = BuildSideCandidate(
                    runner,
                    side,
                    bankroll,
                    filter,
                    commission,
                    slippage,
                    priceSource,
                    kellyMultiplier);
                if (candidate is null)
                {
                    continue;
                }

                if (side == SimulatorBetSide.Lay)
                {
                    // Keep the lay price visible in Both mode even when the
                    // displayed metrics come from the Back evaluation.
                    runner.LayDecimalOddsUsed = candidate.DecimalOdds;
                }

                candidates.Add(candidate);
                if (displayCandidate is null || candidate.Edge > displayCandidate.Edge)
                {
                    displayCandidate = candidate;
                }
            }

            if (displayCandidate is not null)
            {
                ApplyCandidateMetricsToRunner(runner, displayCandidate, commission);
            }

            return candidates;
        }

        private static Candidate? BuildSideCandidate(
            RunnerDayReport runner,
            SimulatorBetSide side,
            decimal bankroll,
            SimulatorFilterRequest filter,
            decimal commission,
            decimal slippage,
            SimulatorPriceSource priceSource,
            decimal kellyMultiplier)
        {
            if (!IsValidProbability(runner.AiProbability))
            {
                return null;
            }

            var price = ResolvePrice(runner, priceSource);
            if (!price.HasValue || price.Value <= 1m)
            {
                return null;
            }

            decimal selectedOdds;
            decimal effective;
            if (side == SimulatorBetSide.Lay)
            {
                var adjustedLayOdds = ResolveAdjustedLayOdds(runner, price.Value, slippage);
                if (!adjustedLayOdds.HasValue || adjustedLayOdds.Value <= 1m)
                {
                    return null;
                }

                selectedOdds = adjustedLayOdds.Value;
                effective = BettingMath.CalculateEffectiveLayDecimalOdds(selectedOdds, commission);
                if (effective <= 1m)
                {
                    return null;
                }
            }
            else
            {
                selectedOdds = BettingMath.ApplyPriceSlippage(
                    price.Value,
                    slippage,
                    SimulatorBetSide.Back);
                if (selectedOdds <= 1m)
                {
                    return null;
                }

                effective = BettingMath.CalculateEffectiveDecimalOdds(selectedOdds, commission);
                if (effective <= 1m)
                {
                    return null;
                }
            }

            var probability = runner.AiProbability!.Value;
            var betWinProbability = side == SimulatorBetSide.Lay
                ? 1d - probability
                : probability;
            var marketWinProbability = BettingMath.CalculateMarketWinProbability(
                effective,
                side);
            var differential = side == SimulatorBetSide.Lay
                ? marketWinProbability - probability
                : probability - marketWinProbability;
            var edge = betWinProbability * (double)effective - 1d;
            var maxKelly = Math.Clamp(filter.MaxKellyPercent / 100m, 0m, 1m);
            var kelly = BettingMath.CalculateKellyFraction(
                betWinProbability,
                (double)effective,
                maxKelly,
                kellyMultiplier);
            decimal? suggestedStake = null;
            decimal? suggestedExchangeStake = null;
            if (kelly > 0m && bankroll > 0m)
            {
                var suggested = BettingMath.CalculateSequentialStake(bankroll, kelly);
                var maxStakePercent = Math.Clamp(filter.MaxStakePercent, 0m, 100m) / 100m;
                if (maxStakePercent > 0m)
                {
                    suggested = Math.Min(suggested, bankroll * maxStakePercent);
                }
                if (filter.MaxStakeAmount.HasValue)
                {
                    suggested = Math.Min(suggested, Math.Max(0m, filter.MaxStakeAmount.Value));
                }
                if (suggested > 0m && suggested >= filter.MinStake)
                {
                    suggestedStake = suggested;
                    suggestedExchangeStake = decimal.Round(
                        BettingMath.CalculateExchangeStake(
                            suggested,
                            selectedOdds,
                            side),
                        2,
                        MidpointRounding.ToZero);
                }
            }

            return new Candidate
            {
                Runner = runner,
                Side = side,
                ModelWinProbability = probability,
                BetWinProbability = betWinProbability,
                MarketWinProbability = marketWinProbability,
                Differential = differential,
                Edge = edge,
                DecimalOdds = selectedOdds,
                EffectiveDecimalOdds = effective,
                CommissionRate = commission,
                KellyFraction = kelly,
                SuggestedStake = suggestedStake,
                SuggestedExchangeStake = suggestedExchangeStake
            };
        }

        private static void ApplyCandidateMetricsToRunner(
            RunnerDayReport runner,
            Candidate candidate,
            decimal commission)
        {
            runner.BetSide = candidate.Side;
            runner.EffectiveMarketDecimalOdds = candidate.EffectiveDecimalOdds;
            runner.CommissionRate = commission;
            runner.MarketProbability = candidate.MarketWinProbability;
            runner.Differential = candidate.Differential;
            runner.Edge = candidate.Edge;
            runner.KellyFraction = candidate.KellyFraction;
            runner.SuggestedStake = candidate.SuggestedStake;
            runner.SuggestedExchangeStake = candidate.SuggestedExchangeStake;
            if (candidate.Side == SimulatorBetSide.Lay)
            {
                runner.LayDecimalOddsUsed = candidate.DecimalOdds;
            }
            else if (runner.MarketDecimalOdds is null or <= 1m)
            {
                runner.MarketDecimalOdds = candidate.DecimalOdds;
            }
        }

        private static void ClearDerivedMetrics(RunnerDayReport runner)
        {
            runner.BetSide = SimulatorBetSide.Back;
            runner.LayDecimalOddsUsed = null;
            runner.EffectiveMarketDecimalOdds = null;
            runner.CommissionRate = null;
            runner.MarketProbability = null;
            runner.Differential = null;
            runner.Edge = null;
            runner.KellyFraction = null;
            runner.SuggestedStake = null;
            runner.SuggestedExchangeStake = null;
            runner.RecommendedExchangeStake = null;
        }

        private static decimal? ResolveAdjustedLayOdds(
            RunnerDayReport runner,
            decimal backPrice,
            decimal slippage)
        {
            var rawLayOdds = runner.LayDecimalOdds is > 1m
                ? runner.LayDecimalOdds.Value
                : BettingMath.CalculateDerivedLayDecimalOdds(backPrice);
            if (!rawLayOdds.HasValue || rawLayOdds.Value <= 1m)
            {
                return null;
            }

            return BettingMath.ApplyPriceSlippage(
                rawLayOdds.Value,
                slippage,
                SimulatorBetSide.Lay);
        }

        private static bool IsValidProbability(double? probability) =>
            probability.HasValue &&
            double.IsFinite(probability.Value) &&
            probability.Value > 0d &&
            probability.Value <= 1d;

        private static decimal? ResolvePrice(RunnerDayReport runner, SimulatorPriceSource priceSource)
        {
            // The live scraper only captures the current Betfair back price.
            // It acts as the documented pre-off proxy for SP/last-traded/best
            // available, while an official starting price is genuinely
            // unavailable live.
            if (priceSource == SimulatorPriceSource.StartingPrice)
            {
                return null;
            }

            return runner.MarketDecimalOdds is > 1m ? runner.MarketDecimalOdds : null;
        }

        internal static bool PassesRaceFilter(RaceDayReport race, SimulatorFilterRequest filter)
            => PassesRaceFilter(race, race.Runners?.Count ?? 0, filter);

        /// <summary>
        /// Race-level pre-filter used before AI scoring. Portfolio filters pass
        /// when the outer date window matches and any leg's race conditions
        /// match; value thresholds are applied later once probabilities exist.
        /// </summary>
        internal static bool PassesPreFilter(
            RaceDayReport race,
            int runnerCount,
            SimulatorFilterRequest filter)
        {
            if (filter.PortfolioFilters is { Count: > 0 })
            {
                if (!PassesOuterDateFilter(race, filter))
                {
                    return false;
                }

                foreach (var leg in filter.PortfolioFilters)
                {
                    if (leg is not null && PassesRaceFilter(race, runnerCount, leg))
                    {
                        return true;
                    }
                }

                return false;
            }

            return PassesRaceFilter(race, runnerCount, filter);
        }

        internal static bool PassesOuterDateFilter(RaceDayReport race, SimulatorFilterRequest filter)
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

        internal static bool PassesRaceFilter(RaceDayReport race, int runnerCount, SimulatorFilterRequest filter)
        {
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
                    Normalise(race.VenueName),
                    StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(filter.CourseContains) &&
                (race.VenueName ?? string.Empty).IndexOf(
                    filter.CourseContains.Trim(),
                    StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            if (filter.MinDistanceYards.HasValue &&
                (!race.DistanceYards.HasValue || race.DistanceYards.Value < filter.MinDistanceYards.Value))
            {
                return false;
            }

            if (filter.MaxDistanceYards.HasValue &&
                (!race.DistanceYards.HasValue || race.DistanceYards.Value > filter.MaxDistanceYards.Value))
            {
                return false;
            }

            return PassesOuterDateFilter(race, filter);
        }

        private static IEnumerable<Candidate> OrderCandidates(
            IEnumerable<Candidate> candidates,
            SimulatorSelectionStrategy strategy,
            decimal maxKelly,
            decimal kellyMultiplier)
        {
            return strategy switch
            {
                SimulatorSelectionStrategy.HighestEdge => candidates
                    .OrderByDescending(c => c.Edge)
                    .ThenByDescending(c => c.ModelWinProbability),
                SimulatorSelectionStrategy.HighestKelly => candidates
                    .OrderByDescending(c => BettingMath.CalculateKellyFraction(
                        c.BetWinProbability,
                        (double)c.EffectiveDecimalOdds,
                        maxKelly,
                        kellyMultiplier))
                    .ThenByDescending(c => c.Edge),
                SimulatorSelectionStrategy.ShortestPrice or SimulatorSelectionStrategy.MarketFavourite =>
                    candidates
                        .OrderBy(c => c.DecimalOdds)
                        .ThenByDescending(c => c.ModelWinProbability),
                SimulatorSelectionStrategy.ModelTopPick => candidates
                    .OrderByDescending(c => c.ModelWinProbability)
                    .ThenBy(c => c.DecimalOdds),
                _ => candidates
                    .OrderByDescending(c => c.Differential)
                    .ThenByDescending(c => c.ModelWinProbability)
            };
        }

        private static decimal CalculateStake(
            decimal bankroll,
            Candidate candidate,
            SimulatorFilterRequest filter,
            decimal kellyMultiplier)
        {
            if (bankroll <= 0m)
            {
                return 0m;
            }

            var stake = filter.StakeMode switch
            {
                SimulatorStakeMode.Flat => Math.Max(0m, filter.FlatStake),
                SimulatorStakeMode.BankrollPercent =>
                    bankroll * Math.Clamp(filter.BankrollPercent, 0m, 100m) / 100m,
                _ => BettingMath.CalculateSequentialStake(
                    bankroll,
                    BettingMath.CalculateKellyFraction(
                        candidate.BetWinProbability,
                        (double)candidate.EffectiveDecimalOdds,
                        Math.Clamp(filter.MaxKellyPercent / 100m, 0m, 1m),
                        kellyMultiplier))
            };
            return stake <= 0m ? 0m : Math.Min(stake, bankroll);
        }

        private static bool IsAny(string? value) =>
            string.IsNullOrWhiteSpace(value) ||
            string.Equals(value.Trim(), "Any", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value.Trim(), "All", StringComparison.OrdinalIgnoreCase);

        private static string Normalise(string? value) =>
            string.IsNullOrWhiteSpace(value) ? "Unknown" : value.Trim();

        private sealed class Candidate
        {
            public RunnerDayReport Runner { get; init; } = null!;
            public SimulatorBetSide Side { get; init; } = SimulatorBetSide.Back;
            public double ModelWinProbability { get; init; }
            public double BetWinProbability { get; init; }
            public double MarketWinProbability { get; init; }
            public double Differential { get; init; }
            public double Edge { get; init; }
            public decimal DecimalOdds { get; init; }
            public decimal EffectiveDecimalOdds { get; init; }
            public decimal CommissionRate { get; init; }
            public decimal KellyFraction { get; init; }
            public decimal? SuggestedStake { get; init; }
            public decimal? SuggestedExchangeStake { get; init; }
        }
    }
}
