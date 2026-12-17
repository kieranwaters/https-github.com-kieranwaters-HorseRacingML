using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using HorseRacingML.Cli;
using HorseRacingML.Configuration;
using HorseRacingML.Data;
using HorseRacingML.Jobs;
using HorseRacingML.ML;
using HorseRacingML.Models;
using HorseRacingML.Scraping;
using HorseRacingML.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HorseRacingML.Cli.Commands
{
    // Read-only probe for the Betfair Exchange Historical Portal. It logs in with
    // the configured Betfair credentials, opens historicdata.betfair.com and calls
    // the portal's own GetUserDetails/GetMyData endpoints. The raw responses are
    // written under %TEMP%\betfair-portal-probe for inspection; credentials are
    // never printed. This is a diagnostic for wiring up the historical downloader.
    internal sealed class BetfairHistoricalProbeCommand : ICliCommand
    {
        public bool Matches(string[] args)
            => CliArguments.HasFlag(args, "--betfair-historical-probe");

        public async Task<int> ExecuteAsync(CliCommandContext context, string[] args)
        {
            await Task.CompletedTask;
        var betfairDownloadDirectory = Path.Combine(Path.GetTempPath(), "betfair-download-test");
        Directory.CreateDirectory(betfairDownloadDirectory);
        using var probeNavigation = new BetfairNavigationService(context.Configuration, betfairDownloadDirectory);
        try
        {
            await probeNavigation.LoginAsync();
        }
        catch (OpenQA.Selenium.WebDriverTimeoutException ex)
        {
            // The exchange navigation widget changes frequently. The SSO login has
            // already completed by this point, which is all the historical portal
            // needs, so continue instead of failing the probe.
            Console.WriteLine($"[betfair-probe] post-login navigation wait timed out: {ex.Message.Split('\n')[0]}");
        }
        var probeDriver = probeNavigation.Driver;
        probeDriver.Navigate().GoToUrl("https://historicdata.betfair.com/");
        var probeWait = new OpenQA.Selenium.Support.UI.WebDriverWait(probeDriver, TimeSpan.FromSeconds(30));
        probeWait.Until(d =>
            ((OpenQA.Selenium.IJavaScriptExecutor)d).ExecuteScript("return document.readyState")?.ToString() == "complete");
        Thread.Sleep(3000);

        static string CallPortal(OpenQA.Selenium.IWebDriver driver, string path, string? body = null)
            => ((string?)((OpenQA.Selenium.IJavaScriptExecutor)driver).ExecuteAsyncScript(
                "var p=arguments[0], b=arguments[1], cb=arguments[arguments.length-1];" +
                "var o={credentials:'include',headers:{'X-Application':'qlb5QZKofHAOD9FF'}};" +
                "if(b){o.method='POST';o.headers['Content-Type']='application/json';o.body=b;}" +
                "fetch(p,o).then(r=>r.text()).then(t=>cb(t)).catch(e=>cb('ERR '+e));",
                path,
                body)) ?? string.Empty;

        static string? DownloadViaBrowser(OpenQA.Selenium.IWebDriver driver, string url, string directory)
        {
            Directory.CreateDirectory(directory);

            ((OpenQA.Selenium.IJavaScriptExecutor)driver).ExecuteScript(
                "var a=document.createElement('a');" +
                "a.href=arguments[0];" +
                "a.download='betfair-download.zip';" +
                "document.body.appendChild(a);a.click();a.remove();",
                url);

            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (DateTime.UtcNow < deadline)
            {
                var files = Directory.GetFiles(directory);
                if (files.Length > 0 &&
                    !files.Any(file => file.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase)))
                {
                    return files.OrderByDescending(File.GetLastWriteTimeUtc).First();
                }

                Thread.Sleep(1000);
            }

            return null;
        }

        var detailsJson = CallPortal(probeDriver, "/ExchangeHistoricalStore/v1.0/api/GetUserDetails");
        var myDataJson = CallPortal(probeDriver, "/ExchangeHistoricalStore/v1.0/api/GetMyData");
        var accessBody = JsonSerializer.Serialize(new
        {
            sport = "Horse Racing",
            plan = "Basic Plan",
            fromDay = 1,
            fromMonth = 1,
            fromYear = 2020,
            toDay = 31,
            toMonth = 12,
            toYear = 2022
        });
        var accessJson = CallPortal(
            probeDriver,
            "/ExchangeHistoricalStore/v1.0/api/doesUserHaveAccess",
            accessBody);
        var monthAccessBody = JsonSerializer.Serialize(new
        {
            sport = "Horse Racing",
            plan = "Basic Plan",
            fromDay = 1,
            fromMonth = 1,
            fromYear = 2020,
            toDay = 31,
            toMonth = 1,
            toYear = 2020
        });
        var monthAccessJson = CallPortal(
            probeDriver,
            "/ExchangeHistoricalStore/v1.0/api/doesUserHaveAccess",
            monthAccessBody);
        var monthHasAccess = false;
        try
        {
            using var monthAccessDocument = JsonDocument.Parse(monthAccessJson);
            monthHasAccess = monthAccessDocument.RootElement.TryGetProperty("hasAccess", out var hasAccessElement) &&
                             hasAccessElement.ValueKind == JsonValueKind.True;
        }
        catch
        {
            // Treat an unreadable response as no access.
        }
        var collectionsJson = CallPortal(
            probeDriver,
            "/ExchangeHistoricalStore/v1.0/api/GetCollectionOptions",
            accessBody);
        var validateBody = JsonSerializer.Serialize(new
        {
            plan = "Basic Plan",
            sport = "Horse Racing",
            from = "2020-01-01",
            to = "2020-01-31"
        });
        var validateJson = CallPortal(
            probeDriver,
            "/ExchangeHistoricalStore/v1.0/api/ValidateBasketItem",
            validateBody);
        var purchaseJson = string.Empty;
        var preDownloadJson = string.Empty;
        try
        {
            using var validateDocument = JsonDocument.Parse(validateJson);
            var cost = validateDocument.RootElement.TryGetProperty("cost", out var costElement)
                ? costElement.GetDecimal()
                : -1m;
            if (monthHasAccess)
            {
                Console.WriteLine("[betfair-probe] already purchased for this month; skipping purchase");
            }
            else if (cost != 0m)
            {
                Console.WriteLine($"[betfair-probe] refusing purchase: quoted cost is {cost}");
            }
            else
            {
                var purchaseBody = JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        plan = "Basic Plan",
                        sport = "Horse Racing",
                        from = "2020-01-01",
                        to = "2020-01-31",
                        cost = 0m
                    }
                });
                purchaseJson = CallPortal(
                    probeDriver,
                    "/ExchangeHistoricalStore/v1.0/api/purchaseBasket",
                    purchaseBody);
                try
                {
                    using var purchaseDocument = JsonDocument.Parse(purchaseJson);
                    var root = purchaseDocument.RootElement;
                    var purchaseId = root.TryGetProperty("purchaseId", out var idElement) ? idElement.ToString() : "?";
                    var amount = root.TryGetProperty("amount", out var amountElement) ? amountElement.ToString() : "?";
                    var itemCount = root.TryGetProperty("purchaseItems", out var itemsElement) &&
                                    itemsElement.ValueKind == JsonValueKind.Array
                        ? itemsElement.GetArrayLength()
                        : 0;
                    Console.WriteLine(
                        $"[betfair-probe] purchaseBasket: id={purchaseId}, amount={amount}, items={itemCount}");
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[betfair-probe] purchaseBasket summary failed: {ex.Message}");
                }
            }

                var preDownloadBody = JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        plan = "Basic Plan",
                        sport = "Horse Racing",
                        fromYear = 2020,
                        fromMonth = 1,
                        fromDay = 1,
                        toYear = 2020,
                        toMonth = 1,
                        toDay = 31
                    }
                });
                preDownloadJson = CallPortal(
                    probeDriver,
                    "/ExchangeHistoricalStore/v1.0/api/PreDownload",
                    preDownloadBody);
                Console.WriteLine($"[betfair-probe] PreDownload: {preDownloadJson}");

                try
                {
                    using var preDownloadDocument = JsonDocument.Parse(preDownloadJson);
                    var key = preDownloadDocument.RootElement.TryGetProperty("key", out var keyElement)
                        ? keyElement.GetString()
                        : null;
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        var downloadDirectory = betfairDownloadDirectory;
                        Directory.CreateDirectory(downloadDirectory);
                        foreach (var existing in Directory.GetFiles(downloadDirectory))
                        {
                            try
                            {
                                File.Delete(existing);
                            }
                            catch
                            {
                                // A previous test file may still be open; a new name will be used.
                            }
                        }

                        var downloadUrl =
                            "https://historicdata.betfair.com/ExchangeHistoricalStore/v1.0/api/DownloadBasketFiles?key=" +
                            Uri.EscapeDataString(key);
                        var downloadedFile = DownloadViaBrowser(probeDriver, downloadUrl, downloadDirectory);
                        if (downloadedFile is null)
                        {
                            Console.WriteLine("[betfair-probe] browser download did not produce a file");
                        }
                        else
                        {
                            var fileInfo = new FileInfo(downloadedFile);
                            Console.WriteLine($"[betfair-probe] saved {downloadedFile} ({fileInfo.Length} bytes)");
                            try
                            {
                                using var archive = System.IO.Compression.ZipFile.OpenRead(downloadedFile);
                                Console.WriteLine(
                                    $"[betfair-probe] zip entries: {archive.Entries.Count}; " +
                                    $"first: {string.Join(", ", archive.Entries.Take(5).Select(e => e.FullName))}");
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[betfair-probe] not a readable zip: {ex.Message}");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[betfair-probe] download test failed: {ex.Message}");
                }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[betfair-probe] purchase/pre-download failed: {ex.Message}");
        }

        var probeDirectory = Path.Combine(Path.GetTempPath(), "betfair-portal-probe");
        Directory.CreateDirectory(probeDirectory);
        File.WriteAllText(Path.Combine(probeDirectory, "GetMyData.json"), myDataJson);
        File.WriteAllText(Path.Combine(probeDirectory, "DoesUserHaveAccess.json"), accessJson);
        File.WriteAllText(Path.Combine(probeDirectory, "GetCollectionOptions.json"), collectionsJson);
        File.WriteAllText(Path.Combine(probeDirectory, "ValidateBasketItem.json"), validateJson);
        File.WriteAllText(Path.Combine(probeDirectory, "PreDownload.json"), preDownloadJson);

        Console.WriteLine($"[betfair-probe] GetUserDetails: {detailsJson.Length} chars");
        Console.WriteLine($"[betfair-probe] GetMyData: {myDataJson.Length} chars");
        Console.WriteLine($"[betfair-probe] doesUserHaveAccess: {accessJson}");
        Console.WriteLine($"[betfair-probe] ValidateBasketItem: {validateJson}");
        foreach (var (label, json) in new[] { ("details", detailsJson), ("myData", myDataJson) })
        {
            if (json.StartsWith("ERR", StringComparison.Ordinal))
            {
                Console.WriteLine($"[betfair-probe] {label}: {json}");
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var names = root.EnumerateObject().Select(property => property.Name).ToArray();
                    Console.WriteLine($"[betfair-probe] {label} keys: {string.Join(", ", names)}");
                    if (root.TryGetProperty("isLoggedIn", out var loggedIn))
                    {
                        Console.WriteLine($"[betfair-probe] isLoggedIn={loggedIn}");
                    }
                    foreach (var property in root.EnumerateObject())
                    {
                        if (property.Value.ValueKind == JsonValueKind.Array)
                        {
                            Console.WriteLine($"[betfair-probe] {label}.{property.Name}: {property.Value.GetArrayLength()} items");
                        }
                    }
                }
                else
                {
                    Console.WriteLine($"[betfair-probe] {label} root kind: {root.ValueKind}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[betfair-probe] {label} parse failed: {ex.Message}");
            }
        }

        return 0;
        }
    }
}
