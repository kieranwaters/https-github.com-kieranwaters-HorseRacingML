using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using HorseRacingML.Scraping;
using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;

namespace HorseRacingML.Data
{
    /// <summary>
    /// Downloads the free BASIC horse-racing archives from the Betfair Exchange
    /// Historical Portal and imports them with <see cref="BetfairHistoricalDataImporter"/>.
    ///
    /// The portal models BASIC data as a monthly free purchase. For every month we
    /// check access, request a zero-cost quote if needed, purchase only when the
    /// quoted cost is exactly zero, ask the portal for a pre-download key, and let
    /// Chrome download the resulting tar. The tar is then handed to the existing
    /// importer, which matches markets to races by date/venue/off time.
    /// </summary>
    public sealed class BetfairHistoricalDownloader : IDisposable
    {
        private const string PortalBase = "https://historicdata.betfair.com";
        private const string StorePath = "/ExchangeHistoricalStore/v1.0";
        private const string ApplicationKey = "qlb5QZKofHAOD9FF";
        private const string Plan = "Basic Plan";
        private const string Sport = "Horse Racing";

        private readonly BetfairNavigationService _navigation;
        private readonly BetfairHistoricalRepository _repository;
        private readonly BetfairHistoricalDataImporter _importer;
        private readonly string _downloadRoot;
        private readonly Action<string> _log;
        private bool _filtered;
        private IWebDriver Driver => _navigation.Driver;

        public BetfairHistoricalDownloader(
            Microsoft.Extensions.Configuration.IConfiguration configuration,
            string connectionString,
            string downloadRoot,
            Action<string>? log = null)
        {
            _downloadRoot = downloadRoot;
            _log = log ?? Console.WriteLine;
            Directory.CreateDirectory(_downloadRoot);

            // Chrome is created with this directory as its default download folder.
            _navigation = new BetfairNavigationService(configuration, _downloadRoot);
            _repository = new BetfairHistoricalRepository(connectionString);
            _importer = new BetfairHistoricalDataImporter(
                _repository,
                _log,
                configuration.GetValue<int?>("Training:MarketAnchorMinutes") ?? 5);
        }

        public async Task RunAsync(
            DateTime fromInclusive,
            DateTime toInclusive,
            bool import,
            bool keepArchives,
            bool filtered = false)
        {
            if (toInclusive < fromInclusive)
            {
                return;
            }

            _filtered = filtered;
            if (_filtered)
            {
                _log("[betfair-download] filtered mode: WIN markets, GB+IE countries, event+minute files");
            }

            await LoginAsync().ConfigureAwait(false);
            var start = new DateTime(fromInclusive.Year, fromInclusive.Month, 1);
            var end = new DateTime(toInclusive.Year, toInclusive.Month, 1);
            var monthCount = 0;
            var downloadedCount = 0;
            var importedCount = 0;

            for (var month = start; month <= end; month = month.AddMonths(1))
            {
                monthCount++;
                var monthEnd = month.AddMonths(1).AddDays(-1);
                var label = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                try
                {
                    _log($"[betfair-download] {label}: checking access");
                    if (!HasAccess(month, monthEnd))
                    {
                        EnsureFreePurchase(month, monthEnd, label);
                    }

                    var key = PreDownload(month, monthEnd);
                    if (string.IsNullOrWhiteSpace(key))
                    {
                        _log($"[betfair-download] {label}: portal did not return a download key");
                        continue;
                    }

                    var monthDirectory = Path.Combine(_downloadRoot, label);
                    Directory.CreateDirectory(monthDirectory);
                    var archivePath = Download(key, monthDirectory, label);
                    if (archivePath is null)
                    {
                        _log($"[betfair-download] {label}: download produced no file");
                        continue;
                    }

                    downloadedCount++;
                    _log($"[betfair-download] {label}: downloaded {Path.GetFileName(archivePath)} ({new FileInfo(archivePath).Length:N0} bytes)");

                    if (import)
                    {
                        _log($"[betfair-download] {label}: importing");
                        var summary = _importer.ImportPath(archivePath, dryRun: false);
                        importedCount++;
                        _log(
                            $"[betfair-download] {label}: imported {summary.MarketsMatched}/{summary.MarketsRead} markets, " +
                            $"{summary.RunnersMatched} runners, {summary.MarketsSkipped} skipped");
                    }

                    if (!keepArchives)
                    {
                        try
                        {
                            File.Delete(archivePath);
                        }
                        catch (Exception ex)
                        {
                            _log($"[betfair-download] {label}: could not delete archive: {ex.Message}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    _log($"[betfair-download] {label}: FAILED: {ex.Message}");
                }

                Thread.Sleep(2000);
            }

            _log(
                $"[betfair-download] finished: {monthCount} months, {downloadedCount} downloaded, {importedCount} imported.");
        }

        private async Task LoginAsync()
        {
            _log("[betfair-download] logging in to Betfair");
            try
            {
                await _navigation.LoginAsync().ConfigureAwait(false);
            }
            catch (WebDriverTimeoutException)
            {
                // The exchange's post-login navigation widget changes frequently.
                // The SSO cookie is already set at this point; the historical portal
                // is the only site this downloader needs.
            }

            Driver.Navigate().GoToUrl(PortalBase + "/");
            var wait = new WebDriverWait(Driver, TimeSpan.FromSeconds(30));
            wait.Until(driver =>
                ((IJavaScriptExecutor)driver).ExecuteScript("return document.readyState")?.ToString() == "complete");
            Thread.Sleep(2000);

            var details = CallPortal("/api/GetUserDetails");
            if (!details.Contains("\"isLoggedIn\":true", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "Betfair historical portal login failed. Check the Betfair user secrets.");
            }
        }

        private bool HasAccess(DateTime from, DateTime to)
        {
            var body = JsonSerializer.Serialize(new
            {
                sport = Sport,
                plan = Plan,
                fromDay = from.Day,
                fromMonth = from.Month,
                fromYear = from.Year,
                toDay = to.Day,
                toMonth = to.Month,
                toYear = to.Year
            });
            var json = CallPortal("/api/doesUserHaveAccess", body);
            try
            {
                using var document = JsonDocument.Parse(json);
                return document.RootElement.TryGetProperty("hasAccess", out var access) &&
                       access.ValueKind == JsonValueKind.True;
            }
            catch
            {
                return false;
            }
        }

        private void EnsureFreePurchase(DateTime from, DateTime to, string label)
        {
            var validateBody = JsonSerializer.Serialize(new
            {
                plan = Plan,
                sport = Sport,
                from = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                to = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            });
            var validateJson = CallPortal("/api/ValidateBasketItem", validateBody);
            decimal cost;
            bool ok;
            try
            {
                using var document = JsonDocument.Parse(validateJson);
                ok = document.RootElement.TryGetProperty("ok", out var okElement) && okElement.ValueKind == JsonValueKind.True;
                cost = document.RootElement.TryGetProperty("cost", out var costElement)
                    ? costElement.GetDecimal()
                    : -1m;
                if (document.RootElement.TryGetProperty("fileAndSizeReport", out var report))
                {
                    var size = report.TryGetProperty("totalSizeMB", out var sizeElement) ? sizeElement.ToString() : "?";
                    var files = report.TryGetProperty("fileCount", out var filesElement) ? filesElement.ToString() : "?";
                    _log($"[betfair-download] {label}: BASIC quote {size} MB, {files} files, cost {cost}");
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Could not read the {label} BASIC quote: {ex.Message}", ex);
            }

            if (!ok)
            {
                throw new InvalidOperationException($"The portal did not offer BASIC data for {label}.");
            }

            if (cost != 0m)
            {
                throw new InvalidOperationException(
                    $"Refusing the {label} purchase because the quoted cost is {cost}, not zero.");
            }

            var purchaseBody = JsonSerializer.Serialize(new[]
            {
                new
                {
                    plan = Plan,
                    sport = Sport,
                    from = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    to = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    cost = 0m
                }
            });
            var purchaseJson = CallPortal("/api/purchaseBasket", purchaseBody);
            try
            {
                using var document = JsonDocument.Parse(purchaseJson);
                var purchaseId = document.RootElement.TryGetProperty("purchaseId", out var id) ? id.ToString() : "?";
                var amount = document.RootElement.TryGetProperty("amount", out var amountElement) ? amountElement.ToString() : "?";
                var items = document.RootElement.TryGetProperty("purchaseItems", out var itemArray) &&
                            itemArray.ValueKind == JsonValueKind.Array
                    ? itemArray.GetArrayLength()
                    : 0;
                _log($"[betfair-download] {label}: purchased free BASIC data (id={purchaseId}, amount={amount}, items={items})");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"The {label} purchase response was unreadable: {ex.Message}", ex);
            }
        }

        private string? PreDownload(DateTime from, DateTime to)
        {
            string body;
            if (_filtered)
            {
                body = JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        plan = Plan,
                        sport = Sport,
                        fromYear = from.Year,
                        fromMonth = from.Month,
                        fromDay = from.Day,
                        toYear = to.Year,
                        toMonth = to.Month,
                        toDay = to.Day,
                        eventId = string.Empty,
                        eventName = string.Empty,
                        marketTypesCollection = new[] { "WIN" },
                        countriesCollection = new[] { "GB", "IE" }
                    }
                });
            }
            else
            {
                body = JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        plan = Plan,
                        sport = Sport,
                        fromYear = from.Year,
                        fromMonth = from.Month,
                        fromDay = from.Day,
                        toYear = to.Year,
                        toMonth = to.Month,
                        toDay = to.Day
                    }
                });
            }

            var json = CallPortal("/api/PreDownload", body);
            try
            {
                using var document = JsonDocument.Parse(json);
                return document.RootElement.TryGetProperty("key", out var key) ? key.GetString() : null;
            }
            catch
            {
                return null;
            }
        }

        private string? Download(string key, string monthDirectory, string label)
        {
            foreach (var existing in Directory.GetFiles(_downloadRoot))
            {
                try
                {
                    File.Delete(existing);
                }
                catch
                {
                    // A file from an earlier run may still be open; Chrome will use a suffix.
                }
            }

            var url = $"{PortalBase}{StorePath}/api/DownloadBasketFiles?key={Uri.EscapeDataString(key)}";
            var target = Path.Combine(monthDirectory, $"betfair-basic-{label}.tar");
            try
            {
                DownloadViaHttp(url, target);
                if (File.Exists(target) && new FileInfo(target).Length > 0)
                {
                    return target;
                }
            }
            catch (Exception ex)
            {
                _log($"[betfair-download] {label}: direct download failed: {ex.Message}");
            }

            // Fallback to Chrome's downloader. Some Windows security setups
            // block this with "virus scan failed", which is why the direct
            // authenticated HTTP path is attempted first.
            ((IJavaScriptExecutor)Driver).ExecuteScript(
                "var a=document.createElement('a');" +
                "a.href=arguments[0];" +
                "a.download='data.tar';" +
                "document.body.appendChild(a);a.click();a.remove();",
                url);

            var deadline = DateTime.UtcNow.AddMinutes(10);
            while (DateTime.UtcNow < deadline)
            {
                var files = Directory.GetFiles(_downloadRoot);
                var complete = files
                    .Where(file => !file.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (complete is not null)
                {
                    if (File.Exists(target))
                    {
                        File.Delete(target);
                    }

                    File.Move(complete, target);
                    return target;
                }

                Thread.Sleep(1000);
            }

            return null;
        }

        private void DownloadViaHttp(string url, string target)
        {
            var cookieHeader = string.Join(
                "; ",
                Driver.Manage().Cookies.AllCookies.Select(cookie => $"{cookie.Name}={cookie.Value}"));

            using var handler = new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.All
            };
            using var http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
            request.Headers.TryAddWithoutValidation(
                "User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
                "(KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36");
            request.Headers.TryAddWithoutValidation("Referer", PortalBase + "/");
            request.Headers.TryAddWithoutValidation("X-Application", ApplicationKey);
            request.Headers.TryAddWithoutValidation("Accept", "*/*");

            using var response = http.Send(request, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            using var input = response.Content.ReadAsStream();
            using var output = File.Create(target);
            input.CopyTo(output);
            output.Flush();
            if (output.Length == 0)
            {
                throw new InvalidOperationException("The portal returned an empty archive.");
            }
        }

        private string CallPortal(string path, string? body = null)
        {
            return ((string?)((IJavaScriptExecutor)Driver).ExecuteAsyncScript(
                "var p=arguments[0], b=arguments[1], cb=arguments[arguments.length-1];" +
                "var o={credentials:'include',headers:{'X-Application':arguments[2]}};" +
                "if(b){o.method='POST';o.headers['Content-Type']='application/json';o.body=b;}" +
                "fetch(p,o).then(r=>r.text()).then(t=>cb(t)).catch(e=>cb('ERR '+e));",
                PortalBase + StorePath + path,
                body,
                ApplicationKey)) ?? string.Empty;
        }

        public void Dispose() => _navigation.Dispose();
    }
}
