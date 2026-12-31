using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.ML;
using HorseRacingML.Models;
using Microsoft.Extensions.Configuration;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Support.UI;
using SeleniumExtras.WaitHelpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Owns the single Betfair Selenium driver. Registered as a singleton,
    /// so every public entry point is serialised through the gate (one
    /// ChromeDriver cannot serve concurrent calls) and the driver is
    /// created lazily on first use: resolving the service no longer launches
    /// Chrome or throws when credentials are missing -- that failure surfaces
    /// at the point of use with the same guidance message.
    /// </summary>
    public class BetfairNavigationService : IDisposable
    {
        private readonly string _username;
        private readonly string _password;
        private readonly string? _downloadDirectory;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _driverLock = new();
        private IWebDriver? _driver;
        private readonly decimal _configuredBankroll;
        private decimal _bankroll;
        private readonly decimal? _maxKellyFraction;
        private readonly decimal _kellyMultiplier;
        private readonly decimal _commissionRate;
        private readonly bool _allowAutomatedBetExecution;
        private readonly string _modelDirectory;
        private static readonly Regex NonNumericCharactersRegex = new("[^0-9.,-]", RegexOptions.Compiled);

        public BetfairNavigationService(IConfiguration config, string? downloadDirectory = null)
        {
            _username = config["Betfair:Username"] ?? string.Empty;
            _password = config["Betfair:Password"] ?? string.Empty;
            _downloadDirectory = downloadDirectory;

            var betting = BettingOptions.Bind(config);
            var training = TrainingOptions.Bind(config);
            _configuredBankroll = betting.Bankroll;
            _bankroll = _configuredBankroll;
            _maxKellyFraction = betting.MaxKellyFraction;
            _kellyMultiplier = Math.Clamp(betting.KellyMultiplier, 0m, 1m);
            _commissionRate = Math.Clamp(betting.CommissionRate, 0m, 1m);
            _allowAutomatedBetExecution = betting.AllowAutomatedBetExecution;
            _modelDirectory = ModelArtifactStore.ResolveDirectory(training.ModelDirectory);
        }

        /// <summary>
        /// Real-money bet clicks require the explicit
        /// Betting:AllowAutomatedBetExecution opt-in. Report-only scans never
        /// call this guard.
        /// </summary>
        internal static void EnsureAutomatedBetExecutionAllowed(bool allowed)
        {
            if (!allowed)
            {
                throw new InvalidOperationException(
                    "Automated bet execution is disabled. Set Betting:AllowAutomatedBetExecution=true " +
                    "to allow a job to click Betfair bet buttons.");
            }
        }

        private IWebDriver EnsureDriver()
        {
            if (_driver is not null)
            {
                return _driver;
            }

            lock (_driverLock)
            {
                if (_driver is not null)
                {
                    return _driver;
                }

                if (string.IsNullOrWhiteSpace(_username) || string.IsNullOrWhiteSpace(_password))
                {
                    throw new InvalidOperationException(
                        "Betfair credentials are not configured. Set them with user secrets " +
                        "(dotnet user-secrets set \"Betfair:Username\" \"...\" --project HorseRacingML) " +
                        "or with the Betfair__Username and Betfair__Password environment variables.");
                }

                var options = new ChromeOptions();
                options.AddArguments(
                    "--disable-extensions",
                    "--blink-settings=imagesEnabled=false",
                    "--disable-gpu",
                    "--no-sandbox",
                    "--disable-dev-shm-usage");

                if (!string.IsNullOrWhiteSpace(_downloadDirectory))
                {
                    Directory.CreateDirectory(_downloadDirectory);
                    options.AddUserProfilePreference("download.default_directory", _downloadDirectory);
                    options.AddUserProfilePreference("download.prompt_for_download", false);
                    options.AddUserProfilePreference("download.directory_upgrade", true);
                    options.AddUserProfilePreference("safebrowsing.enabled", true);
                }

                _driver = new ChromeDriver(options);
                return _driver;
            }
        }

        public IWebDriver Driver => EnsureDriver();

        private BetfairMarketScraper CreateScraper(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            decimal bankroll,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots,
            SimulatorFilterRequest? preFilter = null)
        {
            return new BetfairMarketScraper(
                repo,
                trainer,
                bankroll,
                _maxKellyFraction,
                _commissionRate,
                _modelDirectory,
                bhaSnapshots,
                preFilter,
                _kellyMultiplier);
        }

        /// <summary>
        /// Report-only scan of the currently open race tabs. Never clicks bet
        /// buttons; RunnerFlow snapshots are still persisted.
        /// </summary>
        public IReadOnlyList<BetRecommendation> ScanOpenRaceTabs(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots = null,
            CancellationToken cancellationToken = default)
        {
            // Serialised with Login/open-tabs: one driver, one caller at a time.
            _gate.Wait(cancellationToken);
            try
            {
                return ScrapeOpenRaceTabsCore(
                    repo,
                    trainer,
                    bhaSnapshots,
                    executeBets: false,
                    cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        private IReadOnlyList<BetRecommendation> ScrapeOpenRaceTabsCore(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots,
            bool executeBets,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var driver = Driver;
            string? baseHandle = null;
            try
            {
                baseHandle = driver.CurrentWindowHandle;
            }
            catch
            {
                // Best effort: tab cleanup is still attempted with the first handle.
            }

            try
            {
                var bankroll = GetEffectiveBankroll();
                var scraper = CreateScraper(repo, trainer, bankroll, bhaSnapshots);
                return executeBets
                    ? scraper.PlaceBackBets(driver, cancellationToken)
                    : scraper.ScanOpenRaceTabs(driver, cancellationToken);
            }
            finally
            {
                CloseAllTabsExcept(driver, baseHandle);
            }
        }

        /// <summary>
        /// Login, open the meetings and run a report-only scan under one gate
        /// acquisition so a background job cannot interleave tabs between the
        /// steps. No bet buttons are clicked.
        /// </summary>
        public async Task<IReadOnlyList<BetRecommendation>> LoginAndScanOpenRaceTabsAsync(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots = null,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await LoginCoreAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await OpenHorseRaceMeetingsInNewTabsCoreAsync().ConfigureAwait(false);
                return ScrapeOpenRaceTabsCore(
                    repo,
                    trainer,
                    bhaSnapshots,
                    executeBets: false,
                    cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Login, open the meetings and place Back-All bets for qualifying
        /// runners. Requires the explicit Betting:AllowAutomatedBetExecution
        /// opt-in; throws before touching the browser when it is disabled.
        /// </summary>
        public async Task<IReadOnlyList<BetRecommendation>> LoginAndPlaceBackBetsAsync(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots = null,
            CancellationToken cancellationToken = default)
        {
            EnsureAutomatedBetExecutionAllowed(_allowAutomatedBetExecution);
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await LoginCoreAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await OpenHorseRaceMeetingsInNewTabsCoreAsync().ConfigureAwait(false);
                return ScrapeOpenRaceTabsCore(
                    repo,
                    trainer,
                    bhaSnapshots,
                    executeBets: true,
                    cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        private static void CloseAllTabsExcept(IWebDriver driver, string? keepHandle)
        {
            try
            {
                var handles = driver.WindowHandles.ToList();
                if (handles.Count <= 1)
                {
                    return;
                }

                if (string.IsNullOrWhiteSpace(keepHandle) || !handles.Contains(keepHandle))
                {
                    keepHandle = handles[0];
                }

                foreach (var handle in handles)
                {
                    if (string.Equals(handle, keepHandle, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    try
                    {
                        driver.SwitchTo().Window(handle);
                        driver.Close();
                    }
                    catch
                    {
                        // Window may already be gone; keep cleaning the rest.
                    }
                }

                driver.SwitchTo().Window(keepHandle);
            }
            catch
            {
                // Tab cleanup must never fail the scrape.
            }
        }

        private decimal GetEffectiveBankroll()
        {
            var refreshed = TryRefreshBankrollFromPage(timeoutSeconds: 4);
            if (refreshed.HasValue && refreshed.Value > 0m)
            {
                _bankroll = refreshed.Value;
            }

            if (_bankroll <= 0m)
            {
                _bankroll = _configuredBankroll;
            }

            return _bankroll;
        }

        private decimal? TryRefreshBankrollFromPage(int timeoutSeconds = 3)
        {
            // Betfair's current Exchange Plus header loads the balance from
            // its wallet-service API rather than a stable DOM element. Read
            // that endpoint through the authenticated browser session first.
            var walletBalance = TryReadBalanceViaWalletApi(Driver);
            if (walletBalance.HasValue && walletBalance.Value >= 0m)
            {
                return walletBalance.Value;
            }

            string? balanceCandidate = null;
            var wait = new WebDriverWait(Driver, TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)))
            {
                PollingInterval = TimeSpan.FromMilliseconds(400)
            };

            var strategies = new Func<IWebDriver, IWebElement?>[]
            {
                drv => FindDisplayedElement(drv, By.XPath("/html/body/ui-view/div/div/div[1]/div[1]/div/bf-ssc-header/div/div/div/div/div/table/tbody/tr/td[4]/div/div/div/form/div[3]/div[1]/table/tbody/tr[1]/td[2]")),
                drv => FindDisplayedElement(drv, By.CssSelector("#ssc-wallet-balance-value")),
                drv => FindDisplayedElement(drv, By.CssSelector("#header_wallet_balance")),
                drv => FindDisplayedElement(drv, By.CssSelector("span.ssc-wallet__balance-value")),
                drv => FindDisplayedElement(drv, By.CssSelector("[data-testid='balance']")),
                drv => FindDisplayedElement(drv, By.CssSelector("[data-testid='wallet-balance']")),
                drv => FindDisplayedElement(drv, By.CssSelector("[data-testid='account-balance']")),
                drv => FindDisplayedElement(drv, By.CssSelector("[data-testid='accountFunds']")),
                drv => FindDisplayedElement(drv, By.CssSelector("[data-testid*='balance']")),
                drv => FindDisplayedElement(drv, By.CssSelector("bf-ssc-header [class*='balance'], bf-ssc-header [id*='balance']")),
                drv => FindDisplayedElement(drv, By.CssSelector("bf-ssc-header [class*='wallet'], bf-ssc-header [id*='wallet']")),
                drv => FindDisplayedElement(drv, By.CssSelector("[class*='balance-value'], [class*='wallet__balance'], [class*='account-balance']"))
            };

            IReadOnlyList<string>? lastCandidates = null;
            try
            {
                balanceCandidate = wait.Until(driver =>
                {
                    foreach (var strategy in strategies)
                    {
                        try
                        {
                            var candidate = strategy(driver);
                            var text = ReadBalanceText(candidate);
                            if (TryParseBalanceCandidate(text, out _))
                            {
                                return text;
                            }
                        }
                        catch (StaleElementReferenceException)
                        {
                            // Keep polling; header elements re-render on login.
                        }
                    }

                    lastCandidates = ReadBalanceCandidatesViaScript(driver);
                    foreach (var candidate in lastCandidates)
                    {
                        if (TryParseBalanceCandidate(candidate, out _))
                        {
                            return candidate;
                        }
                    }

                    return null;
                });
            }
            catch (WebDriverTimeoutException)
            {
                // Balance not present on this page layout; callers keep the
                // last parsed main-account balance or configured fallback.
                if (lastCandidates is { Count: > 0 })
                {
                    Console.Error.WriteLine(
                        $"[Betfair] Balance parser candidate(s) did not match: {string.Join(" | ", lastCandidates.Take(8))}");
                }
            }

            if (TryParseBalanceCandidate(balanceCandidate, out var value) && value >= 0m)
            {
                return value;
            }

            return null;
        }

        private static decimal? TryReadBalanceViaWalletApi(IWebDriver driver)
        {
            try
            {
                driver.Manage().Timeouts().AsynchronousJavaScript = TimeSpan.FromSeconds(8);
                var result = ((IJavaScriptExecutor)driver).ExecuteAsyncScript(@"
                    const done = arguments[arguments.length - 1];
                    (async () => {
                        const urls = [];
                        const addUrl = url => {
                            if (!url || typeof url !== 'string') return;
                            if (urls.includes(url)) return;
                            urls.push(url);
                        };
                        try {
                            for (const entry of performance.getEntriesByType('resource')) {
                                if (entry && /wallet/i.test(entry.name || '')) addUrl(entry.name);
                            }
                        } catch (e) { }
                        const walletNames = 'MAIN,EXCHANGE_BONUS_CASH';
                        const encodedNames = encodeURIComponent(walletNames);
                        for (const host of ['https://was.betfair.com', 'https://www.betfair.com']) {
                            addUrl(host + '/wallet-service/v3.0/wallets?walletNames=' + encodedNames + '&alt=json');
                            addUrl(host + '/wallet-service/v3.0/wallets?walletNames=MAIN&alt=json');
                            addUrl(host + '/wallet-service/v3.0/wallets?walletNames=' + encodeURIComponent('[MAIN]') + '&alt=json');
                        }

                        const extractWallet = data => {
                            const found = [];
                            const visit = node => {
                                if (!node || typeof node !== 'object') return;
                                if (Array.isArray(node)) {
                                    for (const item of node) visit(item);
                                    return;
                                }
                                const walletName = String(node.walletName || node.wallet || node.name || '').toUpperCase();
                                const details = node.details && typeof node.details === 'object' ? node.details : node;
                                const raw = details.availabletobet != null ? details.availabletobet
                                    : (details.availableToBet != null ? details.availableToBet
                                    : (details.amount != null ? details.amount : node.amount));
                                if (walletName && raw != null) {
                                    const value = parseFloat(String(raw).replace(/,/g, ''));
                                    if (Number.isFinite(value) && value >= 0) {
                                        found.push({ name: walletName, value });
                                    }
                                }
                                for (const key of Object.keys(node)) {
                                    if (key === 'details') continue;
                                    const child = node[key];
                                    if (child && typeof child === 'object') visit(child);
                                }
                            };
                            visit(data);
                            const main = found.find(item => item.name === 'MAIN');
                            if (main) return main.value;
                            const total = found.find(item => item.name === 'TOTAL');
                            if (total) return total.value;
                            return null;
                        };

                        for (const url of urls.slice(0, 8)) {
                            try {
                                const response = await fetch(url, {
                                    method: 'GET',
                                    credentials: 'include',
                                    headers: { 'Accept': 'application/json' }
                                });
                                if (!response.ok) continue;
                                const text = await response.text();
                                let data;
                                try { data = JSON.parse(text); } catch (e) { continue; }
                                const value = extractWallet(data);
                                if (value != null) {
                                    done(String(value));
                                    return;
                                }
                            } catch (e) { }
                        }
                        done('');
                    })().catch(() => done(''));
                ");
                var text = result?.ToString();
                return TryParseCurrency(text, out var value) ? value : null;
            }
            catch
            {
                return null;
            }
        }

        private static string? ReadBalanceText(IWebElement? element)
        {
            if (element is null)
            {
                return null;
            }

            try
            {
                var text = element.Text;
                if (string.IsNullOrWhiteSpace(text))
                {
                    text = element.GetAttribute("textContent");
                }

                if (string.IsNullOrWhiteSpace(text))
                {
                    text = element.GetAttribute("value");
                }

                return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
            }
            catch (StaleElementReferenceException)
            {
                return null;
            }
        }

        private static IReadOnlyList<string> ReadBalanceCandidatesViaScript(IWebDriver driver)
        {
            var candidates = new List<string>();
            try
            {
                var result = ((IJavaScriptExecutor)driver).ExecuteScript(@"
                    const out = [];
                    const seen = new Set();
                    const add = (kind, raw) => {
                        if (!raw) return;
                        let text = String(raw).replace(/\s+/g, ' ').trim();
                        if (!text || text.length < 2 || text.length > 180) return;
                        if (!/[0-9]/.test(text)) return;
                        const key = kind + '|' + text;
                        if (seen.has(key)) return;
                        seen.add(key);
                        out.push(key);
                    };
                    const read = el => {
                        if (!el) return '';
                        const tag = (el.tagName || '').toLowerCase();
                        if (tag === 'input' || tag === 'textarea') {
                            return el.value || el.getAttribute('value') || '';
                        }
                        return el.innerText || el.textContent || '';
                    };
                    const attrs = el => {
                        if (!el || !el.getAttribute) return '';
                        return [
                            el.id, el.className,
                            el.getAttribute('data-testid'),
                            el.getAttribute('data-qa'),
                            el.getAttribute('name'),
                            el.getAttribute('aria-label'),
                            el.getAttribute('title')
                        ].filter(Boolean).join(' ').toLowerCase();
                    };
                    const currencyPattern = /(?:£|€|\$)\s*\d|\d[\d,]*(?:\.\d+)?\s*(?:GBP|EUR|USD)/i;
                    const numericOnlyPattern = /^(?:\d{1,3}(?:,\d{3})*|\d+)\.\d{2}$/;
                    const exactContext = /balance|wallet|funds|account/i;
                    const looseContext = /balanc|wallet|funds|available|account/i;
                    const visitedRoots = new Set();
                    const scan = root => {
                        if (!root || visitedRoots.has(root)) return;
                        visitedRoots.add(root);
                        if (root.shadowRoot) scan(root.shadowRoot);
                        let nodes;
                        try { nodes = root.querySelectorAll('*'); } catch (e) { return; }
                        for (const el of nodes) {
                            if (el.shadowRoot) scan(el.shadowRoot);
                            const raw = read(el);
                            const text = raw ? String(raw).replace(/\s+/g, ' ').trim() : '';
                            const meta = attrs(el);
                            const metaExact = exactContext.test(meta);
                            const metaContext = looseContext.test(meta + ' ' + text.toLowerCase());
                            if (metaExact && text && /[0-9]/.test(text) && text.length <= 80) {
                                add(0, text);
                            }
                            if (metaExact && el.getAttribute) {
                                for (const name of ['value', 'data-balance', 'data-value', 'aria-label', 'title']) {
                                    const value = el.getAttribute(name);
                                    if (value) add(0, value);
                                }
                            }
                            if (metaContext && text && /[0-9]/.test(text) && text.length <= 120 &&
                                (currencyPattern.test(text) || looseContext.test(meta + ' ' + text))) {
                                add(1, text);
                            }
                            if (text && text.length <= 40 && currencyPattern.test(text)) {
                                add(2, text);
                            }

                            // Balance may be rendered as a separate numeric element
                            // inside a labelled parent, e.g. <span>£</span><span>123.45</span>.
                            if (text && text.length <= 24 && /^\d[\d,]*(?:\.\d+)?$/.test(text)) {
                                let ancestorAttrs = '';
                                let ancestorText = '';
                                let current = el;
                                for (let depth = 0; depth < 4 && current; depth++, current = current.parentElement) {
                                    ancestorAttrs += ' ' + attrs(current);
                                    if (depth < 2 && current.innerText) {
                                        ancestorText += ' ' + String(current.innerText).slice(0, 200);
                                    }
                                }
                                const lowerAttrs = ancestorAttrs.toLowerCase();
                                const lowerText = ancestorText.toLowerCase();
                                if (/balance|wallet|funds/.test(lowerAttrs) ||
                                    ((numericOnlyPattern.test(text) || /[.,]\d{2}$/.test(text) || /^[0-9]+$/.test(text)) &&
                                     /balance|wallet|funds/.test(lowerAttrs + ' ' + lowerText))) {
                                    add(1, text);
                                }
                            }
                        }
                    };
                    scan(document);
                    const header = document.querySelector('bf-ssc-header, bf-navigation-lhm, header');
                    if (header) {
                        const lines = ((header.innerText || header.textContent || '') + '')
                            .split(/\r?\n+/)
                            .map(x => x.trim())
                            .filter(Boolean);
                        for (const line of lines) {
                            if (line.length <= 80 && /[0-9]/.test(line)) {
                                if (/balanc|wallet|funds|available|account/i.test(line) || currencyPattern.test(line)) {
                                    add(0, line);
                                }
                            }
                        }
                    }
                    // Final fallback: labelled balance lines elsewhere on the page.
                    const bodyText = (document.body && (document.body.innerText || document.body.textContent)) || '';
                    for (const line of String(bodyText).split(/\r?\n+/)) {
                        const trimmed = line.trim();
                        if (trimmed.length > 80 || !/[0-9]/.test(trimmed)) continue;
                        if (/balance|wallet|funds|available/i.test(trimmed) && !/bonus|free bet|promo/i.test(trimmed)) {
                            add(1, trimmed);
                        }
                    }
                    return out.slice(0, 120);
                ");

                if (result is System.Collections.IEnumerable enumerable && result is not string)
                {
                    foreach (var item in enumerable)
                    {
                        var text = item?.ToString();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            candidates.Add(text);
                        }
                    }
                }
            }
            catch
            {
                // Fall back to the direct selectors when script execution fails.
            }

            return candidates;
        }

        private static IWebElement? FindDisplayedElement(IWebDriver driver, By by)
        {
            try
            {
                var element = driver.FindElement(by);
                return element.Displayed ? element : null;
            }
            catch (NoSuchElementException)
            {
                return null;
            }
        }

        internal static bool TryParseBalanceCandidate(string? raw, out decimal value)
        {
            value = 0m;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            var text = raw.Trim();
            int pipe = text.IndexOf('|');
            if (pipe >= 0 && pipe <= 1 && int.TryParse(text[..pipe], out _))
            {
                text = text[(pipe + 1)..].Trim();
            }

            return TryParseCurrency(text, out value);
        }

        internal static bool TryParseCurrency(string? text, out decimal value)
        {
            value = 0m;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var trimmed = text.Trim();
            var cultures = new[]
            {
                CultureInfo.GetCultureInfo("en-GB"),
                CultureInfo.InvariantCulture
            };

            foreach (var culture in cultures)
            {
                if (decimal.TryParse(trimmed, NumberStyles.Currency | NumberStyles.AllowThousands, culture, out value) &&
                    value >= 0m)
                {
                    return true;
                }
            }

            // Balance widgets frequently include surrounding labels such as
            // "Available balance: £1,234.56" or "1,234.56 GBP".
            var currencyMatch = Regex.Match(
                trimmed,
                @"(?:£|€|\$)\s*(?<amount>\d{1,3}(?:,\d{3})*(?:\.\d+)?|\d+(?:\.\d+)?)|(?<amount>\d{1,3}(?:,\d{3})*(?:\.\d+)?|\d+(?:\.\d+)?)\s*(?:GBP|EUR|USD)",
                RegexOptions.IgnoreCase);
            var amountText = currencyMatch.Success
                ? currencyMatch.Groups["amount"].Value
                : Regex.Match(
                    trimmed,
                    @"(?<amount>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)").Groups["amount"].Value;
            if (!string.IsNullOrWhiteSpace(amountText))
            {
                var normalized = amountText.Replace(",", string.Empty);
                if (decimal.TryParse(
                        normalized,
                        NumberStyles.Number | NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture,
                        out value) &&
                    value >= 0m)
                {
                    return true;
                }
            }

            var sanitized = NonNumericCharactersRegex.Replace(trimmed, string.Empty);
            sanitized = sanitized.Replace(",", string.Empty);
            return decimal.TryParse(
                sanitized,
                NumberStyles.Number | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out value) &&
                value >= 0m;
        }

        public async Task LoginAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await LoginCoreAsync();
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Logs in if needed, opens the current horse-racing meetings/races in
        /// tabs and leaves them open for the caller to scrape. Serialised with
        /// the other navigation entry points.
        /// </summary>
        public async Task LoginAndOpenRaceTabsAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await LoginCoreAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                await OpenHorseRaceMeetingsInNewTabsCoreAsync().ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        public void CloseRaceTabs(string? keepHandle = null)
        {
            _gate.Wait();
            try
            {
                CloseAllTabsExcept(Driver, keepHandle ?? Driver.CurrentWindowHandle);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Logs in, opens today's race tabs and invokes <paramref name="action"/>
        /// while holding the navigation gate. Race tabs are closed afterwards.
        /// </summary>
        public async Task<T> LoginOpenRaceTabsAndRunAsync<T>(
            Func<IWebDriver, T> action,
            CancellationToken cancellationToken = default)
        {
            if (action is null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            string? baseHandle = null;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await LoginCoreAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    baseHandle = Driver.CurrentWindowHandle;
                }
                catch
                {
                    baseHandle = null;
                }
                await OpenHorseRaceMeetingsInNewTabsCoreAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return action(Driver);
            }
            finally
            {
                try
                {
                    CloseAllTabsExcept(Driver, baseHandle);
                }
                catch
                {
                    // Tab cleanup must not mask the capture result.
                }
                _gate.Release();
            }
        }

        private async Task LoginCoreAsync()
        {
            Driver.Navigate().GoToUrl("https://www.betfair.com/exchange/plus/");

            var wait = new WebDriverWait(Driver, TimeSpan.FromSeconds(45));

            try
            {
                var cookie = wait.Until(ExpectedConditions.ElementToBeClickable(By.Id("onetrust-accept-btn-handler")));
                try
                {
                    cookie.Click();
                }
                catch (ElementClickInterceptedException)
                {
                    ((IJavaScriptExecutor)Driver).ExecuteScript("arguments[0].click();", cookie);
                }
            }
            catch (WebDriverTimeoutException)
            {
                // The cookie banner does not always appear.
            }

            bool IsLoggedIn() =>
                Driver.Url.Contains("loginStatus=SUCCESS", StringComparison.OrdinalIgnoreCase) ||
                Driver.PageSource.Contains("My Account", StringComparison.OrdinalIgnoreCase);

            if (!IsLoggedIn())
            {
                IWebElement? iframe = null;
                try
                {
                    iframe = wait.Until(d =>
                    {
                        var frames = d.FindElements(By.CssSelector("iframe[src*='identitysso'],iframe[id*='sso'],iframe[name*='sso']"));
                        return frames.Count > 0 ? frames[0] : null;
                    });
                }
                catch (WebDriverTimeoutException)
                {
                    // Some regions show a full page form instead of an iframe.
                }

                if (iframe != null)
                {
                    Driver.SwitchTo().Frame(iframe);
                }

                var userField = wait.Until(d =>
                {
                    var elements = d.FindElements(By.CssSelector("#ssc-liu,#username,input[name='username']"));
                    return elements.Count > 0 ? elements[0] : null;
                });
                userField.Clear();
                userField.SendKeys(_username);

                var passwordField = wait.Until(d =>
                {
                    var elements = d.FindElements(By.CssSelector("#ssc-lipw,#password,input[type='password']"));
                    return elements.Count > 0 ? elements[0] : null;
                });
                passwordField.Clear();
                passwordField.SendKeys(_password);

                wait.Until(_ =>
                    !string.IsNullOrEmpty(userField.GetAttribute("value")) &&
                    !string.IsNullOrEmpty(passwordField.GetAttribute("value")));

                var loginButton = wait.Until(d =>
                {
                    var elements = d.FindElements(By.CssSelector("input#ssc-lis,input[type='submit'][id='ssc-lis'],input[type='submit'][value='Log In']"));
                    return elements.Count > 0 ? elements[0] : null;
                });

                ((IJavaScriptExecutor)Driver).ExecuteScript("arguments[0].scrollIntoView({block:'center'});", loginButton);

                try
                {
                    wait.Until(ExpectedConditions.ElementToBeClickable(loginButton));
                    loginButton.Click();
                }
                catch (Exception)
                {
                    try
                    {
                        ((IJavaScriptExecutor)Driver).ExecuteScript("arguments[0].click();", loginButton);
                    }
                    catch (Exception)
                    {
                        try
                        {
                            loginButton.Submit();
                        }
                        catch (Exception)
                        {
                            passwordField.SendKeys(Keys.Enter);
                        }
                    }
                }

                await Task.Delay(1200);
                Driver.SwitchTo().DefaultContent();

                wait.Until(d =>
                    IsLoggedIn() ||
                    !d.Url.Contains("login", StringComparison.OrdinalIgnoreCase) ||
                    !d.Url.Contains("identitysso", StringComparison.OrdinalIgnoreCase));
            }

            wait.Until(d =>
                ((IJavaScriptExecutor)d).ExecuteScript("return document.readyState")?.ToString() == "complete");

            // Capture the main-account/wallet balance from the exchange plus
            // landing page before navigating into the horse-racing view. This
            // is the bankroll used for Day Report stakes.
            var mainPageBalance = TryRefreshBankrollFromPage(timeoutSeconds: 12);
            if (mainPageBalance.HasValue && mainPageBalance.Value > 0m)
            {
                _bankroll = mainPageBalance.Value;
                Console.WriteLine($"\t[Betfair] Parsed main account balance {_bankroll.ToString("0.00", CultureInfo.InvariantCulture)}.");
            }
            else
            {
                Console.WriteLine("\t[Betfair] Could not parse the main account balance on the landing page; will retry on later pages.");
            }

            var navigationRoot = wait.Until(d =>
                d.FindElement(By.CssSelector("bf-navigation-lhm .navigation-container")));

            ((IJavaScriptExecutor)Driver).ExecuteScript("arguments[0].scrollTop=0;", navigationRoot);

            IWebElement? horseRacingLink = null;
            Func<IWebDriver, IWebElement?> findHorseRacingLink = drv =>
            {
                var selectors = new[]
                {
                    By.CssSelector("bf-navigation-lhm a.navigation-link[href*='horse-racing-betting-7']"),
                    By.CssSelector("bf-navigation-lhm a.navigation-link[link-sport='7']"),
                    By.XPath("//bf-navigation-lhm//a[normalize-space()='Horse Racing']")
                };

                foreach (var selector in selectors)
                {
                    var candidates = drv.FindElements(selector);
                    foreach (var candidate in candidates)
                    {
                        if (candidate.Displayed)
                        {
                            return candidate;
                        }
                    }
                }

                return null;
            };

            for (int i = 0; i < 10 && horseRacingLink == null; i++)
            {
                horseRacingLink = findHorseRacingLink(Driver);
                if (horseRacingLink == null)
                {
                    ((IJavaScriptExecutor)Driver).ExecuteScript(
                        "arguments[0].scrollTop=arguments[0].scrollTop+180;",
                        navigationRoot);
                    await Task.Delay(120);
                }
            }

            if (horseRacingLink == null)
            {
                horseRacingLink = wait.Until(d =>
                {
                    var element = ((IJavaScriptExecutor)d).ExecuteScript(
                        "return document.querySelector(\"#main-wrapper > div > div.scrollable-panes-height-taker > div > div > div.bf-row.no-bottom-gutter.nested-scrollable-pane-parent.extra-links-space-3.hidden-when-left-side-collapsed.extra-links-space-2 > div > bf-navigation-lhm > div > div > ng-include > div > div > ul > li > tree-section > span > div > div > div > ul > li:nth-child(16) > a\")");
                    return element is IWebElement we ? we : null;
                });
            }

            ((IJavaScriptExecutor)Driver).ExecuteScript(
                "arguments[0].scrollIntoView({block:'center'});",
                horseRacingLink);

            try
            {
                wait.Until(ExpectedConditions.ElementToBeClickable(horseRacingLink));
                horseRacingLink.Click();
            }
            catch (Exception)
            {
                ((IJavaScriptExecutor)Driver).ExecuteScript("arguments[0].click();", horseRacingLink);
            }

            wait.Until(d =>
                d.Url.Contains("horse-racing", StringComparison.OrdinalIgnoreCase) ||
                d.Url.Contains("horse-racing-betting-7", StringComparison.OrdinalIgnoreCase));
        }
        /// <summary>
        /// Re-opens a single Day Report market on Betfair and re-parses its
        /// live odds, features and AI probabilities.
        /// </summary>
        public async Task<(RaceDayReport? Race, decimal Bankroll)> ReparseRaceLiveOddsAsync(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            string marketId,
            string? marketUrl,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(marketUrl))
            {
                return (null, GetEffectiveBankroll());
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                bool hasActiveSession = false;
                try
                {
                    if (_driver is not null)
                    {
                        hasActiveSession =
                            _driver.Url.Contains("betfair.com", StringComparison.OrdinalIgnoreCase) &&
                            _driver.PageSource.Contains("My Account", StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch
                {
                    hasActiveSession = false;
                }

                if (!hasActiveSession)
                {
                    await LoginCoreAsync().ConfigureAwait(false);
                }

                var driver = Driver;
                CloseAllTabsExcept(driver, driver.CurrentWindowHandle);
                driver.Navigate().GoToUrl(marketUrl);
                var bankroll = GetEffectiveBankroll();
                var scraper = CreateScraper(repo, trainer, bankroll, bhaSnapshots, preFilter: null);
                var races = scraper.ScrapeOpenRaceTabsForReport(driver, cancellationToken);
                var updated = races.FirstOrDefault(race =>
                                  !string.IsNullOrWhiteSpace(race.MarketId) &&
                                  string.Equals(race.MarketId, marketId, StringComparison.OrdinalIgnoreCase))
                              ?? races.FirstOrDefault();
                return (updated, bankroll);
            }
            finally
            {
                _gate.Release();
            }
        }

        public DayReportViewModel GenerateDayReport(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots = null,
            SimulatorFilterRequest? preFilter = null)
        {
            _gate.Wait();
            try
            {
                return GenerateDayReportCore(repo, trainer, bhaSnapshots, preFilter);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Login, open the meetings and build the Day Report under one gate
        /// acquisition; stale tabs are closed and fresh race tabs are disposed
        /// after the report so repeated clicks cannot duplicate races.
        /// </summary>
        public async Task<DayReportViewModel> LoginAndGenerateDayReportAsync(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots = null,
            SimulatorFilterRequest? preFilter = null,
            CancellationToken cancellationToken = default,
            Action<string, int?>? reportProgress = null)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                reportProgress?.Invoke("Logging in to Betfair...", 10);
                await LoginCoreAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                reportProgress?.Invoke("Opening race markets...", 15);
                await OpenHorseRaceMeetingsInNewTabsCoreAsync().ConfigureAwait(false);
                reportProgress?.Invoke("Scanning open race markets...", 20);
                return GenerateDayReportCore(
                    repo,
                    trainer,
                    bhaSnapshots,
                    preFilter,
                    cancellationToken,
                    reportProgress);
            }
            finally
            {
                _gate.Release();
            }
        }

        private DayReportViewModel GenerateDayReportCore(
            RacingRepository repo,
            HyperparameterTrainer trainer,
            IReadOnlyList<RacecardSnapshot>? bhaSnapshots,
            SimulatorFilterRequest? preFilter = null,
            CancellationToken cancellationToken = default,
            Action<string, int?>? reportProgress = null)
        {
            var driver = Driver;
            string? baseHandle = null;
            try
            {
                baseHandle = driver.CurrentWindowHandle;
            }
            catch
            {
                // Best effort: tab cleanup is still attempted with the first handle.
            }

            try
            {
                var bankroll = GetEffectiveBankroll();
                var scraper = CreateScraper(repo, trainer, bankroll, bhaSnapshots, preFilter);
                var races = scraper.ScrapeOpenRaceTabsForReport(
                    driver,
                    cancellationToken,
                    reportProgress);
                return new DayReportViewModel
                {
                    GeneratedAt = DateTime.UtcNow,
                    Bankroll = bankroll,
                    Races = new List<RaceDayReport>(races)
                };
            }
            finally
            {
                CloseAllTabsExcept(driver, baseHandle);
            }
        }
        public async Task OpenHorseRaceMeetingsInNewTabsAsync(int delayBetweenTabsMs = 0)
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                await OpenHorseRaceMeetingsInNewTabsCoreAsync(delayBetweenTabsMs);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task OpenHorseRaceMeetingsInNewTabsCoreAsync(int delayBetweenTabsMs = 0)
        {
            // Current tab is the meetings landing page after login; discard any
            // stale race tabs left by a previous failed run.
            CloseAllTabsExcept(Driver, Driver.CurrentWindowHandle);
            var wait = new WebDriverWait(Driver, TimeSpan.FromSeconds(20)); wait.Until(d => ((IJavaScriptExecutor)d).ExecuteScript("return document.readyState")?.ToString() == "complete"); wait.Until(d => d.FindElements(By.CssSelector("a,button")).Count > 0); bool Is24HourTime(string s) { if (string.IsNullOrWhiteSpace(s)) return false; var t = s.Trim(); return DateTime.TryParseExact(t, new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out _); } // filter by 24h times
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // dedupe hrefs
            var scrollRoot = ((IJavaScriptExecutor)Driver).ExecuteScript("return document.scrollingElement||document.body") as IWebElement; // scrollable root
            for (int pass = 0; pass < 6; pass++)
            {
                var candidates = Driver.FindElements(By.CssSelector("a,button")); foreach (var el in candidates) { try { if (!el.Displayed) continue; string? txt = el.Text; if (string.IsNullOrWhiteSpace(txt)) txt = el.GetAttribute("innerText"); txt = txt?.Trim() ?? string.Empty; if (!Is24HourTime(txt)) continue; var href = ((IJavaScriptExecutor)Driver).ExecuteScript("const n=arguments[0];return (n.closest&&n.closest('a')&&n.closest('a').href)||n.href||null;", el) as string; if (string.IsNullOrWhiteSpace(href)) continue; if (!href.Contains("/horse-racing/", StringComparison.OrdinalIgnoreCase)) continue; seen.Add(href); } catch (StaleElementReferenceException) { continue; } } // collect time links on page
            if (scrollRoot is not null)
            {
                ((IJavaScriptExecutor)Driver).ExecuteScript("arguments[0].scrollTop=arguments[0].scrollTop+Math.min(1200,window.innerHeight);", scrollRoot);
            }
            await Task.Delay(150);
            } // light scroll to load lazy content
            if (seen.Count == 0)
            { // fallback to any horse-racing links if no time-labelled buttons found
                var links = Driver.FindElements(By.CssSelector("a[href*='/horse-racing/']")); foreach (var a in links) { var href = a.GetAttribute("href"); if (!string.IsNullOrWhiteSpace(href)) seen.Add(href); }
            }
            foreach (var url in seen) { ((IJavaScriptExecutor)Driver).ExecuteScript("window.open(arguments[0],'_blank');", url); if (delayBetweenTabsMs > 0) await Task.Delay(delayBetweenTabsMs); }
            await Task.CompletedTask;
        }

        public void Dispose()
        {
            lock (_driverLock)
            {
                _driver?.Quit();
                _driver?.Dispose();
                _driver = null;
            }

            _gate.Dispose();
        }
    }
}
