using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Scraping;
using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;

namespace HorseRacingML.Cli.Commands
{
    // Read-only check of which Betfair Historical Data plans are accessible
    // for the current account. Does not purchase or download anything.
    internal sealed class ProbeBetfairPlansCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--probe-betfair-plans");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            using var navigation = new BetfairNavigationService(context.Configuration);
            await navigation.LoginAsync().ConfigureAwait(false);
            var driver = navigation.Driver;
            driver.Navigate().GoToUrl("https://historicdata.betfair.com/");
            var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(30));
            wait.Until(d => ((IJavaScriptExecutor)d).ExecuteScript("return document.readyState")?.ToString() == "complete");
            await Task.Delay(1500);

            string call(string path, string? body = null)
                => ((string?)((IJavaScriptExecutor)driver).ExecuteAsyncScript(
                    "var p=arguments[0], b=arguments[1], cb=arguments[arguments.length-1];" +
                    "var o={credentials:'include',headers:{'X-Application':'qlb5QZKofHAOD9FF'}};" +
                    "if(b){o.method='POST';o.headers['Content-Type']='application/json';o.body=b;}" +
                    "fetch(p,o).then(r=>r.text()).then(t=>cb(t)).catch(e=>cb('ERR '+e));",
                    path,
                    body)) ?? string.Empty;

            string details = call("/ExchangeHistoricalStore/v1.0/api/GetUserDetails");
            Console.WriteLine($"[plans] GetUserDetails: {details.Substring(0, Math.Min(300, details.Length))}");
            foreach (string plan in new[] { "Basic Plan", "Advanced Plan", "Pro Plan", "Advanced", "Pro" })
            {
                string body = JsonSerializer.Serialize(new
                {
                    sport = "Horse Racing",
                    plan,
                    fromDay = 1,
                    fromMonth = 1,
                    fromYear = 2024,
                    toDay = 31,
                    toMonth = 1,
                    toYear = 2024
                });
                string result = call("/ExchangeHistoricalStore/v1.0/api/doesUserHaveAccess", body);
                Console.WriteLine($"[plans] {plan}: {result.Substring(0, Math.Min(200, result.Length))}");
            }
            return 0;
        }
    }
}
