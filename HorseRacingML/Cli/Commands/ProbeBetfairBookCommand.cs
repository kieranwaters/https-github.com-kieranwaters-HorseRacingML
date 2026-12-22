using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Scraping;
using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;

namespace HorseRacingML.Cli.Commands
{
    // Read-only diagnostic that logs into Betfair Exchange Plus, opens a
    // current horse-racing market and dumps the runner-row/header DOM to a
    // temp directory. Used to keep live order-book selectors in sync without
    // exposing credentials.
    internal sealed class ProbeBetfairBookCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--probe-betfair-book");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            string outputDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HorseRacingML",
                "probes");
            Directory.CreateDirectory(outputDirectory);

            using var navigation = new BetfairNavigationService(context.Configuration);
            await navigation.LoginAndOpenRaceTabsAsync().ConfigureAwait(false);
            var driver = navigation.Driver;
            var handles = driver.WindowHandles.ToList();
            Console.WriteLine($"[probe] open tabs: {handles.Count}");
            IWebElement? firstRow = null;
            string? marketUrl = null;
            foreach (var handle in handles)
            {
                driver.SwitchTo().Window(handle);
                Console.WriteLine($"[probe] tab {driver.Url}");
                try
                {
                    var rows = driver.FindElements(By.CssSelector(".runner-line"));
                    if (rows.Count > 0 && driver.Url.Contains("/horse-racing/", StringComparison.OrdinalIgnoreCase))
                    {
                        firstRow = rows[0];
                        marketUrl = driver.Url;
                        break;
                    }
                }
                catch
                {
                    // keep scanning tabs
                }
            }

            if (firstRow is null)
            {
                Console.WriteLine("[probe] no race tab with runner rows found");
                File.WriteAllText(Path.Combine(outputDirectory, "landing.html"), driver.PageSource);
                return 0;
            }
            Console.WriteLine($"[probe] selected market {marketUrl}");
            var rowScript = "return arguments[0].outerHTML;";
            string rowHtml = ((IJavaScriptExecutor)driver).ExecuteScript(rowScript, firstRow)?.ToString() ?? string.Empty;
            string headerScript = @"const sel=['.market-matched','.total-matched','.market-title','[data-testid*=matched]','[data-testid*=Matched]']; const out={}; for(const s of sel){ const el=document.querySelector(s); if(el){ out[s]=el.outerHTML.slice(0,2000); } } out.bodyText=document.body.innerText.slice(0,4000); return JSON.stringify(out);";
            string headerJson = ((IJavaScriptExecutor)driver).ExecuteScript(headerScript)?.ToString() ?? string.Empty;
            string angularScript = @"try {
                const row = document.querySelector('.runner-line');
                const out = {};
                if (window.angular && row) {
                    let scope = angular.element(row).scope();
                    let depth = 0;
                    while (scope && depth < 12) {
                        out['scope' + depth] = Object.keys(scope).filter(k => !k.startsWith('$'));
                        if (scope.runner) {
                            const r = scope.runner;
                            out.runner = { name: r.name, selectionId: r.selectionId, toBack: r.toBack, toLay: r.toLay, lastPriceTraded: r.lastPriceTraded, isActive: r.isActive, status: r.status };
                        }
                        if (scope.ctrl && scope.ctrl.vm && scope.ctrl.vm.data) {
                            const d = scope.ctrl.vm.data;
                            out.vmDataKeys = Object.keys(d);
                            out.market = d.market ? { id: d.market.id, marketId: d.market.marketId, totalMatched: d.market.totalMatched, isBspMarket: d.market.isBspMarket, state: d.market.state, numberOfWinners: d.market.numberOfWinners } : null;
                            out.marketMatched = d.marketMatched;
                            out.firstRunner = d.runners && d.runners.length ? { name: d.runners[0].name, selectionId: d.runners[0].selectionId, toBack: d.runners[0].toBack, toLay: d.runners[0].toLay, lastPriceTraded: d.runners[0].lastPriceTraded } : null;
                            break;
                        }
                        scope = scope.$parent;
                        depth++;
                    }
                }
                return JSON.stringify(out);
            } catch (e) { return JSON.stringify({ error: String(e) }); }";
            string angularJson = ((IJavaScriptExecutor)driver).ExecuteScript(angularScript)?.ToString() ?? string.Empty;
            File.WriteAllText(Path.Combine(outputDirectory, "angular-scope.json"), angularJson);
            Console.WriteLine($"[probe] angular scope: {angularJson.Substring(0, Math.Min(2000, angularJson.Length))}");
            File.WriteAllText(Path.Combine(outputDirectory, "runner-row.html"), rowHtml);
            File.WriteAllText(Path.Combine(outputDirectory, "market-header.json"), headerJson);
            File.WriteAllText(Path.Combine(outputDirectory, "market.html"), driver.PageSource);
            Console.WriteLine($"[probe] wrote probe files to {outputDirectory}");
            Console.WriteLine($"[probe] first runner row length {rowHtml.Length}");
            if (!string.IsNullOrEmpty(rowHtml))
            {
                Console.WriteLine(rowHtml.Substring(0, Math.Min(1500, rowHtml.Length)));
            }
            return 0;
        }
    }
}
