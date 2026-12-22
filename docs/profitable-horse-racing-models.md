# How publicised profitable horse-racing models work — and what this repository applies

This note summarises the recurring ideas in published profitable (or claimed-profitable)
horse-racing models, maps them to this codebase, and records the changes made in this
pass. It is a research and engineering reference, not betting advice: published edges are
thin, market-dependent and easy to erase with commission, slippage, a small sample or a
leaky backtest.

## 1. The core published playbook

### 1.1 Conditional logit / multinomial choice (Bolton & Chapman, 1986)

Bolton and Chapman modelled the race as a single choice among runners:

```
P(i wins race r) = exp(score_i) / sum_j exp(score_j)
```

with one score per runner built from fundamental handicapping variables (recent form,
finishing position, beaten lengths, class/weight, jockey, distance/surface/track
preferences, etc.). Key points that still matter:

* The race is one observation with a softmax over the **whole field**, not independent
  binary win/loss classifiers. The probabilities must sum to one within each race.
* Variables should be **out-of-sample and leakage-free**; past performance is only known
  after the race and must enter a runner's history only for *later* races.
* The model was estimated on ranked/choice data and evaluated against public odds, not
  just on winner accuracy.

Reference: Bolton & Chapman (1986), *Searching for Positive Returns at the Track: A
Multinomial Logit Model for Handicapping Horse Races*, Management Science 32(8).
<https://pubsonline.informs.org/doi/10.1287/mnsc.32.8.1040>

### 1.2 Two-stage combination with the public odds (Benter, 1994)

Benter's Hong Kong system is the most widely cited profitable implementation. Its
central result is that a **fundamental model alone is conditionally biased** when it
disagrees with the market. After estimating a fundamental probability `f_i` on one sample,
fit a second logit on unseen races:

```
c_i = exp(alpha * log f_i + beta * log pi_i) / sum_j exp(alpha * log f_j + beta * log pi_j)
```

where `pi_i` is the public's implied probability. The public's probability provides
information the fundamental model cannot see (inside information, stable intentions,
workouts, market sentiment). When the raw model says a horse is better than the market,
the actual win rate typically lands **between** the model and the market; the combined
model removes this bias (Benter's Tables 3–7). He also recommends:

* **Out-of-sample fundamental estimates** for the second stage, otherwise the model's
  weight is overstated.
* **Pseudo-R²** (`1 - loglik(model) / loglik(uniform)`) and **ΔR²** over the public
  estimate as a heuristic for expected profitability.
* **Probability calibration tables** (predicted probability band vs actual win
  frequency), checked separately when model > public and model < public.
* A rich set of fundamental factors: current condition, recent form, beaten lengths,
  adjusted times, class/weight/going/track/distance preferences, jockey contribution,
  bad-luck/trip compensation, days since last run and number of past races.
* Handling unratable/debut runners by falling back to the public probability rather than
  inventing a confident number.
* Expected return `er = c * odds`; Kelly staking for bankroll growth; a large number of
  modest-edge opportunities rather than a handful of lottery tickets.

Paper: Benter (1994), *Computer Based Horse Race Handicapping and Wagering Systems: A
Report*. <https://www.gwern.net/docs/statistics/decision/1994-benter.pdf>  
Annotated reproduction with modern data:
<https://actamachina.com/posts/annotated-benter-paper>

### 1.3 Two-step models and machine-learning variants

Subsequent work extends the same pattern — estimate fundamentals, then combine with the
market on unseen data — using different first-stage learners. Lessmann et al. (2007)
replace the first-stage conditional logit with least-squares support vector regression
and report a 10.96% return over a small 156-race sample. One-/two-step conditional-logit
comparisons (2007) show the two-stage procedure can produce positive returns on their
samples, with the caveat that samples are small and results are sensitive to variable
selection and the betting rule.

References:
* <https://www.ubplj.org/index.php/jpm/article/view/427/459>
* <https://www.ubplj.org/index.php/jpm/article/view/419/450>

Modern competition and practitioner systems add:

* **Rich trip/pace/sectional context**: furlong splits, closing speed, pace shape, ground
  lost, wide trips, trouble in running, draw/rail position, field pace scenarios. The
  Kaggle Big Data Derby (NYRA/Trakus data) pushed this style of equine-performance
  feature engineering: <https://www.kaggle.com/competitions/big-data-derby-2022>
* **Diverse model families and stacking**: gradient-boosted trees (XGBoost/LightGBM) and
  neural networks, combined by a race-conditioned meta-model with the no-vig market
  probability as a feature/prior.
* **Selective betting filters** (odds bands, race type, field size, class, going) chosen
  on a tuning window and checked on a held-out confirmation window. Studies from smaller
  or less liquid markets (e.g. Polish flat racing, 2021) report positive ROI in specific
  odds/race-type subsets; these should be treated as hypotheses for confirmation, not
  universal edges.

### 1.4 Market microstructure: where a small edge can survive

* **Exchange odds are more informative than bookmaker odds**, especially in liquid
  markets; exchange prices aggregate informed and uninformed money with lower built-in
  margin. This is the market this repository targets (Betfair), so it must model
  **commission and executable prices**, not just paper SP.
* **Late money is smart money**: late odds moves and closing prices improve efficiency;
  the last pre-off observations are the most informed. Betting *after* the move has
  already happened removes the edge, so features must be aligned to the live decision
  time (this repo anchors history and live scoring at the same T-N point).
* **Favourite–longshot bias**: public odds systematically overbet longshots and underbet
  favourites in many markets. It creates calibration differences across odds bands; a
  global temperature alone can miss them. Calibration should therefore be inspected
  across market-probability buckets, not only globally.
* **Closing line value (CLV)** — beating the final price — is a leading indicator that a
  betting process has real edge even when short-run profit is noisy.

References:
* Gramm & McKinney (2009), *The effect of late money on betting market efficiency*:
  <https://ideas.repec.org/a/taf/apeclt/v16y2009i4p369-372.html>
* Late money in Australian thoroughbred markets:
  <https://economics.ecu.edu/wp-content/pv-uploads/sites/165/2019/07/ECU1202.pdf>
* Informational efficiency of UK Betfair markets:
  <https://arxiv.org/abs/2402.02623>
* Favourite–longshot bias overview:
  <https://www.karlwhelan.com/Teaching/BettingMarkets/10.EfficienciesandFavourite-LongshotBias.pdf>

### 1.5 Staking and risk

* Kelly staking maximises long-run log wealth **if** the win probability is known. In
  practice it is estimated, so full Kelly overbets and produces deep drawdowns.
  Fractional Kelly (commonly 0.25–0.5 of full Kelly) is the standard safeguard under
  parameter uncertainty (Baker & McHale 2013; Metel 2018).
* Edges are small relative to variance. Report confidence intervals and avoid tuning a
  betting filter on the same sample used to confirm it. Outcomes within one race meeting
  are correlated (going, weather, market conditions), so uncertainty should be assessed
  at meeting/day level where possible.

References:
* Baker & McHale (2013): <https://ideas.repec.org/a/inm/ordeca/v10y2013i3p189-199.html>
* Metel (2018), *Kelly Betting on Horse Races with Uncertainty in Probability
  Estimates*: <https://ideas.repec.org/a/inm/ordeca/v15y2018i1p47-52.html>

## 2. What this repository already does well

* **Race-softmax conditional logit** with a no-vig market log-probability offset, so the
  network learns residual edge over the market rather than re-learning the price.
* **Chronological train/dev/test split**, dev-only temperature/epoch selection, untouched
  test report, walk-forward options and a `MarketRejected` gate against the raw no-vig
  market baseline.
* **Leakage controls**: post-race fields excluded, rolling state committed after feature
  encoding, T-N market anchor aligned between training and live, explicit live-available
  feature checks, and separate historical/live capture paths.
* **Fundamental feature blocks** covering pace/run style, market movement, race context,
  price data, track geometry, sectionals, breeding, overseas form, pace scenarios,
  market-adjusted connection skill and in-progress trip/trouble features.
* **Market blend tooling** (`p_model^a * p_market^b`), context-conditioned blend
  benchmarks, out-of-fold MLP + LightGBM stacker benchmark, field-size calibration and
  outcome/top-k/market-baseline reporting.
* **Betting simulator** with commission, slippage, price sources (SP/BSP/last traded),
  multiple selections per race, bankroll limits, tune/confirm split, walk-forward
  stability, baselines and bootstrap ROI intervals.
* **CLV reporting** and exchange order-book/multi-bookmaker capture work in progress.

The main gaps relative to the published playbook were therefore not architectural; they
were **reporting/calibration and risk-control refinements**.

## 3. Changes applied in this pass

### 3.1 Benter explanatory-power metrics (pseudo-R² / market ΔR²)

`RaceMetrics.ComputeInformationMetrics` now computes:

* `PseudoR2 = 1 - sum(-log p_winner) / sum(log field_size)` against the uniform baseline;
* `MarketPseudoR2` for the no-vig market on exactly the same paired races;
* `DeltaR2 = PseudoR2 - MarketPseudoR2`.

The calibration report logs dev/test ΔR², and the out-of-fold stacker report carries
`PseudoR2` for each model/variant so the stacker-vs-market information gain is visible.
This is Benter's heuristic for whether the fundamental model adds anything at all over
the public odds.

### 3.2 Conditional-bias tables and favourite–longshot (market-band) calibration

`CalibrationEvaluator` now:

* emits Benter-style reliability tables (`DevReliability`, `TestReliability`) and
  conditional tables for runners where the model is above vs below the market
  (`DevModelAboveMarket`, `DevModelBelowMarket`, and test equivalents). If the model is
  overconfident when disagreeing with the public, these tables make it explicit;
* fits **market-probability-band Platt scaling** on dev (five no-vig market bands:
  <=3%, <=8%, <=15%, <=28%, >28%) and freezes the parameters for the test report.

For deployment, `TrainedModel.MarketProbabilityCalibration` stores those bands in the
artifact. `TrainedModelRuntime` applies them to single-model, ensemble and LightGBM paths
after field calibration and before base probability softening, then renormalises within
the race. Apply a report to an artifact with:

```powershell
dotnet run --project HorseRacingML -c Release -- --apply-market-calibration `
  --id <parameter-id> --report "$env:TEMP\calibration-<id>.json"
```

The existing `--apply-field-calibration` command is unchanged. Like all calibration, only
apply the bands when the test report confirms they help out of time.

### 3.3 Fractional Kelly staking

`BettingMath.CalculateKellyFraction` accepts a fraction multiplier. `BettingOptions`,
`SimulatorFilterRequest`, the live recommendation path, the simulator, and the
automated-bet scraper now support `KellyMultiplier` (default **0.25 = quarter Kelly**)
with the hard `MaxKellyFraction`/`MaxKellyPercent` bankroll cap still applied afterwards.
Set `KellyMultiplier` to `1` to recover full Kelly. The simulator page exposes the field
next to Max Kelly %.

### 3.4 Meeting-cluster bootstrap for ROI uncertainty

`BettingSimulationEngine` now resamples **race meetings** (race date + course) with
replacement when at least two meetings are present, falling back to race-level clusters
otherwise. Races on the same card/day share going, weather and market conditions, so
treating them as independent understates the confidence interval. The result fields and
seeded determinism are unchanged.

## 4. Recommended next steps (not automatically enabled)

1. **Benchmark the in-progress `TripAdjustedPerformance`, `MarketBook`,
   `BookmakerOddsPanel` and `IndependentRatings` blocks** on a chronological dev split
   with multiple seeds; only add them to `Training:FeatureBlocks` if held-out race log
   loss improves and live availability is satisfied. Trip/trouble and exchange
   microstructure are exactly the data modern publicised systems rely on.
2. **Run `--benchmark-calibration` on the active model** and check:
   * `DeltaR2` and race log loss vs the no-vig market on the paired test window;
   * whether market-band Platt scaling beats global/field calibration on dev and test;
   * whether the conditional bias tables show the raw model overconfident when above the
     market (the pattern Benter corrected with a two-stage blend).
   If market-band calibration helps, apply it with `--apply-market-calibration` and
   re-price the simulator snapshot.
3. **Evaluate the out-of-fold stacker** (`--benchmark-stacker`) as a deployable model if
   it beats the current ensemble on dev and test; the architecture already has MLP +
   LightGBM + market + context, matching the strongest publicised ML approaches.
4. **Validate the market blend and context blend** on a strictly later window before
   enabling `Training:UseMarketBlend` or persisting context-dependent weights; the
   current code deliberately leaves them report-only until confirmed.
5. **Use exchange prices and CLV in evaluation**: prefer Betfair SP / last traded with
   commission and slippage, monitor `--clv-report`, and keep using the tune/confirm
   split. A positive backtest with wide meeting-cluster intervals is still unproven.
6. **Keep risk controls**: quarter Kelly by default, per-race/day caps, no automated bet
   execution without the explicit opt-in, and retrain/recalibrate after feature-schema
   or data-source changes.

## 5. Additional work applied after auditing row 180

The production row-180 audit showed the model beat the mixed "fair market" baseline by
a very small margin but trailed the closing SP baseline, and that only ~55–68% of races
in the database have a complete Betfair T-N anchor book (another ~25–30% are partial and
many use opening-price fallback). The following evaluation/diagnostic changes were made
so this cannot hide in a blended average:

* `CalibrationEvaluator` now reports an industry SP baseline (`StartingPriceDev/Test`),
  paired model-vs-SP `ΔR²`, and per-`MarketPriceSource` breakdowns
  (`Anchor`, `Live`, `OpeningFallback`, `Unknown`) with model, no-vig market and SP race
  log loss on each subset. It logs the breakdown and warns that opening fallback is not
  the live decision price.
* `OofStackerBenchmark` now reports an SP baseline (`OofSp/DevSp/TestSp`) alongside
  MLP, LightGBM, market and stacker metrics, and skips races with no usable SP book
  instead of scoring them uniformly.
* `LightGbmRankingModel` now uses integer graded relevance labels derived from finishing
  position (`fieldSize - finishPos`, winner highest) for LambdaRank training instead of
  binary winner labels, giving more pairwise supervision per race. Rows without a valid
  finish position fall back to the binary winner label.
* Partial-anchor completion and market-source alignment: `MarketPriceBookSelector`
  completes partial T-N anchor books from opening-implied probabilities instead of
  falling back to opening odds for the whole race, and the raw live/historical
  `MarketPriceSourceCode` feature was removed from the model schema (binary
  `MarketPriceSourceAnchor`/`Opening` flags remain) to remove train/serve category skew.
* Closing-price distillation and diagnostics: `Training:ClosingPriceDistillWeight`
  (default 0.05) adds a training-only SP soft-target cross-entropy term to the RaceSoftmax
  logits, and `CalibrationEvaluator` reports `ClosingLineDiagnostics` (model-residual vs
  SP-move correlation and model top-pick SP-move/CLV-direction rate).
* Price-movement feature focus: the default `MarketMovement` block gained 14 new
  pre-decision movement features from opening-to-anchor / first-snapshot-to-decision
  prices, field-relative movement/rank, opening-to-current rank change, implied
  probability delta, and Betfair pre-off high/low range position, volatility and
  anchor-vs-mid position. `MarketBook` gained spread change, depth-imbalance change,
  steam velocity and projected-SP move features with neutral defaults.

Recommended immediate follow-ups from the audit:

1. Rebuild `HorseRacingML.sln` in **Release** and run
   `--benchmark-calibration --id 180` (or an active holdout row) so the new SP and
   market-source breakdowns are emitted; inspect the `Anchor`/`Live` rows specifically.
2. Import Betfair historical anchor data for dates where races currently fall back to
   opening prices, or evaluate restricting training to anchored races, before deciding
   whether feature-block gains are real against the live decision price.
3. Run `--benchmark-stacker` with the new SP baseline and compare the stacker to SP on
   the untouched test window before considering deployment.
