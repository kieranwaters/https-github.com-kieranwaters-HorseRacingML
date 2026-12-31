# HorseRacingML

ASP.NET Core (net8.0) app that scrapes horse racing results and live Betfair markets,
stores them in SQL Server, and trains/predicts with ML.NET and TensorFlow.

## Database: where it lives now

The database is a normal local SQL Server database. Nothing about the app requires a
remote or permanent server, and no `.mdf`/`.bak` file was ever checked into the repo.

Two things were missing after cloning:

1. a SQL Server instance on the machine, and
2. the schema itself, which used to be created by hand outside source control.

Both are now handled inside the repo:

| File | Purpose |
| --- | --- |
| `HorseRacingML/Data/Schema.sql` | Full schema, reconstructed from every query in `Data/` and `MachineLearning/`. Idempotent: only creates missing tables/indexes, never drops data. |
| `HorseRacingML/Data/DatabaseBootstrapper.cs` | Runs on startup: creates the database from the connection string if it is missing, then applies the embedded schema. |
| `HorseRacingML/Program.cs` | Calls the bootstrapper before registering `RacingRepository`. |

So a fresh clone + a SQL Server instance = a working, self-populating database.
Historical rows are not in git; the app scrapes them back in (see below).

### 1. Install the runtime and a SQL Server instance

```powershell
winget install --id Microsoft.DotNet.SDK.8 --exact
```

Then pick one SQL Server flavour:

* **SQL Server Express** (installed on this machine; a background service, also supports
  SQL authentication):

  ```powershell
  winget install --id Microsoft.SQLServer.2022.Express --exact
  ```

  `winget` installs a default `SQLEXPRESS` instance, and `appsettings*.json` already
  points at `Data Source=.\SQLEXPRESS`. In SSMS, connect to `.\SQLEXPRESS` with Windows
  Authentication.
* **SQL Server Express LocalDB** (lightest, no service, database file lives under your
  user profile): install `SqlLocalDB.msi` from
  <https://learn.microsoft.com/sql/database-engine/configure-windows/sql-server-express-localdb>,
  then change `Data Source` in both `appsettings*.json` files to
  `Data Source=(localdb)\MSSQLLocalDB`.
* **Docker** (good for macOS/Linux or for keeping SQL Server out of Windows):

  ```powershell
  docker run -d --name horseracing-sql -p 1433:1433 `
    -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD="YourStrong!Passw0rd" `
    -v horseracing-data:/var/opt/mssql `
    mcr.microsoft.com/mssql/server:2022-latest
  ```

  and use a connection string such as:

  ```json
  "HorseRacingDb": "Server=localhost,1433;Database=HorseRacingML;User Id=sa;Password=YourStrong!Passw0rd;TrustServerCertificate=True;"
  ```

### 2. Run

```powershell
dotnet run --project HorseRacingML
```

On first start the app creates the `HorseRacingML` database, applies `Data/Schema.sql`,
and then behaves exactly as before. With Express the database lives in
`C:\Program Files\Microsoft SQL Server\MSSQL16.SQLEXPRESS\MSSQL\DATA`; with LocalDB the
files end up in `%LOCALAPPDATA%\Microsoft\Microsoft SQL Server Local DB\Instances\MSSQLLocalDB`
(`*.mdf`/`*.ldf` are already ignored by `.gitignore`, so they will not be committed).

If you ever need to re-apply the schema by hand:

```powershell
sqlcmd -S ".\SQLEXPRESS" -d HorseRacingML -i HorseRacingML\Data\Schema.sql
```

Troubleshooting:

* `A certificate chain was issued by an authority that is not trusted` — add
  `Encrypt=False` to the connection string (LocalDB uses a self-signed certificate).
* `CREATE DATABASE permission denied` — create an empty `HorseRacingML` database in
  SSMS/Azure Data Studio and run `Data/Schema.sql` against it once; the app can then
  use it without elevated permissions.
* `The term 'sqllocaldb' is not recognized` — LocalDB is not installed yet; use one of
  the install options above.

### Run from Visual Studio Code

The repo ships with a `.vscode` folder, so no extra setup is needed:

1. Install the recommended extensions when VS Code prompts you (or install the
   **C# Dev Kit** extension).
2. Open the repository folder and press <kbd>F5</kbd>.
3. Pick **Launch HorseRacingML (http)** (default) or **Launch HorseRacingML (https)**.

The launch configuration builds `HorseRacingML.sln` first, runs the app with
`ASPNETCORE_ENVIRONMENT=Development`, and opens `http://localhost:5051` in your browser.
The same settings are available through **Run and Debug** or **Terminal → Run Task**
(`build`, `build-app`, `run`, `test`, `test-all`). The **Backfill run styles** launch
configuration runs the `--backfill-run-styles` command described below.

If `F5` reports **“Configured debug type 'coreclr' is not supported”**, the C# extension
is not installed or is disabled. Install `ms-dotnettools.csharp`, reload the VS Code
window, and press `F5` again. Without the debugger, **Terminal → Run Task → run** starts
the app all the same.

### 3. Provide Betfair credentials

No credentials are stored in `appsettings*.json` any more. Provide them with user
secrets (they live outside the repo, under your user profile):

```powershell
dotnet user-secrets set "Betfair:Username" "you@example.com" --project HorseRacingML
dotnet user-secrets set "Betfair:Password" "your-password" --project HorseRacingML
```

`BetfairNavigationService` reads `Betfair:Username` / `Betfair:Password` and fails with a
clear message if either is missing. For non-development environments use the
`Betfair__Username` and `Betfair__Password` environment variables instead.

### 4. Refill the historical data

The old data lived only in the lost database. To rebuild it, start the app and hit
`/Home/ScrapeRaceResults` (`HomeController.ScrapeRaceResults`), which walks backwards
from today and inserts courses, races, runners and results. That action needs Chrome and
network access because it uses Selenium.

### Using a different database engine

SQL Server (LocalDB, Express, Developer, Docker, Azure SQL) can be swapped freely by
changing the `HorseRacingDb` connection string; the schema script is standard T-SQL.
SQLite/PostgreSQL are **not** drop-in replacements: the repository and trainer use
T-SQL specifics such as `IDENTITY`/`SCOPE_IDENTITY()`, `DATE`/`TIME(0)`, `sys.indexes`,
`INFORMATION_SCHEMA` plus `SqlBulkCopy`, so switching engines means rewriting
`RacingRepository` and the dataset queries in `HyperparameterTrainer`.

## Notes

* `Program.cs` only wires the web host and database bootstrapper. Each one-off
  command-line flag is a class under `HorseRacingML/Cli/Commands` discovered by
  `CliCommandDispatcher`; shared command context and argument parsing live in
  `Cli/`. Training orchestration lives in `TrainingOrchestrationService` (shared
  by the controller, job handlers and `--train-ensemble` CLI), and live weather,
  pedigree lookup and race-softmax calibration are separate collaborators of
  `HyperparameterTrainer`.
* The old Betfair username/password are still present in the git history of this
  repository. Removing them from the working tree does not remove them from past
  commits, so rotate the Betfair password and, if the repo is public, consider purging
  the history (`git filter-repo`/BFG) and force-pushing.
* The TensorFlow package is the Windows GPU build (`TensorFlow.Redist-Windows-GPU`).
  TensorFlow 2.10 needs a compatible CUDA/cuDNN install.
* The old live ML.NET/LightGBM winner-prediction path was removed: it was unused by
  the live betting path and used post-race/SP fields as features. A new
  `--benchmark-lightgbm` LambdaRank comparison uses only pre-off features and is
  benchmark-only; it does not persist or activate an artifact.

## Model and validation changes

The training and betting path was corrected to remove result leakage and to make the
live pipeline match the backtest:

* Post-race fields (beaten distance, winning time/speed) are excluded from the model
  features. Live rows take trainer, age, weight and official rating from the horse's
  most recent result; the exact race-card weight/rating is not collected pre-race.
* `ProcessRace` builds features from the state as it existed before the race, then
  updates the rolling state afterwards. A regression test asserts that a race result
  cannot appear in its own features.
* `TrainAI` uses a chronological train/dev/test split. Dev is used for early stopping,
  temperature calibration and model selection; test is reported once and never used for
  selection. The persisted model is trained on train+dev with the dev-selected epoch
  count and the dev temperature. Dev and test reports include race-level log loss and
  top-1/top-3 accuracy alongside runner-level log loss/Brier. Model selection is gated
  against the raw no-vig market: a model whose dev race log loss does not beat that
  baseline is recorded as `MarketRejected` and is not eligible for activation.
* Training and evaluation use races from `Training:MinimumRaceDate` (default
  `2017-01-01`, matching `appsettings.json`). `Training:RequirePreOffPrice` defaults to
  `true` and `Training:KeepUnpricedRunners` to `false`, so the shipped configuration
  trains on the priced market era and drops runners without a pre-off price. Setting
  `RequirePreOffPrice = false` includes pre-market-era races; setting
  `KeepUnpricedRunners = true` keeps unpriced runners with `MarketProbMissing = 1`,
  zero market features and a zero market offset so their form/pace/draw information
  still contributes and the race-softmax group matches the real field. The full history
  is still replayed to build the rolling feature state, so `minimumRaceDate` must stay
  `null` when loading the dataset.
* `Custom` uses walk-forward folds by default. Set **Validate only from** on the
  page to run a single split instead: each row is trained on every race before that
  date and validated once on races from that date onward (for example `2024-11-21`
  for the last two years), without running the earlier folds. `TestAI` uses the same field-normalisation,
  near-uniform abstention, commission and one-bet-per-race rule as live betting.
* Old weight files containing leaky or non-normalised category features are rejected;
  retrain instead of reusing them.
* Live betting skips races within five minutes of the off, US races, markets with a
  placed-bet record, partial/degenerate predictions and near-uniform probability
  vectors. `PlacedBet` provides idempotency and an audit record.
* `Training:FeatureBlocks`, `TrainingOptions` and `BettingOptions` defaults are
  pinned to `appsettings.json` by a unit test. `all` includes every block
  (including `MarketMovementDetail`) and unknown block names are rejected instead
  of silently disabling features.
* Relevant configuration:

  ```json
  "Betting": {
    "Bankroll": 100.0,
    "MaxKellyFraction": 0.10,
    "KellyMultiplier": 0.25,
    "CommissionRate": 0.02,
    "AllowAutomatedBetExecution": false,
    "EnableSnapshotScheduler": false
  },
  "Training": {
    "ValidationFraction": 0.10,
    "DevFraction": 0.10,
    "TestFraction": 0.10,
    "MinimumRaceDate": "2017-01-01",
    "RequirePreOffPrice": true,
    "KeepUnpricedRunners": false,
    "Objective": "RaceSoftmax",
    "AuxiliaryWinLossWeight": 0.1,
    "AuxiliaryFinishLossWeight": 0.1,
    "AuxiliaryPlaceLossWeight": 0.1,
    "PairwiseLossWeight": 0,
    "SmoothMaxLossWeight": 0.005,
    "ClosingPriceDistillWeight": 0.05,
    "CompletePartialAnchorBook": true,
    "FeatureBlocks": "Pace,MarketMovement,RaceContext,PriceData,TrackGeometry,Sectionals,Breeding,OverseasForm,PaceScenario,TroubleInRunning,MarketAdjustedConnections,CollateralForm,CourseGoingResponse",
    "UseMarketOffset": true,
    "MarketAnchorMinutes": 5,
    "UseFullDayMarketMovement": false,
    "AllowFullDayMarketMovementAblation": false,
    "RecencyHalfLifeDays": 0,
    "RaceBatchSize": 128,
    "Seed": 42,
    "SeedCount": 4,
    "EnsembleSize": 3,
    "EnsembleCombination": "Arithmetic",
    "MarketBlindEnsembleMembers": 0,
    "LightGbmEnsembleMember": false,
    "LightGbmIterations": 200,
    "RequireMarketEdge": true,
    "EnablePaceFeatures": true
  }
  ```

### Betting simulator

`TrainAI` and `TestAI` publish the runner-level validation predictions to a
`BettingSimulatorStore` snapshot. The **Betting Simulator** page
(`/Hyperparameter/BettingSimulator`) replays that snapshot with user-supplied
filters, so changing race type, field size, edge, odds, class, going, surface,
course, age, distance, date range or staking does **not** retrain the model.

The page has two steps:

1. **Prepare the prediction snapshot** (optional if you just ran Train AI or
   Test AI). It scores or retrains the saved model over history before the
   selected window and evaluates the window once, then caches every runner's
   probability, SP, Betfair SP and last-traded price in memory and on disk. The
   preparation runs on the background job worker, so the browser request
   returns immediately and the page polls for progress without discarding
   filter edits. The window end defaults to the latest race in the database,
   not today; explicit From/To dates make a run reproducible. Snapshots are
   stored under `%LOCALAPPDATA%\HorseRacingML\simulator` and can be re-loaded
   after an app restart. Override the directory with
   `Training:SimulatorSnapshotDirectory`.

2. **Apply filters** to re-run the one-bet-per-race selection, Kelly/flat/
   bankroll-percentage staking and commission, and show ROI, profit, turnover,
   strike rate, average edge/odds, max drawdown, losing streaks, profit factor
   and breakdowns by race type, field size, edge band, odds band, class, going,
   surface, course, age, distance and month. The filter form is a GET request,
   so results are bookmarkable and refresh-safe; the bet list is paged and the
   full un-paged list can be downloaded as CSV.

`Edge % = AI probability × net decimal odds − 1`

For back bets this is the usual expected return per unit staked. For lay bets the
effective odds are expressed on the liability at risk, so the same formula applies
using the lay-success probability (one minus the model win probability).

#### Lay betting

Set **Bet side** to **Lay** in the Betting Simulator (or on the Day Report filter form).
Historical snapshots do not contain a lay ladder, so the lay price is derived from the
selected back price via the inverse of its implied win probability: a back price `B`
implies win probability `1 / B`, whose inverse is the fair lay price `B`. Live Day Report
rows use the captured Betfair lay quote when present and fall back to this derived price
when it is missing. Lay settlements follow exchange rules:

* The **stake / liability** tracked by the simulator is the amount at risk. A lay at
  decimal odds `L` with liability `R` has a backer stake of `R / (L - 1)`.
* If the horse loses, the lay wins `R × (1 − commission) / (L − 1)`; if the horse wins,
  the full liability `R` is lost. The equivalent effective decimal odds on the liability
  are `1 + (1 − commission) / (L − 1)`.
* The simulator and Day Report show both the liability and the **lay stake** to enter on
  the Betfair lay side. Kelly, bankroll percentage, max stake, daily limits and drawdown
  all use the liability at risk, so results remain directly comparable with back bets.
* Odds filters, probability filters, selection strategies, the filter optimiser, tune /
  confirm splits, walk-forward analysis and baselines all work on the selected side.

The default minimum edge is 0.01%, so exactly zero-EV bets are not placed.
A positive minimum edge is the quickest way to test whether a more selective
bettor rule would have improved ROI over the same window. Value and price
filters are applied before the selected strategy picks a runner, including the
market-favourite and model-top-pick strategies; the baseline panel deliberately
runs those two strategies without the value cut-offs for comparison.

#### Statistical safeguards

* **ROI uncertainty.** The result includes a 95% race-meeting bootstrap interval
  (resampling race day + course clusters so same-meeting correlation is preserved),
  probability of profit, standard error and t-statistic. Treat a positive point
  estimate with a wide interval as unproven.
* **Tune / confirm split.** The last `ConfirmPercent` of the window is held back
  and reported separately. Choose filters using the tune sample only; the
  confirmation sample is the closer approximation to live results.
* **Fractional Kelly.** Kelly staking applies `Betting:KellyMultiplier` (default
  `0.25`, quarter Kelly) before the hard `MaxKellyFraction`/`MaxKellyPercent` cap,
  because model probabilities are estimates rather than known edges. Set it to `1`
  for full Kelly.
* **Walk-forward stability.** The page reports the same filter over four
  consecutive date periods so a result driven by one hot month is visible.
* **Baselines.** Market favourite, model top pick and all-positive-EV flat
  strategies are shown over the same window for comparison.
* **Selection funnel.** Races considered, passed race filters, skipped for a
  near-uniform probability vector, with a value candidate, and with a stake are
  all reported. This explains a zero-bet result without guesswork.

#### Realism options

* **Price source:** industry SP, Betfair SP, last traded, or the best available.
  Missing Betfair prices fall back to SP.
* **Price slippage:** a configurable haircut models a worse-than-quoted fill.
* **Stake controls:** maximum stake as a percentage of bankroll or an absolute
  amount, a minimum stake, a daily stake cap and a daily loss stop.
* **Multiple selections:** up to ten bets per race can be selected, ranked by
  edge, differential, Kelly fraction or shortest price.
* **Saved-model inference:** when the evaluation window starts after the active
  model's training cutoff (the end of its train+dev period), the persisted
  weights are used directly. The held-out test rows can be scored because the
  model never trained on them. Only the validation rows are encoded in this
  path, and the encoder uses the artifact's own feature schema, so the full
  training history is not materialised or re-scanned. Otherwise a replica is
  retrained on history before the window. The snapshot summary labels which path
  was used.

#### Filter optimiser

The **Find optimal filter** action runs an exhaustive core-grid search on the
tune window and validates the strongest unique candidates on the chronological
confirm window (the last `ConfirmPercent` of the snapshot, default 30%). The
core grid covers every present race type, every going/surface state (plus
Any/Turf/Allweather surface-only states), runner bands (`Any`, `max 8`, `4-8`,
`6-8`, `8+`), distance bands (`Any`, `up to 1700y`, `1600y+`), edge thresholds
(`0`, `5`, `10`, `15`, `20%`), odds bands (`1.01+`, `1.01-5`, `1.01-15`,
`1.5-15`, `2.5-15`) and probability-spread thresholds (`0`, `0.01`, `0.02`,
`0.05`). Execution and staking settings (price source, selection strategy and
stake mode), together with any age/class/course/AI/max-edge constraints already
in the applied filter, stay fixed; it is not a Cartesian search over every form
field. A filter is allowed to leave some eligible races with no bet; only the
total and multi-day/meeting sample requirements are enforced.

On a full-size snapshot the optimiser requires at least 50 tune bets across at
least 5 race days, and at least 16 confirm bets across at least 3 days and 2
meetings (thresholds scale down for tiny snapshots). The **Min tune bets** and
**Min confirm bets** boxes override those automatic bet-count thresholds; leave
them blank to use the defaults. Identical selected-bet sets
are collapsed first by tune signature and again by confirm signature, so
equivalent filters do not fill the table. Rows are ranked by a confirm-window
robust score: ending bankroll minus a 25% max-drawdown penalty, further reduced
by the bootstrap profit lower bound when it is negative. Ties prefer the less
restrictive filter. The UI shows tune and confirm bankrolls, bet counts, days,
meetings, the confirm profit confidence lower bound, and warnings for small
confirm samples or confidence intervals that include a loss.

**Multi-filter mode** is a separate mode in the same Optimise card. Set **Mode**
to `Multiple filters (union)` and choose **Filters to combine** (2–10). The
shortlisted unique tune candidates are validated individually on confirm, then
a greedy forward search on the confirm window builds a union portfolio: the
first leg is the best individual confirm filter, and each additional distinct
leg must change the merged wager set, choosing the addition with the best
confirm robust score. Execution/staking settings are shared across legs. During
replay, eligible candidates from any matching leg are merged and deduplicated
by race/runner before the normal selection strategy and staking are applied
once, so overlapping selections are not double-staked. The result shows the
combined union row and a separate **Individual filters in this portfolio** table
with each leg's own tune/confirm metrics. `Use combined filter` displays the
union simulation, while each leg can still be applied on its own. If no further
filter changes the merged bet set, the portfolio stops early and says so in the
search note; it does not pad the list with redundant filters.

Snapshot preparation runs as a background job. The simulator page polls it every
two seconds and shows the current stage, elapsed time and, while queued, the job
that is occupying the training lane. The worker has two lanes: training jobs
(`TrainAI`, `CustomTraining`, `SimulatorPrepare`) run one at a time on the
training lane because TensorFlow shares a process-wide graph, while backfills,
scrapes, Day Reports and market scans run on the general lane. A multi-hour
training run therefore no longer blocks ingestion, and each lane still runs one
job at a time; completed job history is capped at the most recent 200 entries.

The Day Report also runs as a background job: the POST returns a waiting page
that polls the Jobs status endpoint and opens the finished report automatically,
so a slow Selenium scan no longer holds the HTTP request open. Rejecting or
cancelling the job from the Jobs page aborts the scan at the next cancellation
checkpoint.

Snapshot preparation is bounded to avoid the full-history memory spike when a
replica has to be retrained. It trains from the saved model's
`EarliestTrainingDate`, but never earlier than
`Training:SimulatorMinimumRaceDate` (default `2017-01-01`), refuses a retrain
with more than `Training:SimulatorMaxTrainingRaces` (default `200000`) training
races, and refuses a retrain with more than `Training:SimulatorMaxRunners`
(default `2000000`) runner rows. Raise either setting if you deliberately want a
larger run. The runner-row/race limits are checked before feature encoding when
possible, so an oversized window is rejected quickly instead of after a long
encoding pass. A window that starts after the active model's `TrainingEndDate` uses
saved-model inference instead and is not subject to the runner-row limit.
`--train-best` records the train/dev/test split dates on the saved row so that
cutoff is available without re-deriving it from race counts.

Training calls are serialised inside `HyperparameterTrainer`: TensorFlow.NET
uses a process-wide default graph, so overlapping training requests can corrupt
it and terminate the process.

A snapshot is tied to the model hash that produced it. If a different model is
activated later, the page shows a stale-snapshot warning. Unhandled exception
and process-exit diagnostics are appended to
`%LOCALAPPDATA%\HorseRacingML\logs\app-YYYYMMDD.log`.


### Speeding up training

The race-softmax trainer is CPU-bound and runs one `sess.run` per race batch, so the
cheapest speed-ups are:

* Use the **Launch HorseRacingML (Release)** configuration in VS Code (or
  `dotnet run --configuration Release`). Debug builds make the feature-engineering and
  batch-building code in `HyperparameterTrainer` noticeably slower.
* Raise `Training:RaceBatchSize` (default `128`) to `256`. The **Batch Size**
  column on the Custom page does not affect race-softmax training; `RaceBatchSize` does.
  Larger batches mean fewer TensorFlow calls per epoch.
* Reduce the number of epochs or narrow the hyperparameter grid. Changing `Units` or
  `Layers` has little effect on CPU time; epochs control most of it.
* Use an NVIDIA GPU if available. The project references the TensorFlow 2.10 Windows GPU
  build, which needs a compatible CUDA/cuDNN installation.
* Leave `Training:MaxParallelTrials` at `1`. TensorFlow.NET can report graph/session
  errors when models run in parallel, and four CPU cores are already shared.

## Weather and Going

Weather is now ingested from the free Open-Meteo APIs and added to the race
features as a prior for the surface state. It does not replace the official
`Going`: watering, drainage and clerk-of-the-course decisions remain
unobserved, so the model receives both the official going (when available) and
the weather features.

What is stored:

| Table | Purpose |
| --- | --- |
| `Course.Latitude/Longitude/TimeZoneId` | Location used for the weather request. Applied from the built-in UK/Ireland catalogue. |
| `CourseWeatherDaily` | Raw daily precipitation, rain, temperature, wind, gusts and ET₀, cached by course/day. |
| `RaceWeather` | Per-race rain windows (1/3/7/14 days before the race), temperature/wind/ET₀, days since the last meeting, last going at the course, and a heuristic `WeatherGoingIndex`/`WeatherSoftRisk`. |
| `GoingSnapshot` | Append-only log of the going value seen at each scrape. `UpcomingRaces.Going` is an upsert, so without this table earlier readings are overwritten. |

The historical feature pass joins `RaceWeather`; live predictions fetch and
cache missing days for the course and compute the same features. Race-day rain
is only populated for live rows from the forecast, never for a historical
training row, so the backtest cannot see weather that happened after the
prediction.

Run the backfill once after the historical results are loaded:

```powershell
dotnet run --project HorseRacingML -- --backfill-weather

# Narrow the range explicitly when needed
dotnet run --project HorseRacingML -- --backfill-weather --from 2015-01-01

# Recompute race features from the daily cache only (no API calls)
dotnet run --project HorseRacingML -- --populate-weather-features

# Force refresh: re-download every variable for the selected range, even
# course-years that already have race rows. Use after adding new raw columns.
dotnet run --project HorseRacingML -- --refresh-weather --from 2024-01-01 --to 2024-12-31
```

With no `--from`, the backfill starts at the earliest `Race.RaceDate` in the
database, so it covers all loaded history instead of a fixed year. The start is
clamped to 1940-01-01 because that is where the Open-Meteo archive (ERA5) begins;
soil-moisture variables begin in 1950. Set `Weather:BackfillFrom` only if you
want to override the discovered start.

The normal backfill is idempotent and resumable: it skips a course-year once every
race in it has a `RaceWeather` row, so it will not pick up newly added raw columns
on its own. Use `--refresh-weather` for that, and `--populate-weather-features` to
recompute derived features (frost days, rain anomaly) from `CourseWeatherDaily`
without spending API quota.

The same jobs are available as **Backfill Weather**, **Refresh weather data** and
**Rebuild features from cache** on the Weather Status page. They apply course
coordinates first. Unmatched courses (for example tracks outside the UK/Ireland
catalogue) keep null weather features rather than a fabricated value.

**Weather Status** in the navigation bar (or
`dotnet run --project HorseRacingML -- --weather-status`) reports the two table
sizes, coverage by year, and any courses that still have races but no weather
rows. Use it after each backfill run to see what remains.

Configuration:

```json
"Weather": {
  "Enabled": true,
  "ArchiveBaseUrl": "https://archive-api.open-meteo.com/v1/archive",
  "ForecastBaseUrl": "https://api.open-meteo.com/v1/forecast",
  "RequestTimeoutSeconds": 20,
  "PastDays": 14,
  "ForecastDays": 16,
  "LookbackDays": 20
}
```

`Weather:BackfillFrom` is optional; when omitted the backfill uses the earliest
race date stored in the database.

The free Open-Meteo tier is for non-commercial use (10,000 calls/day) and the
data is CC BY 4.0. The application reports the attribution
`Weather data by Open-Meteo.com (CC BY 4.0)`. For commercial use, configure a
customer endpoint/API key or self-host Open-Meteo.

A year-long request is counted as roughly 26 API calls by Open-Meteo, so a
multi-decade, all-course backfill can exceed the free daily quota. The service
stops cleanly when it receives HTTP 429 and is resumable: rerun the same command
(or the button) on a later day, or narrow `--from`/`--to` to one season at a
time. Coverage improves with each run; races without a weather row keep null
features and a missing indicator.

The ordered going target used by the weather prior is Firm, Good to Firm, Good,
Good to Soft/Yielding, Soft, Heavy. All-weather and dirt surfaces deliberately
receive no turf going estimate; the precipitation features remain available.
Feature engineering also derives `GoingIndex` (the ordinal official going) and
`GoingWeatherDelta` (official going minus the weather-implied going), so a
track that is softer or firmer than recent weather explains — for example
because it was watered — is visible to the model rather than hidden inside the
categorical `Going` value.

Adding the weather keys changes the feature schema, so retrain before expecting
a saved model to use them. Older artifacts still load with their own stored
schema and simply ignore the new columns; a model trained after the backfill
picks them up automatically.

## Race-softmax, dev/test split and new features

The default training objective is now a race-level conditional logit (softmax). Each
race is one softmax group, the market's no-vig log-odds are used as an additive offset,
and the network learns the residual edge over the market. `Training:Objective` can be
set to `Binary` to use the old pointwise sigmoid objective for comparison or for old
models.

### Auxiliary win and finish losses

The shared trunk is also trained with two auxiliary heads. They are training-only
regularisers: the persisted artifact still contains a single output head, so live
inference and the model-file contract are unchanged.

| Setting | Default | Effect |
| --- | --- | --- |
| `Training:AuxiliaryWinLossWeight` | `0.1` | Pointwise sigmoid cross-entropy on the winner label. This complements the listwise race softmax with a per-runner signal and is used by `RaceSoftmax`. Set to `0` to disable. |
| `Training:AuxiliaryFinishLossWeight` | `0.1` | Soft-label sigmoid cross-entropy against the normalised finishing position. The target is `(fieldSize - finishPos) / (fieldSize - 1)`, so the winner is `1` and the last finisher is `0`. Rows without a valid `FinishPos` are masked. Used by both objectives. Set to `0` to disable. |

Both weights are recorded in new model artifacts for provenance. They only affect
training, so changing them requires a retrain but not a new feature schema. The finish
target is derived from the post-race `FinishPos` column and is never added to the
feature schema. A good starting point is `0.1` to `0.5`; run the existing benchmark
commands with different values to check whether the auxiliary tasks improve dev/test
log loss.

`TrainAI` now uses a chronological train/dev/test split rather than a single holdout:

* train: earliest `1 - dev - test` fraction of priced races
* dev: next fraction, used for early stopping, temperature and model selection
* test: most recent fraction, touched only once for the final report

The final model is trained on train+dev using the epoch count selected on dev, with the
dev temperature frozen. It is not retrained on test. `TestAI` trains only on races
*before* the chosen evaluation window, so historical backtests no longer see future
form.

Every dev and test report now includes race-level log loss (mean `-log p(winner)`), top-1
and top-3 accuracy, and the raw no-vig market baselines, alongside the runner-level
binary log loss/Brier kept for comparison with older runs.

New `MLParameters` columns store the objective, seed, ensemble size, chosen epoch,
market-offset scale, normalization mode, date ranges/race counts, dev and test metrics,
and the corresponding market baselines. `GetBestMLParameter` selects on the dev race log
loss and ignores rows marked `MarketRejected`; legacy rows without race-level metrics
fall back to dev Brier/`ValidationBrier`.

Feature engineering now includes:

* a base-rate smoothing prior (`WinRateBeta = 9`, so 0 starts maps to ~0.11 rather than
  0.5) and sample-size (`*Starts`) features for condition-specific stats
* neutral (`0.5`) values plus explicit presence indicators for missing history
* within-race rank/percentile features (`*RankRelative`), market rank/favourite/gap
  features, and `RunnerCountInv`
* market context features (`MarketLogit`, `MarketFavouriteProb`, `MarketProbEntropy`,
  `MarketHerfindahl`, `MarketProbStdDev`, `MarketTop2Mass`, `MarketProbGapTop2`,
  `MarketOverround`) and market-vs-form disagreement features
  (`MarketProbMinusLifetimeWinRate`, `MarketLogitMinusFormLogit`,
  `MarketRankMinusWinRateRank`, `MarketRankMinusAvgNormRank`,
  `MarketRankMinusClassRank`)
* priced-subset evaluation: predictions are renormalised over runners with a pre-off
  price, and races whose winner was unpriced are excluded. This is a diagnostic
  subset, not the live-equivalent metric, because live rows have prices for every
  runner

Validate the new model on the same probability space that live betting uses: predictions
are normalised within each race before temperature fitting, Brier/log loss, and early
stopping. Temperature is fitted on the race-level categorical log loss, not on the
runner-level Brier, so calibration targets the winner's probability within the field.
New models also carry `Objective`, `MarketOffsetScale` and `Temperature` in
`aiweights.json`; old weight files continue to load as `Binary` models.

### Seed ensembles

`Training:EnsembleSize` (default `3`) selects the top dev seeds and averages them in log
space. Each member is a separately trained network; their per-runner probabilities are
combined by averaging log probabilities and renormalising within each race, and
`MLParameters.EnsembleSize` records how many members were retained. Set it to `1` to
persist a single seed. Set `Training:SeedCount` to at least `EnsembleSize` when you want
the ensemble to average different seeds rather than different hyperparameter rows.

`Training:MarketBlindEnsembleMembers` (default `0`) adds one form-only member per
ensemble for each configured member count. The member shares the encoded feature matrix,
but the trainer zeroes every market-derived column and disables the market offset; at
inference the same mask is applied. It is skipped if its dev race log loss is more than
0.05 behind the best market-aware member.

`Training:PairwiseLossWeight` (default `0`) adds a training-only winner-versus-field
ranking term: the winner's logit is pushed above the mean loser logit. This targets top-1
accuracy, which calibration alone cannot improve. Set it above `0` (for example `0.1`)
to enable it; `0` reproduces the pure race-softmax objective.

`Training:RecencyHalfLifeDays` (default `0` = all races equal) applies an exponential
decay to older races. Values around `1095` (3 years) or `1825` (5 years) are worth
benchmarking; use the existing benchmark commands with the same split and seed before
enabling it.

`Training:LightGbmEnsembleMember` (default `false`) and `Training:LightGbmIterations`
(default `200`) train an optional ML.NET LightGBM LambdaRank member on the same feature
matrix. The member is saved as a `.zip` next to the JSON artifact and is loaded by
`TrainedModelRuntime` alongside the TensorFlow members; it is skipped if its dev race
log loss is more than 0.10 behind the best MLP member. `TestAI` re-trains the MLP
members for its historical window; the LightGBM member is present in the active
artifact and live scoring, but is not re-trained by `TestAI`.

The same chronological ensemble can be run from the console, which is useful for long
runs that should outlive a browser request:

```powershell
dotnet run --project HorseRacingML -c Release -- --train-ensemble `
  --minimum-race-date 2017-01-01 `
  --seed-count 3 `
  --ensemble-size 3
```

Add `--no-blind` to omit the market-blind member, `--force` to persist/activate even when
the dev market gate fails, or `--units/--layers/--dropout/--learning-rate/--epochs` to
override the template hyperparameters. Results are inserted into `MLParameters`; a
passing run also persists and activates the ensemble artifact.

Once a row has passed its chronological dev/test evaluation, the same ensemble can be
refitted on the complete eligible history for live scoring (for example the Day Report):

```powershell
dotnet run --project HorseRacingML -c Release -- --retrain-full-ensemble `
  --source-id 146 --epochs 2
```

The retrainer reuses the source artifact's feature schema and per-member seeds and
temperatures, trains each member through the latest race, saves a new artifact, and
inserts an active `MLParameters` row with `SelectedOn = 'FullData'`. The source row's
dev/test metrics are copied to the new row for provenance; the source row remains in
the table as the holdout evaluation record. Pass `--no-activate` to save without
switching the live model.

Full training and evaluator runs (typically 30 min to 2 hours) should be launched
detached with `scripts/Run-Detached.ps1` rather than from a background shell: shell
jobs tied to an agent/terminal session are reaped after roughly an hour, which kills
the run mid-flight with no error. The script creates the process via WMI
(`Win32_Process.Create`), so it is parented to the WMI service and survives the
launching shell exiting:

```powershell
.\scripts\Run-Detached.ps1 `
  -File "dotnet" `
  -ArgumentList "run --project HorseRacingML -c Release -- --train-ensemble --minimum-race-date 2017-01-01 --seed-count 3 --ensemble-size 3" `
  -WorkingDirectory $PWD `
  -LogFile "$env:TEMP\train-ensemble.log"
# Poll progress:  Get-Content "$env:TEMP\train-ensemble.log" -Tail 20
# Stop it:        taskkill /PID <wrapper-pid-printed-at-launch> /T /F
```

### Market anchor

`Training:MarketAnchorMinutes` (default `5`) aligns historical and live prices at T-N
(N minutes before the scheduled off), so training and live scoring read the market at
the same point. Historical alignment requires the Betfair historical import; if an
anchored Betfair price is not available for a complete race, training falls back to the
opening price. Run `--import-betfair-historical` for the dates you want anchored before
expecting the default to change anything.

When only part of a T-N anchor book exists but the opening book is complete,
`Training:CompletePartialAnchorBook` (default `true`) now completes the anchor book:
missing runners take their opening-implied full-field probability while the remaining
mass is distributed over the observed anchor runners in proportion to their conditional
anchor probabilities (preserving the anchor overround). The race's market source remains
`Anchor`, so partial-anchor races no longer fall back to the much weaker opening show.
`MarketPriceSourceAnchor` / `MarketPriceSourceOpening` remain model features, while the
raw `MarketPriceSourceCode` is kept only as row metadata for source diagnostics and is
excluded from features because live rows use code `2` while historical rows use `1`/`3`.
Retrain after changing feature-schema-affecting settings.

`Training:ClosingPriceDistillWeight` (default `0.05`) adds a training-only closing-price
distillation loss to RaceSoftmax: for races with a complete industry starting-price
book, the main race-softmax logits are also trained to match the normalised SP soft
probability distribution. SP is a sharper estimate than the decision-time anchor/opening
price, so this teaches expected closing-price moves using pre-off features only. The
persisted inference artifact is unchanged; setting the weight to `0` disables it. The
calibration report logs closing-line diagnostics (`ClosingLineDiagnostics`: correlation
between model-vs-market residuals and SP log-odds moves, and model top-pick SP-move
direction) to evaluate this signal out of time.

Historical `MarketMove*` features now use opening -> anchor rather than the full-day
`TouchedLowFraction`/`TouchedHighFraction`, because those touched prices can include
observations from after the live decision time. `Training:UseFullDayMarketMovement`
(default `false`) restores the old full-day series for a deliberate ablation, but it is
ignored unless `Training:AllowFullDayMarketMovementAblation` is also `true`; leave both
off for a live-equivalent model.

The default `MarketMovement` schema now carries price-movement features with broad
historical coverage: `MarketMoveOpeningToAnchorLog`, `MarketMoveOpeningToAnchorProbDelta`,
`MarketMoveOpeningToAnchorRankRelative`, field-mean/relative movement,
opening-to-current rank change, and Betfair pre-off range position/volatility/anchor-vs-mid
from `BetfairPreOffHigh`/`BetfairPreOffLow` (both already limited to the T-N cutoff by the
importer). Live rows use the first captured flow snapshot to the decision-time quote and
the same range columns when supplied by the live order-book capture. Missing values use
explicit `MarketMove*Missing` flags.

The free Betfair BASIC one-minute tape also supplies fixed T-window last-traded prices.
The importer stores them in `RunnerResult.BetfairLastTradedT60`, `BetfairLastTradedT30`,
`BetfairLastTradedT15` and `BetfairLastTradedT5`, all resolved strictly at or before each
window cutoff. The default `MarketMovement` block consumes these through
`MarketMoveT60ToDecisionLog`, `MarketMoveT30ToDecisionLog`, `MarketMoveT15ToDecisionLog`,
adjacent-window path logs (`MarketMoveT60ToT30Log`, `MarketMoveT30ToT15Log`), field-relative
T-60/T-30 movement and explicit `MarketMoveT60Missing`/`T30Missing`/`T15Missing` flags.
Live rows populate the same raw fields from `RunnerFlow` cutoffs or T-window
`MarketBookSnapshot` rows. Import/re-import historical months and retrain after schema
changes so the new columns and features are populated.

Rolling feature state is committed per `(RaceDate, ScheduledOff)` group, so races at the
same scheduled off time cannot see each other's results. Untimed races are ordered after
timed races on the same day and also only advance the state after the group finishes,
matching the live state builder's strict `ScheduledOff < target off` cutoff. The BHA
`Racecard` feature block filters snapshots and non-runner events to captures before the
scheduled off and is rejected by the live runtime until a live capture path exists. The
Betfair historical importer now evaluates range, traded volume and projected SP at the
same T-N anchor cutoff as the market price.

## Run-style / pace features

`RunnerResult.Comment` already contains the historical race comments. They are parsed
into a narrow `RunnerRunStyle` table so the chronological feature pass never has to read
the wide `NVARCHAR(MAX)` comment column:

* `RunStyleParser` classifies the early-position clause into `Led`, `Pressed`, `Chased`,
  `Midfield`, `Rear` or `Unknown`, with separate `HeldUp`, `Keen` and `SlowStart` flags.
  Outcome phrases such as "weakened", "headway" or "no extra" are deliberately ignored.
* `RunnerRunStyle` is versioned by `RunStyleParser.Version`; increase the version after
  changing the rules to make the backfill reclassify old rows.
* The model now receives `FrontRunRateLast1/3/5/10`, `ProminentRateLast*`,
  `HeldUpRateLast*`, `AvgPaceScoreLast*`, `PaceStartsLast*`, `LastRunStyle`, and race
  aggregates such as `FrontRunnerCount`, `LoneSpeedFlag`, `PacePressure`,
  `FieldPaceContention`, `FieldMax/Min/AvgFrontRunRate`, plus field max/min/mean for
  speed, win rate and average finishing position.
* Run style is post-race information. It is added to the horse's history only after the
  race, so a race's own comment can never become a feature of that race.

Backfill historical comments (safe to stop and restart; already-classified rows are
skipped unless the parser version is increased):

```powershell
dotnet run --project HorseRacingML -- --backfill-run-styles
```

For a smoke test, limit the number of rows:

```powershell
dotnet run --project HorseRacingML -- --backfill-run-styles --max-rows 10000
```

The web endpoint `/Home/BackfillRunStyles?maxRows=10000` does the same thing in the
background and reports progress through the existing scraping status message. New
results are classified automatically by `BulkInsertRunnerResults`, `InsertRunnerResult`
and the Kaggle importer. Retrain after enabling these features; models trained before
the feature-schema change are not compatible.

`Training:EnablePaceFeatures` (default `true`) is a controlled ablation switch for the
run-style/field-context block. Benchmark the best saved parameter set twice with the
same split, seed and epochs:

```powershell
# Old feature set
dotnet run --project HorseRacingML -- --benchmark-best --disable-pace-features --output "$env:TEMP\pace-off.json"

# New feature set
dotnet run --project HorseRacingML -- --benchmark-best --output "$env:TEMP\pace-on.json"
```

The benchmark never persists weights. It reports dev and test model metrics, fair-market
and blend metrics, and the deltas against the saved reference parameter row.

## BHA racecard snapshots, course conditions and non-runners

The BHA public racecard feed is now ingested into timestamped snapshot tables. It fills
three gaps that the results/history sources do not cover well:

* **Exact pre-race declarations** (`RacecardSnapshot`, `RacecardRunnerSnapshot`): current
  trainer/jockey, declared weight, BHA rating, jockey claim, penalty, headgear, wind-surgery
  flag, reserve status, cloth and draw. This is the actual racecard state at capture time,
  rather than a fallback to the horse's previous result.
* **Official going and course configuration** (`CourseConditionSnapshot`,
  `CourseConditionTrackSnapshot`, `CourseConditionHistory`): GoingStick readings, official
  going text, rails, stalls, watering, inspections, weather notes and race-distance
  changes, preserving each version returned in the feed's going history.
* **Non-runner and field revisions** (`NonRunnerEvent`): withdrawal reason, declaration
  time and the runner's identity as the field changes. Withdrawn entries also remain in
  the runner snapshot with `IsNonRunner = 1`.

A fourth table, `HorseSourceIdentity`, maps source-specific horse ids to the internal
`Horse` row: BHA `animalId`, Racing TV pedigree ids and future Sporting Life/HRI ids.
Matching avoids linking two horses with conflicting country suffixes (for example `(IRE)`
versus `(FR)`), and the migration seeds existing `HorsePedigree` Racing TV ids.

### Capturing snapshots

The scheduler runs when `RacecardCapture:Enabled` is true and captures today plus the
next `DaysAhead` fixture days at `IntervalMinutes` intervals during racing hours. Started
races are skipped by the scheduler. A manual sync/backfill captures every race in the
selected range:

```powershell
# Today only (also handy for a manual near-off refresh)
dotnet run --project HorseRacingML -c Release -- --sync-bha-racecards

# A specific range; --max-days is useful for a smoke test
dotnet run --project HorseRacingML -c Release -- --sync-bha-racecards `
  --from 2026-12-01 --to 2026-12-14 --max-days 5

# Only races that have not started yet
dotnet run --project HorseRacingML -c Release -- --sync-bha-racecards --upcoming-only

# Light historical backfill: official conditions + non-runner events,
# without per-race entry requests (faster and less rate-limit heavy)
dotnet run --project HorseRacingML -c Release -- --sync-bha-racecards `
  --from 2025-01-01 --to 2026-12-15 --fixtures-only

# Row counts for the new tables
dotnet run --project HorseRacingML -c Release -- --bha-racecard-status
```

Each capture is content-hash deduplicated: an unchanged card advances `LastObservedUtc`
instead of inserting another copy, while a changed going report, weight, jockey,
equipment, non-runner reason or withdrawal time inserts a new version with a new
`CapturedUtc`. Repeated captures therefore retain the declaration-to-off timeline.

`CapturedUtc` is the real request time. A historical backfill fetched after a race will
be timestamped after that race; filter on `CapturedUtc < ScheduledOff` (or use
prospectively captured rows) before using these tables as pre-race model features.

Configuration:

```json
"Bha": {
  "BaseUrl": "https://api09.horseracing.software/bha/v1/",
  "WebsiteUrl": "https://www.britishhorseracing.com/racing/fixtures/upcoming/",
  "AppJsUrl": "https://www.britishhorseracing.com/wp-content/themes/bha/library/js/angular/app.js?ver=1.19",
  "ApiToken": "",
  "RequestDelayMs": 500,
  "TimeoutSeconds": 30
},
"RacecardCapture": {
  "Enabled": true,
  "IntervalMinutes": 30,
  "DaysAhead": 1,
  "StartHour": 7,
  "EndHour": 23
}
```

When `Bha:ApiToken` is blank the client discovers the public read-only token published
by the BHA website bundle. Set `Bha:ApiToken` (or `Bha__ApiToken`) if the website changes
and discovery fails. The feed is an unofficial public web endpoint rather than a licensed
bulk contract; keep `RequestDelayMs` conservative, respect BHA terms, and note that this
ingestion currently covers British fixtures only. The client limits concurrency
(`Bha:MaxConcurrency`), honours `Retry-After`/backs off on HTTP 429, and skips completed
fixtures on resume. Older archived years do not expose the live `/entries` endpoint; the
service falls back to `/results` there, so fields absent from that endpoint
(weight/claim/penalty/wind surgery) remain null until the 2026+ archive or prospective
captures supply them.

Historical backfills are also possible (the feed returned fixture history for 2020 and
2023 in testing), but pre-race timestamps only exist from the point you start capturing.
This step adds the raw storage and identity map; adding model feature blocks and
retraining against the existing chronological split is a separate step.

## Feature blocks

`Training:FeatureBlocks` selects the feature schema. The default schema matches
`appsettings.json`:

```json
"Training": {
  "FeatureBlocks": "Pace,MarketMovement,RaceContext,PriceData,TrackGeometry,Sectionals,Breeding,OverseasForm,PaceScenario"
}
```

Set a comma-separated list to add or remove blocks. `None` disables every block and
`all` enables every available block (including `MarketMovementDetail`,
`MarketLiquidity`, `Racecard` and `OverseasForm`). Unknown block names are rejected with
an error instead of being silently ignored. Omitting the setting entirely uses the same
default schema in code (`FeatureBlocks.Default`).

The table lists every block; the default set is the JSON above.

| Block | What it adds |
| --- | --- |
| `Pace` | Run-style / field-pace block. |
| `TrainerForm` | `Trainer*` course/going/distance/surface/class/jockey-combination stats, plus `Age`, `AgeRelative` and `AgeProgression`. Live rows take the trainer and age from the horse's most recent result; UK age increments on 1 January, so the inferred age is exact. |
| `MarketAdjustedConnections` | Default market-adjusted connection skill from prior *priced* starts only: trainer, jockey and trainer-jockey actual wins versus expected wins from each runner's pre-off no-vig probability, reported as shrunk A/E, wins above expectation, ROI and starts over rolling 90/365/1095-day windows, plus shrunk cumulative course/going/distance/class A/E splits for trainer and jockey. No current-race result or partial-book probability enters the state. |
| `TripAdjustedPerformance` | Opt-in trip/context-adjusted per-run performance rating from finish position, distance-normalised beaten lengths, closing sectional speed/position, trouble and pace-shape flags, class, extreme going, weight versus the field and draw bias. Only prior completed runs enter the rolling last/average/best/worst/trend/consistency features; non-finishers are excluded and the current race's rating is committed only after feature encoding. |
| `CollateralForm` | Default race-strength and collateral-form block built from prior races: last-race field rating versus today's field, opponent count/next-start coverage, and shrunk next-run win rate, place rate, average normalised finish and rating delta of rivals from the horse's last 1/3/5 races. Rival next-run results are pushed only after that rival next runs, so no future result can leak into an earlier feature vector. |
| `CourseGoingResponse` | Default course/surface-specific going response learned from prior races: shrunk residual of official going versus the global weather-implied going, recent-3 residual, residual volatility, last residual, current surprise versus the course norm, and a shrunk regression slope/prediction of official going on weather-implied going with its current residual. Uses only earlier races at the same course and surface. |
| `TroubleInRunning` | Default prior-run trouble-in-running and jumping-error block parsed from race comments: rolling trouble/jump-error/hard-luck rates, last-run indicators and classified-comment denominators. The current race's comment only advances post-race state and never enters its own features. |
| `JockeyEquipmentIntent` | Opt-in jockey pace-style and equipment/trainer-intent block from prior rides/declarations: jockey front-running/prominent/held-up/keen/slow-start rates, average pace score and recent-50 rates, jockey × horse pace-style interactions and mismatch, current headgear changes/additions/removals/returns, trainer-specific first-time headgear and 60+ day layoff win/place rates, and jockey retention/change from the horse's last run. |
| `MarketMovement` | Opening-to-anchor (historical) or first-snapshot-to-decision (live) price movement: log price change, implied probability delta, movement rank relative to the field, field-relative movement, opening-to-current rank change, Betfair pre-off high/low range position, range volatility and anchor-vs-mid position, plus T-60/T-30/T-15-to-decision log moves, adjacent-window path logs and field-relative T-60/T-30 movement from the imported BASIC last-traded tape (all with explicit missing flags). The retired full-day touched-range columns remain available only through `MarketMovementDetail` for ablation. |
| `WeatherBalance` | Rain minus evapotranspiration over 3/7 days, a rain/ET₀ ratio, recent rain acceleration and the share of the weekly rain that fell in the last day. Derived from the existing `RaceWeather` columns, so no extra API calls or backfill are needed. |
| `RaceContext` | Course and course×distance categoricals, going-specific draw bias, and the day/race index within a meeting. |
| `FormContext` | Non-finisher rates and a completed-runs average position, layoff versus the horse's own typical gap, second career start, jockey/trainer changes, same going/course/distance as last time, class drop/rise versus last run and the best class won. |
| `PriceData` | Official rating, weight, purse, headgear and medication. Ratings also provide the field-strength aggregates (mean/max/min/range/top-3 average/std-dev, plus rating rank and gap to the field's best) that stand in for a separate class block. The historical columns are populated by the resumable Sporting Life price-data backfill; live rows fall back to the horse's most recent result while the exact race-card values are not collected. |
| `WeatherExtended` | Soil moisture (0–7 cm and 0–28 cm), wind direction, humidity/dew point, frost days, rain hours and rainfall/soil-moisture anomalies versus ten-year calendar normals. Needs the extended Open-Meteo backfill. |
| `TrackGeometry` | Left/right handed, straight course, run-in, festival race and festival meeting. |
| `DeepForm` | Second-up after a 60+ day layoff, bounce flag and head-to-head wins/win rate/normalised position against today's field. The peak-speed ratio, last-run-speed ratio and standalone H2H starts features are retired from new training schemas. |
| `MarketLiquidity` | Pre-off Betfair market matched amount, exchange price range and projected SP. Imported from Betfair Historical Data; the free BASIC package supplies BSP and one-minute last-traded prices, ADVANCED adds traded volume (used only to derive the market total) and PRO adds projected SP. Missing fields are explicit via `Betfair*Missing` flags. |
| `Sectionals` | Prior-run furlong splits from Racing TV / RaceiQ: finishing-speed percentage, last 1f/2f/3f times, last-3f percentile, early and closing position, pace style, plus field aggregates. The current race's own splits are used only to update history, never as its own features. |
| `Breeding` | Rolling sire, dam and damsire progeny statistics (win rate, average finish, surface/going/distance splits) plus field-relative sire/dam strength. The pedigree is read from the Racing TV public racecard; raw names are not model features. |
| `BeatenLengths` | Rolling margins from prior runs: last/3-run/5-run average and best/worst beaten lengths, a trend, distance-normalised lengths per furlong, field rank and the gap to the field mean. Winners enter history as 0 lengths beaten; non-finishers stay unknown. The current race's margin is only used to advance history, never as its own feature, so there is no post-race leakage. |
| `Racecard` | Opt-in BHA/HRI snapshot block: exact declared weight/rating/draw/age/trainer/jockey/headgear when a runner snapshot exists, plus GoingStick, distance-change flag, condition-in-places flag, non-runner count/fraction and declared field size. When enabled, exact snapshot weight/rating/draw/trainer/jockey/headgear replace the previous-result fallback in the existing price/trainer features. Live upcoming rows match the latest pre-off snapshot by date/course/off time, so prospective captures are point-in-time safe. |
| `MarketBook` | Opt-in exchange order-book block from `MarketBookSnapshot`: spread and spread change, depth imbalance and change, volume-weighted back/lay price, matched-volume acceleration, steam and steam velocity, liquidity-adjusted steam, exchange range, projected SP and projected-SP move, and book-percentage gap. Neutral with explicit missing flags before the first T-window snapshot. |
| `BookmakerOddsPanel` | Opt-in multi-bookmaker odds panel from `BookmakerOddsSnapshot`: no-vig consensus probability/logit, field rank/gap, best available price and edge, dispersion/range, move log/velocity and missing flags. |
| `IndependentRatings` | Opt-in independent pre-race ratings from `RunnerRatingSnapshot` (Timeform stars and 1-2-3 ranking): field-relative star/value features, top-3 flag and generic imported rating value. |
| `OverseasForm` | Opt-in overseas past-performance block: normalised starts/wins/placed rate, finishing-position averages, recent form, surface/distance/going-band/race-type match stats and field-relative rank for horses running in UK/Irish races. Reads `OverseasRunnerResult` only and uses runs strictly before the target date; raw foreign ratings/class are excluded. Not in the default schema. |

The feature columns are always built on the live path, even if a block is disabled in
the current configuration; the block switch only controls which columns enter the trained
schema. That means a model trained with a block can still be scored after a restart with
a different `Training:FeatureBlocks` setting. Any block change changes the feature schema
hash, so retrain before activating a model.

### Overseas past-performance history (`OverseasForm`)

The recommended first way to use overseas data is as **historical context for horses
running in UK/Irish races**, not as extra training races. This is implemented as the
opt-in `OverseasForm` feature block. The default `Training:FeatureBlocks` schema does
not include it, so the existing model remains a UK/Ireland-only baseline until a paired
out-of-time benchmark demonstrates an improvement.

Overseas runs are stored in `dbo.OverseasRunnerResult` and linked to the internal
`Horse` row by explicit `horse_id` or by normalised horse name (country suffix removed).
Only non-UK/Irish countries are accepted. The importer is idempotent: repeated rows with
the same `source` + `source_race_id` + `source_runner_id` (or a deterministic natural
key when source ids are absent) update in place.

Import a CSV (ISO dates such as `2024-05-01` are recommended):

```powershell
dotnet run --project HorseRacingML -c Release -- `
  --import-overseas-form "C:\data\overseas-form.csv" `
  --source RacingPost

# Validate without writing anything
dotnet run --project HorseRacingML -c Release -- `
  --import-overseas-form "C:\data\overseas-form.csv" --dry-run

# Match existing Horse rows only; unmatched horses are reported as failures
dotnet run --project HorseRacingML -c Release -- `
  --import-overseas-form "C:\data\overseas-form.csv" --no-create-horses
```

CSV columns (aliases are accepted for common variants such as `horse`, `date`,
`track`, `pos`, `field_size`, `rating`):

| Column | Required | Notes |
| --- | --- | --- |
| `horse_name` / `horse_id` | one | Internal `horse_id` is matched directly; otherwise the cleaned name is matched/created. |
| `race_date` | yes | `yyyy-MM-dd`, `yyyy/MM/dd`, `dd/MM/yyyy` or ISO parseable. |
| `country` | yes | Overseas jurisdiction, e.g. `FR`, `GER`, `USA`, `AUS`, `JPN`, `HK`. UK/IRE rows are rejected. |
| `source`, `source_race_id`, `source_runner_id` | no | Provenance and idempotency keys. `--source` supplies the default label. |
| `course_name`, `race_type`, `surface`, `going` | no | Normalised to the UK/Irish canonical categories. |
| `distance_yards` / `distance_metres` | no | Used for distance-band matching; numeric or `1m 2f` text for yards. |
| `finish_pos`, `runner_count`, `outcome_code` | no | `finish_pos` accepts ordinals (`1st`, `2`) or non-finish codes (`PU`, `F`, `UR`). Non-runners are skipped. |
| `beaten_lengths`, `official_rating`, `age`, `weight_lbs` | no | Stored for provenance only; foreign ratings/class are **not** raw model features. |

The block adds only normalised, jurisdiction-safe summaries: overseas starts/wins/placed
rate, average and last normalised finishing position, days since last overseas run,
last-3/last-5 form, same surface/distance-band/similar-going-band/race-type records, plus
field-relative rank and gap features. The target race must be in GB/IRE (explicit
`Course.Country`/venue country, or a known UK/Irish course name when older rows have no
country). A runner’s overseas runs are included only when `RaceDate` is **strictly before**
the target race date, so the same day’s result or any later run cannot leak into features.
Overseas rows are never added to the training race set.

Evaluate it as a paired ablation on the same chronological split:

```powershell
# Fast dev screen against the active/reference schema
dotnet run --project HorseRacingML -c Release -- `
  --benchmark-feature-blocks-dev `
  --id <reference-parameter-id> `
  --blocks OverseasForm `
  --seeds 42,43,44 `
  --output "$env:TEMP\overseas-dev.json"

# Full train/dev/test confirmation on strictly later races
dotnet run --project HorseRacingML -c Release -- `
  --benchmark-blocks `
  --blocks OverseasForm `
  --minimum-race-date 2017-01-01 `
  --require-pre-off-price true `
  --keep-unpriced-runners false `
  --output "$env:TEMP\overseas-test.json"
```

The dev sweep compares the active reference schema with and without `OverseasForm` and
reports paired multi-seed deltas for race log loss and top-1/top-3 accuracy. The full
block benchmark compares its standard baseline (`Pace,MarketMovement` plus the
unblocked base features) with and without `OverseasForm`, and now includes dev/test
race log loss, top-1/top-3, Brier and binned expected calibration error alongside the
blend metrics. Only enable the block in the live schema after it improves the held-out
UK/Irish test races consistently, for example by adding `OverseasForm` to
`Training:FeatureBlocks` and retraining. Overseas sports with different going/surface
conventions remain a domain-shift risk; the block is deliberately conservative rather
than pooling foreign races into training.

Benchmark every block against the same split and the best saved hyperparameter row with:

```powershell
dotnet run --project HorseRacingML -c Release -- `
  --benchmark-blocks `
  --minimum-race-date 2017-01-01 `
  --require-pre-off-price true `
  --keep-unpriced-runners false `
  --output "$env:TEMP\feature-blocks.json"
```

The history is loaded once with every block enabled; each row then trains on the same
train/dev/test split with only that block's columns added to the current baseline. The
report contains model, closing-market and blend metrics for dev and test, plus the delta
against the baseline row. Use `--blocks TrainerForm,FormContext` to run a subset.
When benchmarking `Sectionals`, use `--minimum-race-date 2023-03-01` so the rows before
the RaceiQ archive do not dominate the comparison with neutral values.

For a faster dev-only ablation against the **active** schema (no test retraining):

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-feature-blocks-dev `
  --blocks TrainerForm,FormContext,DeepForm,WeatherBalance,WeatherExtended `
  --seed 42 `
  --output "$env:TEMP\feature-blocks-dev.json"
```

The history is encoded once with every block enabled; the baseline keeps only the blocks
in the reference `MLParameters` row, and each candidate adds one block. It reports priced
dev race LL, top-1/top-3, runner LL and Brier, plus the delta against the active baseline.
The report is checkpointed after every candidate; rerun the same command with `--resume`
to keep completed candidates and train only the missing blocks.

Pass `--remove-blocks` to run the opposite ablation: the baseline is the full reference
schema and each candidate removes one active block, which answers whether the model is
better without it. Use `--id` to pin the baseline row; without it the command keeps its
historical default of row 85 (or the best saved row when 85 is absent):

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-feature-blocks-dev `
  --id 94 `
  --remove-blocks `
  --output "$env:TEMP\feature-removal-dev.json"
```

Add `--blocks Pace,DeepForm,WeatherBalance` to screen only those removals. The mode is
recorded in the checkpoint, so an add-mode report cannot be resumed as a removal sweep.
Removal candidates are named `No<Block>` in the JSON report.

Use `--train-start yyyy-MM-dd` (and optionally `--dev-start` / `--dev-end`) for a faster
recent-window screen before committing to a full-history run.

Use `--seeds 42,43,44` to train every candidate once per seed. Each seed gets its own
`Baseline` row, and the report's `Aggregates` section pairs each candidate with the
baseline from the same seed and reports the mean, sample standard deviation, standard
error and per-seed deltas (candidate minus baseline, so negative means the candidate
helped). `--seed` remains the single-seed shorthand, and `--resume` matches candidates by
name **and seed**. Older checkpoints that predate the `Seed` field can be labelled with
`--resume-seed 42`.

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-feature-blocks-dev `
  --id 93 `
  --remove-blocks `
  --blocks DeepForm `
  --seeds 42,43,44,45 `
  --resume-seed 42 `
  --resume `
  --output "$env:TEMP\deepform-confirm.json"
```

Use `--drop-features` to train a reduced schema instead of a whole block. The feature keys
are matched case-insensitively against the discovered schema:

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-feature-blocks-dev `
  --id 93 `
  --blocks none `
  --drop-features DeepFormH2HStarts,DeepFormH2HWins `
  --seeds 43,44,45 `
  --resume `
  --output "$env:TEMP\deepform-confirm.json"
```

Use `--drop-one-block DeepForm` to train a separate candidate for each feature in the
block, dropping exactly that one feature and leaving every other baseline column in place.
Candidates are named `Drop<Feature>` and `--drop-one-features key1,key2` runs the same
thing for an explicit list. This is the sequential drop-one sweep; keep `--seeds` to a
single seed for a fast screen, or pass several seeds to get paired mean/SD per feature:

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-feature-blocks-dev `
  --id 93 `
  --blocks none `
  --drop-one-block DeepForm `
  --seeds 43 `
  --resume `
  --output "$env:TEMP\deepform-confirm.json"
```

Use `--permute-block DeepForm` (or `--permute-features key1,key2`) to train the baseline
once and score the dev rows after shuffling each requested feature's values in place.
This needs no retraining, and the `Permutations` section reports the dev race-log-loss
increase and the derived rank. Permutation mode uses only the first seed:

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-feature-blocks-dev `
  --id 93 `
  --blocks none `
  --seeds 43 `
  --permute-block DeepForm `
  --output "$env:TEMP\deepform-permute.json"
```

An optional LightGBM LambdaRank comparison uses the same split and encoded features:

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-lightgbm `
  --minimum-race-date 2017-01-01 `
  --max-races 30000 `
  --output "$env:TEMP\lightgbm.json"
```

The same LightGBM trainer is also available as an optional member of the persisted
ensemble (`Training:LightGbmEnsembleMember`, default `false`). It trains on the same
encoded matrix using graded finishing-position relevance labels (winner highest down
to the last finisher; binary winner labels for rows without a valid finish position),
is added only when its dev race log loss is within 0.10 of the best MLP
member, and its `.zip` model is stored beside the JSON artifact. The command above
remains the isolated benchmark. `--max-races` is a fast smoke test: it starts the rolling
feature state at the first selected race, so it is not comparable to a full-history
benchmark and should not be used to accept or reject the model.

To compare two saved artifacts on the same chronological dev/test rows and fit old/new/
market blend weights on dev:

```powershell
dotnet run --project HorseRacingML -c Release -- --blend-evaluate `
  --new-id 85 `
  --old-id 81 `
  --output "$env:TEMP\blend-81-85.json"
```

The report contains the individual models, the Brier/log-loss/race-log-loss-optimal
blends, a constrained blend that preserves the old model's dev top-1 accuracy, and a
temperature-scaled new model. Blend weights are frozen from dev and reported once on
test; the command does not modify the active artifact.

To sweep the pairwise ranking weight on dev only:

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-pairwise `
  --weights 0,0.02,0.05,0.1 `
  --seeds 42,43 `
  --output "$env:TEMP\pairwise-sweep.json"
```

The encoded dataset is built once and every candidate trains on the same chronological
train/dev split. It reports dev race LL, top-1/top-3, runner LL and Brier, and the
best weight by Brier and by runner LL subject to the reference top-1 constraint. It does
not retrain on test or persist an artifact.

To compare ensemble-combination rules for an existing artifact:

```powershell
dotnet run --project HorseRacingML -c Release -- --evaluate-ensemble-combination `
  --id 85 `
  --output "$env:TEMP\ensemble-combination-85.json"
```

It scores each member on the same dev/test rows and compares the live equal-geometric
mean with equal arithmetic, dev-fitted weighted arithmetic/geometric combinations and
each member alone. No retraining and no artifact changes.

To compare deployable calibration rules:

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-calibration `
  --id 85 `
  --output "$env:TEMP\calibration-85.json"
```

This fits global Platt scaling, market-rank-bucket Platt scaling and field-size-bucket
Platt scaling on dev, freezes the parameters, and reports the runner LL/Brier, race LL
and top-1/top-3 on test. No artifact is changed.

To apply the report's field-bucket parameters to an artifact and activate the calibrated
bytes:

```powershell
dotnet run --project HorseRacingML -c Release -- --apply-field-calibration `
  --id 85 `
  --report "$env:TEMP\calibration-85.json"
```

The runtime stores the buckets in `TrainedModel.FieldCalibration` and applies them after
the model/ensemble combination, renormalising within the race. A retrain does not
automatically re-fit the calibration; repeat the calibration/apply step after retraining
if the gain still holds on the new dev window.

Rank-bucket Platt parameters use the runner's no-vig market rank within the race
(`1`, `2`, `3`, ranks `4-6`, ranks `7+`). Apply them with:

```powershell
dotnet run --project HorseRacingML -c Release -- --apply-rank-calibration `
  --id 85 --report "$env:TEMP\calibration-85.json"
```

Model-rank buckets use the model's own probability ranking after base softening. Apply
them with:

```powershell
dotnet run --project HorseRacingML -c Release -- --apply-model-rank-calibration `
  --id 85 --report "$env:TEMP\calibration-85.json"
```

The runtime stores them in `TrainedModel.ModelRankBucketCalibration` and applies
calibration after base softening in the order
`FieldCalibration -> ModelRankBucketCalibration -> RankBucketCalibration ->
MarketProbabilityCalibration`, renormalising within the race after each stage. The
model-rank command clears market-rank buckets by default; pass `--keep-market-rank` to
stack both deliberately. Pass `--exponent <value>` to apply the model-rank buckets
refitted at that exponent from the report's `ProbabilityExponents` grid and set
`ProbabilityExponent` on the artifact atomically. The calibration report
also evaluates a finer Newton/IRLS rank fit (`RefinedRankBucketParameters`) and
sequential stacks (`RankThenMarketBucketParameters`, `FieldThenRankBucketParameters`,
`FieldThenRankThenMarketBucketParameters`) on the same frozen confirm window. The
`--apply-field-calibration`, `--apply-rank-calibration` and `--apply-market-calibration`
commands accept `--parameters <property>` to apply a named parameter array from the
report; apply stacked sets in runtime order (field, then rank, then market).

The same `--benchmark-calibration` report now also fits a context-dependent
model-vs-market log-linear blend (`p ∝ p_model^a · p_market^b`), with exponents
shrunk toward the global dev fit for field-size, market-entropy, race-type, surface
and class buckets, and reports frozen dev/test race LL, runner LL, Brier and top-k.
It also reports Benter-style explanatory power (pseudo-R² and market ΔR²), reliability
tables overall and conditioned on the model being above/below the market, and a
market-probability-band Platt calibration aimed at favourite-longshot residuals. The
report includes an **industry starting-price (SP) baseline** (`StartingPriceDev/Test`,
`StartingPrice*Information`) and **per-market-source breakdowns**
(`DevByMarketSource` / `TestByMarketSource`) for `Anchor`, `Live`, `OpeningFallback`
and `Unknown` rows, so you can see whether an apparent edge survives on the
live-equivalent anchored subset and against closing SP. See
[`docs/profitable-horse-racing-models.md`](docs/profitable-horse-racing-models.md)
for the literature summary and the full list of applied recommendations.

Run the benchmark first:

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-calibration `
  --id 85 --output "$env:TEMP\calibration-85.json"
```

Apply the report's market-band parameters to an artifact and activate the calibrated
bytes (kept separate from field-bucket calibration):

```powershell
dotnet run --project HorseRacingML -c Release -- --apply-market-calibration `
  --id 85 --report "$env:TEMP\calibration-85.json"
```

For a chronological out-of-fold stacker combining MLP, LightGBM, the no-vig market
probability and context features:

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-stacker `
  --id 173 --folds 4 --epochs 6 --output "$env:TEMP\stacker.json"
```

Both benchmarks are report-only: nothing is persisted or activated.

Applying calibration updates the active artifact, but the betting simulator replays a
cached snapshot of probabilities. Re-price that snapshot with the active model's field
buckets after applying calibration:

```powershell
dotnet run --project HorseRacingML -c Release -- --apply-simulator-calibration --id 92
```

This publishes a new snapshot keyed by the calibrated model hash; it does not retrain.
The snapshot records `PredictionsModelHash` and `CalibrationModelHash` separately. The
patcher refuses to apply a model's buckets to predictions from a different artifact (or
to a legacy snapshot whose prediction provenance is unknown); rebuild the snapshot from
the active model in that case. A retrained replica has no persisted artifact hash, so it
is intentionally treated as unversioned and cannot be calibrated in place.

The simulator also records Betfair SP and last-traded prices when they exist. When
`HasBetfairPrices` is true the default price source is `BetfairSp` (falling back to SP
for runners without an exchange price); use `LastTraded` for a more conservative
execution test. Import the Betfair historical data for the evaluation window first.

`MarketMovement`, `PriceData`, `TrainerForm`, `FormContext`, `DeepForm` and
`WeatherBalance` are part of the default schema because they add live-available form,
trainer, age and going signal. `RaceContext`, `TrackGeometry`, `Pace`, `Sectionals` and
`Breeding` remain enabled for their course/draw, pace and pedigree signal.
`MarketLiquidity` is now live-capable: the live upcoming-row builder fills the
`Betfair*` columns from the latest captured `MarketBookSnapshot`/`RunnerFlow` window
(T-60/30/15/5) and the explicit missing flags keep runners neutral before the first
capture. `Racecard` is also live-capable: BHA and HRI snapshots captured before the
scheduled off are matched to the live race by date/course/off time. `WeatherExtended`
also remains opt-in until its backfill is complete. The new opt-in blocks `MarketBook`,
`BookmakerOddsPanel` and `IndependentRatings` expose order-book, multi-bookmaker panel
and Timeform-style rating features without changing the default schema.

### Sectionals and breeding sources

The two previously blocked blocks now have a source:

| Block | Source | Coverage | Notes |
| --- | --- | --- | --- |
| `Sectionals` | [Racing TV results / RaceiQ](https://www.racingtv.com/results) | British races from March 2023; Irish races from January 2024 | Furlong-by-furlong times, finishing-speed percentage, in-running positions and RaceiQ pace percentiles. Free to view on racingtv.com. |
| `Breeding` | [Racing TV racecards and horse profiles](https://www.racingtv.com/racing) | Racecard archive from 2009 onward | Sire, dam and damsire for every declared runner. One racecard request covers the whole field. |

Both backfills use the public JSON endpoints behind racingtv.com. They are serialised
and rate-limited (`RacingTv:RequestDelayMs`, default 300 ms) and are resumable by date:

```powershell
# Furlong splits: March 2023 onward (GB), January 2024 onward (IRE).
dotnet run --project HorseRacingML -c Release -- --backfill-sectionals `
  --from 2023-03-01 --to 2026-12-31

# Sire/dam/damsire for historical runners.
dotnet run --project HorseRacingML -c Release -- --backfill-breeding `
  --from 2009-01-01 --to 2026-12-31
```

Use `--max-days 10` for a smoke test and `--force` to re-fetch races that already have
rows. Without `--force`, a race is treated as complete only when every finisher has a
sectional row, so rerunning the backfill also repairs races that were interrupted
mid-field; non-finishers legitimately have no splits. Racing TV publishes some meetings
with per-furlong pace categories but no timed splits, and those races are counted as
"without source data" rather than written as empty sectionals. The same jobs are
available as **Backfill Sectionals** and **Backfill Breeding** in the navigation bar.
Check progress with:

```powershell
dotnet run --project HorseRacingML -- --racingtv-status
```

The sectionals archive is much shorter than the result history. Train and benchmark
`Sectionals` from `2023-03-01`; earlier rows receive neutral values and an explicit
`SectionalHasHistory = 0` flag. `Breeding` can start from 2009, when the racecard archive
begins. Both blocks are enabled in the default configuration; run the backfills before
expecting them to add signal. On the live path, a runner with no stored pedigree
is looked up once through the Racing TV horse search/profile endpoints and the result is
cached in `HorsePedigree`; a failed lookup leaves the Breeding features neutral.

Racing TV's public racecard archive starts on **1 January 2009**; earlier racecards return
404. Sporting Life results pages go back to about 2005, but their horse profiles do not
carry sire/dam/damsire for pre-2009 runners, so they cannot fill that gap. A pre-2009
pedigree backfill needs a licensed source with historical coverage, such as The Racing API,
Weatherbys/Equineline or the Jockey Club's Thoroughbred Data Hub.

This is an unofficial, free public web API rather than a licensed bulk feed. Keep the
request rate conservative and check Racing TV's terms before commercial use. Paid
alternatives with explicit licences include Timeform sectional archives, Total
Performance Data (TPD) for tracking data and the official Weatherbys/Equineline
pedigree services.

### At The Races sectional gap fill

Racing TV is not the only free source. **At The Races** publishes the same TPD timing
data and covers British meetings that are missing from the RaceiQ archive. The importer
fills only missing rows; it never overwrites a Racing TV row:

```powershell
dotnet run --project HorseRacingML -c Release -- --backfill-atr-sectionals `
  --from 2023-03-01 --to 2026-11-18
```

ATR uses a JavaScript client challenge, so the job needs a visible Chrome session (a
window will open) and a persistent profile under
`%LOCALAPPDATA%\HorseRacingML\atr-chrome-profile`. The first run may spend up to a
minute solving the challenge. `--max-days 1` is a safe smoke test; `--force` re-examines
races that already have rows, but existing rows are still not overwritten. ATR opens the
results page once per date, then requests the timed splits and finish-speed tab for each
gap race using a same-origin `fetch()` in the already-authenticated page. ATR's tracking
feed is British-only, so Irish gaps remain the Racing TV backfill's responsibility.

ATR rate-limits aggressive backfills. Keep `RequestDelayMs` at 1000 ms or higher and
run **one ATR backfill at a time**; multiple browser sessions on the same IP will
eventually receive HTTP 429. The client backs off automatically on 429 using
`RateLimitBackoffSeconds` (doubling per retry) and permanently slows the request delay
for the rest of the run. If the results page itself is challenged repeatedly, wait a
few minutes before resuming; the job is resumable and skips races already inserted.

`FetchFinishSpeed` controls the extra tools request that carries ATR's exact per-horse
finishing-speed percentage. Leaving it at `true` gives the highest-fidelity feature;
set it to `false` to skip that request and compute the percentage from the split times
instead. This removes one request for every race with timed sectionals and is the main
speed/accuracy trade-off for a long historical backfill.

ATR has British sectionals back to 2018, but coverage before 2024 is only about 18–45%
of runners, so the default `AtTheRaces:BackfillFrom` matches the RaceiQ era. Set
`--from 2018-01-01` only if you deliberately want the older, sparse rows. The status
report below now prints the row count per `RunnerSectional.Source` so the Racing TV and
ATR contributions are visible.

Configuration:

```json
"AtTheRaces": {
  "BaseUrl": "https://www.attheraces.com",
  "RequestDelayMs": 1000,
  "ChallengeTimeoutSeconds": 120,
  "MaxRateLimitRetries": 3,
  "RateLimitBackoffSeconds": 60,
  "ResultsPageRetries": 1,
  "FetchFinishSpeed": true,
  "Headless": false,
  "BackfillFrom": "2023-03-01"
}
```

Leave `Headless` at `false`: ATR blocks headless Chrome. The browser is only used by the
backfill, not by live scoring or training.

### Price-data backfill

Sporting Life result pages expose official rating, prize money, headgear and medication.
The backfill updates existing `RunnerResult`/`Race` rows in place, so it is safe to rerun:

```powershell
dotnet run --project HorseRacingML -c Release -- --backfill-price-data `
  --from 2016-11-14 --to 2026-11-18 --parallelism 6
```

`Medication` is usually empty in the source; `OfficialRating`, `Purse` and `Headgear`
coverage improves as the backfill progresses. The same pass also fills
`OpeningFraction`, `TouchedHighFraction` and `TouchedLowFraction` from the complete
`betting.historical_odds` array on each result page.

To refresh only the market-movement columns (for example after changing the parser),
use the dedicated backfill:

```powershell
dotnet run --project HorseRacingML -c Release -- --backfill-market-movement `
  --from 2016-11-14 --to 2026-11-18 --parallelism 6
```

Both backfills are resumable and update existing rows in place; scrape the results for a
date first if it has no `RunnerResult` rows yet. The source's
`op`/`tchd` comment only carries one touched price; the JSON `historical_odds` array
carries the sequence of observed prices, which is what makes the high/range features
possible. Sporting Life's current results archive starts on **2016-11-14**; earlier
result rows have no full odds series. Rows with only one observed price keep
`TouchedHighFraction` null and the `MarketMoveHighMissing` flag makes that explicit.

### Betfair historical import

`MarketLiquidity` and the T-window price-path features need Betfair Exchange data.
You can download the free BASIC monthly archives directly with the built-in portal
downloader (it requires the Betfair credentials above, purchases only zero-cost BASIC
months, and imports each month in the same run):

```powershell
# Download and import filtered WIN/GB+IE months (zero-cost BASIC data).
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project HorseRacingML -c Release -- `
  --download-betfair-historical --from 2017-01-01 --to 2026-11-30 --filtered

# Download only, or keep the monthly tarballs under the download directory.
dotnet run --project HorseRacingML -c Release -- `
  --download-betfair-historical --from 2024-01-01 --to 2024-03-31 `
  --filtered --no-import --keep-archives
```

You can also download manually from the
[Betfair Historical Data site](https://historicdata.betfair.com/) and point
`--import-betfair-historical` at a file or directory. It reads the newline-delimited
JSON stream format directly, including `.tar.bz2`, `.bz2`, `.tar.gz` and individually
extracted `.json` files:

```powershell
# Inspect matches without writing to the database.
dotnet run --project HorseRacingML -c Release -- `
  --import-betfair-historical "C:\betfair\2024-01" --dry-run

# Import for real.
dotnet run --project HorseRacingML -c Release -- `
  --import-betfair-historical "C:\betfair\2024-01"
```

The importer supports `.json`, `.jsonl`, `.gz`, `.tar`, `.tar.gz`, `.bz2` and
`.tar.bz2`. Markets are matched to races by date, venue and scheduled off time (20-minute tolerance), and
runners by normalised horse name, so re-importing the same market is idempotent.
Import the Sporting Life results for the same dates first; Betfair markets with no
matching race are skipped. Only WIN markets are written, so an event download that
also contains PLACE markets cannot overwrite the win-market BSP/volume.

What the packages provide:

| Betfair package | Coverage | Fields used |
| --- | --- | --- |
| BASIC (free) | From April 2015 | Market definition, BSP, one-minute last traded price high/low/range and fixed T-60/30/15/5 last-traded snapshots |
| ADVANCED (paid) | From April 2015 | BASIC plus traded volume (summed into the market total) and best available-to-back/lay volume (read but not persisted) |
| PRO (paid) | From April 2015 | ADVANCED plus the full price ladder and projected SP (`spn`/`spf`) |

The importer writes `Race.BetfairMarketId`, `BetfairMarketName` and `BetfairTotalMatched`,
plus `RunnerResult.BetfairSelectionId`, `BetfairSP`, `BetfairPreOffHigh`, `BetfairPreOffLow`,
`BetfairLastTradedPrice`, `BetfairLastTradedT60`, `BetfairLastTradedT30`,
`BetfairLastTradedT15`, `BetfairLastTradedT5` and `BetfairProjectedSP`. Per-runner traded
volume and available-to-back/lay depth are not stored: traded volume is summed in memory
to derive the market total, while the available-depth fields are ignored. The T-window
columns are resolved from the BASIC one-minute tape and are updated with `COALESCE` on
re-import, so earlier values are preserved.

Betfair historical data starts in **April 2015**, so the exchange range/BSP/volume can be
filled for 2015-04 onward even where Sporting Life's bookmaker odds series is unavailable.
It does not provide the bookmaker `OpeningFraction`/`TouchedHighFraction` columns.

BSP is stored in `RunnerResult.BetfairSP` for evaluation and CLV work, but it is
deliberately **not** a model feature: BSP is only known at the off, so using it in a
pre-off prediction would leak the closing line. The pre-off liquidity and exchange
range columns are safe to use and are exposed through the `MarketLiquidity` block:

```json
"Training": {
  "FeatureBlocks": "Pace,MarketMovement,PriceData,RaceContext,TrackGeometry,Sectionals,Breeding,MarketLiquidity"
}
```

The historical import populates those columns for training and backtesting. The
live `listMarketBook` capture path now persists the same concept into
`MarketBookSnapshot` (and fills `RunnerFlow` with best three back/lay prices and
sizes, total matched, book percentages and projected SP when exposed) so the
`MarketLiquidity` block can be scored live. `BetfairHistoricalDataImporter` also
parses ADVANCED/PRO `batb`/`batl` (or `atb`/`atl`) ladders and writes T-60/30/15/5
runner snapshots to `MarketBookSnapshot`. The account used by this deployment has
no ADVANCED/Pro entitlement (`--probe-betfair-plans` reports Basic=true,
Advanced=false, Pro=false), so the historical ADVANCED/PRO `MarketBookSnapshot`
depth/volume rows still require a paid Betfair Historical Data subscription. The
free BASIC package is sufficient for the new `RunnerResult.BetfairLastTradedT*`
price-path columns and the default `MarketMovement` T-window features.

### Pre-1988 public-domain OCR staging (`Pre1988Ocr`)

There is no free structured bulk UK/Ireland result archive before 1988. The
`--scrape-pre1988` command instead targets **public-domain scanned racing calendars and
annuals** on Internet Archive (for example *The Racing Calendar* and *Ruff's Guide to the
Turf*):

```powershell
# Inspect one public-domain volume without writing staging rows.
dotnet run --project HorseRacingML -c Release -- --scrape-pre1988 `
  --from-year 1824 --to-year 1824 --max-items 1 --dry-run

# Parse all unrestricted OCR volumes in the default 1780..1987 year range.
dotnet run --project HorseRacingML -c Release -- --scrape-pre1988 `
  --from-year 1780 --to-year 1987 --max-items 200 --delay-ms 1500

# Parse an operator-supplied OCR text file (for example a locally digitised volume).
dotnet run --project HorseRacingML -c Release -- --scrape-pre1988 `
  --local-file "C:\ocr\racing-calendar-1824.txt" --year 1824 --dry-run
```

The scraper queries Internet Archive's public search/metadata APIs, downloads only
unrestricted `_djvu.txt` OCR files (metadata-flagged access-restricted/lending items are
skipped), caches raw text under `%LOCALAPPDATA%\HorseRacingML\pre-1988-ocr`, and applies a
conservative heuristic parser for meetings, dates, race titles, distances and runner details.

Results go only into isolated staging tables; nothing is inserted into `Race`,
`RunnerResult` or `Horse`, and there are **no odds columns**:

| Table | Contents |
| --- | --- |
| `Pre1988OcrSource` | Provider/identifier, title/year, source and OCR URLs, rights text, SHA-256 content hash, raw OCR text and parse timestamps |
| `Pre1988OcrRaceCandidate` | Sequence, guessed meeting and date, race title/distance, OCR line range, confidence and raw race excerpt |
| `Pre1988OcrRunnerCandidate` | Sequence, guessed horse/owner/jockey/age/weight/finish position, normalised horse name, raw OCR line and line number, confidence |

Re-running is resumable: cached OCR files are reused and each source's candidates are
replaced transactionally, so parser fixes apply without creating duplicate rows.

#### Cleaned layer (`--clean-pre1988`)

A deterministic cleaning pass builds a separate reviewable layer without modifying raw
staging rows or the modern schema:

```powershell
# Rebuild dbo.Pre1988CleanRace / dbo.Pre1988CleanRunner from staging
dotnet run --project HorseRacingML -c Release -- --clean-pre1988

# Report what would be kept/removed without writing
dotnet run --project HorseRacingML -c Release -- --clean-pre1988 --dry-run
```

The cleaner:
- excludes French calendars, the US racing calendar, history/stud-book scans and other
  non-UK/Ireland/non-result sources;
- normalises OCR titles (weekday/date prefixes, OCR colour/sex tokens, common
  `Hurdle`/`Race`/`Plate` OCR variants, condition tails) and rejects prose fragments;
- canonicalises meetings (`Ascot Heath`/`Royal Ascot` → `Ascot`) and accepts dates only
  when within one year of the source volume year (rejecting obvious OCR date errors);
- drops unnamed or OCR-gibberish runners, deduplicates repeated horse names inside a race,
  nulls finish positions outside 1–20 or duplicated within the same race, and requires at
  least two clean named runners plus one trusted finish position;
- removes near-duplicate races across different scans of the same meeting/date/title by
  comparing runner-name overlap, keeping the higher-quality version.

Cleaned rows live in `Pre1988CleanRace` and `Pre1988CleanRunner` with provenance
(`OcrRaceCandidateId` / `OcrRunnerCandidateId`), original titles/names, confidence and
`QualityTier`:

- **A** — dated, at least two trusted positions and no position conflict;
- **B** — valid date or clean positions, but partial (for example no date);
- **C** — undated and partial / position-conflict cases retained for review.

For model-like use prefer `QualityTier = 'A'` (or explicitly filter `MeetingDate IS NOT NULL`).
Because the source is OCR:
- names, jockeys, owners and finishing positions remain heuristic and can be wrong or missing;
- there are no stable horse/jockey/trainer IDs and no pre-off or starting-price odds;
- review the cleaned layer before any future promotion into modern tables, and verify
  each volume's public-domain/reuse status for your jurisdiction.

The default merge is deliberately not wired into training, feature engineering, simulator
snapshots or Day Report. The raw OCR/source provenance and confidence scores exist so a
later reviewed promotion process can be added safely.

#### Historical horse identity resolution

Because names like `Maid`, `Lady` and `Chance` recur across centuries, horse names are
**not** used as identities. `--clean-pre1988` now resolves synthetic identities into
`dbo.Pre1988HistoricalHorse` and stores the link on `Pre1988CleanRunner.HistoricalHorseId`.
Dated runs are clustered only when normalized name plus conservative constraints agree:
career span ≤ 12 years, owner continuity where present, age/birth-year compatibility, and
short gaps for missing-owner/age cases. Identities never link to modern `Horse` rows by
name. The clean run reports the number of identities and the identity table records owner,
first/last date, estimated birth year, starts and wins.

#### Pre-1988 A/B screening benchmark

```powershell
# Fast no-market proxy A/B on the most recent 30k priced races
dotnet run --project HorseRacingML -c Release -- --benchmark-pre1988-ab `
  --max-races 30000 --iterations 200 --seed 42 `
  --output "$env:TEMP\pre1988-ab.json"
```

This benchmark trains two LightGBM rankers on the **same chronological modern split**:

- **baseline:** modern training races only;
- **treatment:** dated pre-1988 clean races with a parsed winner and ≥2 runners added to
  the training split only.

Dev/test races are identical modern priced races and are never taken from pre-1988. It
uses a common no-market feature set (resolved historical horse form, age/weight, field
size, race type/surface, distance and top-course indicators) because pre-1988 has no
odds; it is a screening proxy, not a replacement for the full MLP benchmark. It never
writes `Race`/`RunnerResult`, model artifacts or the active model. Reports include paired
test race-log-loss delta with a bootstrap 95% confidence interval.

#### Normal MLP A/B (`--benchmark-pre1988-mlp-ab`)

For a direct check on the production TensorFlow/RaceSoftmax MLP path (rather than the
LightGBM screening proxy):

```powershell
dotnet run --project HorseRacingML -c Release -- --benchmark-pre1988-mlp-ab `
  --max-races 10000 --epochs 3 --seed 42 `
  --output "$env:LOCALAPPDATA\HorseRacingML\experiments\pre1988-ab\pre1988-mlp-ab.json"
```

This runs the normal `HyperparameterTrainer` feature engineering and model objective with
the active `MLParameters` feature blocks on a reduced chronological sample. Dated
pre-1988 winner races with resolved synthetic identities are temporarily materialised as
`Source='Pre1988MLPAB'` rows only for the treatment arm's feature-engineering pass, then
removed before training; dev/test remain the same modern priced races. The command
tracks inserted IDs in `dbo.Pre1988MlpAbMap` and always cleans up, including after a
failed run. It is a reduced-sample screening A/B (few epochs, modern target subset), not
a replacement for a multi-seed full-history production retrain, and it never persists an
artifact or activates a model.

### Live order-book, multi-bookmaker odds and ratings capture

The new capture commands are resumable and report-only (they never click bet
buttons):

```powershell
# Live Betfair order book at T-60/30/15/5 for today's race tabs
dotnet run --project HorseRacingML -c Release -- --capture-betfair-books

# Multi-bookmaker odds panel + Timeform stars/1-2-3 ratings (Sporting Life)
dotnet run --project HorseRacingML -c Release -- --sync-odds-panel

# Check which Betfair Historical Data plans the account can access (read-only)
dotnet run --project HorseRacingML -c Release -- --probe-betfair-plans

# Irish racecards, going and IHRB ground reports (prospective capture)
dotnet run --project HorseRacingML -c Release -- --sync-hri-racecards `
  --from 2026-12-20 --to 2026-12-27
```

The hosted schedulers `OddsPanelCapture`, `HriRacecardCapture` and the existing
`RacecardCapture` run when the web app is started, using the same T-window
settings in `appsettings.json`. `BetfairBookCapture` is disabled by default
because it uses the shared Betfair browser session and opens a tab for every
race; set `BetfairBookCapture:Enabled=true` if you want it to run (it is also
skipped for 12 hours after a manual bet-slip prefill). The live
`--probe-betfair-book` command is a diagnostic that writes the current row/header
DOM to `%LOCALAPPDATA%\HorseRacingML\probes` without exposing credentials.

Storage added by migration `020`/`021`/`022`:

* `RunnerResult.BetfairLastTradedT60/T30/T15/T5`: fixed-window pre-off last-traded
  prices populated by the BASIC historical importer and used by the T-window
  `MarketMovement` features (migration `022`).
* `RunnerFlow`: best three back/lay sizes, total matched, projected SP, last traded
  price and back/lay book percentages.
* `MarketBookSnapshot`: timestamped runner-level exchange book snapshots for live
  and historical ADVANCED/PRO imports (`Source`, `MarketId`, `RaceId`, fixture keys,
  prices/sizes, traded volume, matched total, projected SP and ladder JSON).
* `BookmakerOddsSnapshot`: one row per race/runner/bookmaker/version (content-hash
  deduped, preserving the move timeline).
* `RunnerRatingSnapshot`: Timeform stars/1-2-3 snapshots and imported external
  ratings/speed figures.
* `RunnerTrackingData`: licensed GPS/tracking export fields (ground loss, wide trip,
  stride/speed metrics).

Licensed exports that are not available from a public API can be imported into those
tables with `--import-external-ratings <csv>` / `--import-tracking-data <csv>` (see
`Data/ExternalDataCsvImporter.cs` for accepted columns). Without a licensed export or
API key, no Timeform/Racing Post/Topspeed historical archive or TPD/Trakus tracking
feed is obtained automatically.

### Weather-extended backfill

```powershell
dotnet run --project HorseRacingML -c Release -- --backfill-weather `
  --from 2015-01-01 --to 2026-12-31
```

The free Open-Meteo tier is quota-limited; a 429 stops the run cleanly and the same
command resumes later. Weather normals are computed from the stored daily history, so
they improve as the backfill fills in past years.

`Weather:UseForecastArchive` (default `true`) upgrades dates from
`Weather:ForecastArchiveFrom` (default `2022-01-01`) to the Open-Meteo Historical
Forecast API, so historical training uses archived operational forecast runs instead
of ERA5 reanalysis and matches the live forecast product. `--refresh-weather` adds
the extended fields (wind direction, humidity/dew point, soil moisture, rain hours,
frost days and anomalies) and is resumable; `--populate-weather-features` rebuilds
the per-race feature rows from `CourseWeatherDaily` without API calls.

### Irish official conditions

The HRI/IHRB ingestion captures upcoming Irish racecards and the ground-report
page into the shared `RacecardSnapshot`/`CourseConditionSnapshot` tables with
`Source='HRI'`/`'IHRB'`, including going text, watering, rails/stalls notes,
inspection notes and abandonment flags. `HriRacecardCapture` runs periodically in
the web app; `--sync-hri-racecards --ground-reports-only` refreshes just conditions.

### Closing-line value

Once `RunnerFlow` contains pre-off snapshots and bets have been placed:

```powershell
dotnet run --project HorseRacingML -- --clv-report
```

Positive CLV means the bet price was better than the last recorded pre-off price. The
same data is needed before live `MarketMovement` drift features can be evaluated.

### Market snapshot scheduler

`Betting:EnableSnapshotScheduler` (default `false`) starts a background timer that
queues the dedicated report-only `MarketSnapshot` job every `SnapshotIntervalMinutes`
between `SnapshotStartHour` and `SnapshotEndHour`. The scan records `RunnerFlow`
snapshots and reports value candidates but never clicks Betfair bet buttons.

Real bet placement is a separate `AutomateBets` job path and additionally requires the
explicit `Betting:AllowAutomatedBetExecution=true` opt-in (default `false`). Without it
the job fails before opening the browser with a message explaining how to enable it.
Enable bet execution only when you intend the app to place real money bets; enabling
the snapshot scheduler alone never places bets.

### Manual Betfair bet-slip prefill

Inside the Day Report's **passed filter** modal, each race and runner has **Back** and
**Lay** prefills buttons (one race at a time), including when the active filter is a
portfolio/union filter. Each race also has **All Back** / **All Lay** buttons that add every
qualifying runner for that side in the race to the bet slip; the total back stake or lay
liability is capped sequentially by the available balance. For a back bet it fills the
minimum back odds required to satisfy the active filter's value thresholds; for a lay bet it
fills the maximum lay odds that still satisfies them (calculated from the runner's AI
probability, filter min edge, commission, slippage and Min/Max odds, rounded up/down to a
valid Betfair odds tick). The stake is £1 capped at the available balance; for lay bets the
backer's stake is capped so the liability fits the available balance. It opens the market
directly in the bot's Betfair Chrome window, adds the selection(s) to the bet slip and
leaves it open for you to review and submit yourself. Runners where no odds can satisfy the
thresholds for a side show no button for that side. While a manual bet slip is active
(12 hours after a prefill click) background Betfair book capture is skipped so it does not
reopen every race tab over it.
It never clicks Place bet/confirm and does not require `AllowAutomatedBetExecution`.
Nothing is recorded as a placed bet.
