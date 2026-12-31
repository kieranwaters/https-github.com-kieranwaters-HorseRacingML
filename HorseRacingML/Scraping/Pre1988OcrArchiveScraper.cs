using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HorseRacingML.Models;

namespace HorseRacingML.Scraping
{
    public sealed class Pre1988ArchiveSearchItem
    {
        public string Identifier { get; set; } = string.Empty;
        public string? Title { get; set; }
        public int? Year { get; set; }
    }

    /// <summary>
    /// Downloads public OCR text from Internet Archive metadata/search APIs.
    /// Only metadata-visible, unrestricted full-text OCR files are fetched.
    /// Raw text is cached on disk before parsing so runs are resumable and
    /// polite to the archive.
    /// </summary>
    public sealed class Pre1988OcrArchiveScraper : IDisposable
    {
        private const int MaxOcrBytes = 100 * 1024 * 1024;
        private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex UnsafeFileCharsRegex = new(@"[^A-Za-z0-9._-]", RegexOptions.Compiled);

        private readonly HttpClient _httpClient;
        private readonly Action<string> _log;

        public Pre1988OcrArchiveScraper(
            Action<string> log,
            HttpMessageHandler? handler = null)
        {
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
            _httpClient.Timeout = TimeSpan.FromSeconds(120);
            _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
                "HorseRacingML/1.0 (pre-1988 public-domain OCR staging scraper)");
            _httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/plain, */*");
        }

        public async Task<IReadOnlyList<Pre1988ArchiveSearchItem>> SearchAsync(
            int fromYear,
            int toYear,
            int maxItems,
            string? queryOverride = null,
            CancellationToken cancellationToken = default)
        {
            if (fromYear > toYear)
            {
                return Array.Empty<Pre1988ArchiveSearchItem>();
            }

            string query = string.IsNullOrWhiteSpace(queryOverride)
                ? $"(title:(\"racing calendar\") OR title:(\"Ruff's Guide to the Turf\")) AND mediatype:texts AND year:[{fromYear} TO {toYear}]"
                : $"{queryOverride} AND mediatype:texts AND year:[{fromYear} TO {toYear}]";

            var items = new List<Pre1988ArchiveSearchItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int page = 1;
            const int pageSize = 100;
            while (items.Count < maxItems && page <= 50)
            {
                string url = "https://archive.org/advancedsearch.php" +
                             "?q=" + Uri.EscapeDataString(query) +
                             "&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=year" +
                             $"&rows={pageSize}&page={page}&output=json&sort%5B%5D=" +
                             Uri.EscapeDataString("year asc");

                (string? body, bool permanentFailure) = await GetStringWithRetryAsync(
                    url,
                    cancellationToken,
                    "search").ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(body))
                {
                    if (permanentFailure)
                    {
                        _log($"[pre1988] Internet Archive search failed for page {page}.");
                    }

                    break;
                }

                int docsOnPage = 0;
                try
                {
                    using var json = JsonDocument.Parse(body);
                    if (!json.RootElement.TryGetProperty("response", out var response) ||
                        !response.TryGetProperty("docs", out var docs) ||
                        docs.ValueKind != JsonValueKind.Array)
                    {
                        break;
                    }

                    foreach (var doc in docs.EnumerateArray())
                    {
                        docsOnPage++;
                        string? identifier = ReadString(doc, "identifier");
                        if (string.IsNullOrWhiteSpace(identifier) || !seen.Add(identifier))
                        {
                            continue;
                        }

                        string? title = ReadString(doc, "title");
                        int? year = ReadYear(doc, "year");
                        if (year.HasValue && (year.Value < fromYear || year.Value > toYear))
                        {
                            continue;
                        }

                        items.Add(new Pre1988ArchiveSearchItem
                        {
                            Identifier = identifier.Trim(),
                            Title = title,
                            Year = year
                        });
                        if (items.Count >= maxItems)
                        {
                            break;
                        }
                    }
                }
                catch (JsonException ex)
                {
                    _log($"[pre1988] could not parse Internet Archive search response: {ex.Message}");
                    break;
                }

                if (docsOnPage == 0 || docsOnPage < pageSize)
                {
                    break;
                }

                page++;
            }

            return items;
        }

        public async Task<(Pre1988OcrDocument? Document, string? SkipReason)> DownloadAsync(
            Pre1988ArchiveSearchItem item,
            string downloadDirectory,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(item.Identifier))
            {
                return (null, "missing identifier");
            }

            string identifier = item.Identifier.Trim();
            string metadataUrl = "https://archive.org/metadata/" + Uri.EscapeDataString(identifier);
            (string? metadataBody, bool metadataPermanentFailure) = await GetStringWithRetryAsync(
                metadataUrl,
                cancellationToken,
                $"metadata {identifier}").ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(metadataBody))
            {
                return (null, metadataPermanentFailure ? "metadata unavailable" : "metadata request failed");
            }

            string? ocrFileName;
            string? title;
            int? year;
            string? rights;
            try
            {
                using var json = JsonDocument.Parse(metadataBody);
                var root = json.RootElement;
                JsonElement metadata = root.TryGetProperty("metadata", out var metadataElement)
                    ? metadataElement
                    : default;

                if (IsRestricted(metadata) || IsRestricted(root))
                {
                    return (null, "access-restricted/lending item");
                }

                title = metadata.ValueKind == JsonValueKind.Object ? ReadString(metadata, "title") : null;
                year = metadata.ValueKind == JsonValueKind.Object ? ReadYear(metadata, "year") : null;

                string? metadataRights = metadata.ValueKind == JsonValueKind.Object ? ReadString(metadata, "rights") : null;
                string? licenseUrl = metadata.ValueKind == JsonValueKind.Object ? ReadString(metadata, "licenseurl") : null;
                rights = JoinRights(metadataRights, licenseUrl);

                if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
                {
                    return (null, "no file listing");
                }

                string? fallback = null;
                ocrFileName = null;
                foreach (var file in files.EnumerateArray())
                {
                    string? name = ReadString(file, "name");
                    if (string.IsNullOrWhiteSpace(name) ||
                        !name.EndsWith("_djvu.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string? format = ReadString(file, "format");
                    if (string.Equals(format, "DjVuTXT", StringComparison.OrdinalIgnoreCase))
                    {
                        ocrFileName = name;
                        break;
                    }

                    fallback ??= name;
                }

                ocrFileName ??= fallback;
            }
            catch (JsonException ex)
            {
                return (null, $"invalid metadata JSON: {ex.Message}");
            }

            if (string.IsNullOrWhiteSpace(ocrFileName))
            {
                return (null, "no unrestricted _djvu.txt OCR file");
            }

            string safeDirectoryName = UnsafeFileCharsRegex.Replace(identifier, "_");
            if (string.IsNullOrWhiteSpace(safeDirectoryName))
            {
                safeDirectoryName = "item";
            }

            string itemDirectory = Path.Combine(downloadDirectory, safeDirectoryName);
            Directory.CreateDirectory(itemDirectory);
            string cachePath = Path.Combine(itemDirectory, UnsafeFileCharsRegex.Replace(ocrFileName, "_"));
            string ocrText;
            if (File.Exists(cachePath))
            {
                ocrText = await File.ReadAllTextAsync(cachePath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                string encodedPath = string.Join(
                    "/",
                    ocrFileName.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
                string ocrUrl = $"https://archive.org/download/{Uri.EscapeDataString(identifier)}/{encodedPath}";
                var (text, permanentFailure) = await GetStringWithRetryAsync(
                    ocrUrl,
                    cancellationToken,
                    $"OCR {identifier}").ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(text))
                {
                    return (null, permanentFailure ? "OCR download unavailable" : "OCR download failed");
                }

                if (Encoding.UTF8.GetByteCount(text) > MaxOcrBytes)
                {
                    return (null, "OCR file exceeds 100 MB safety limit");
                }

                string tempPath = cachePath + ".tmp-" + Guid.NewGuid().ToString("N");
                await File.WriteAllTextAsync(tempPath, text, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, cachePath, overwrite: true);
                ocrText = text;
            }

            if (string.IsNullOrWhiteSpace(ocrText))
            {
                return (null, "empty OCR text");
            }

            string? sourceUrl = $"https://archive.org/details/{Uri.EscapeDataString(identifier)}";
            return (new Pre1988OcrDocument
            {
                Provider = "InternetArchive",
                Identifier = identifier,
                Title = title ?? item.Title,
                SourceYear = year ?? item.Year,
                SourceUrl = sourceUrl,
                OcrUrl = $"https://archive.org/download/{Uri.EscapeDataString(identifier)}/{ocrFileName}",
                Rights = rights,
                OcrText = ocrText
            }, null);
        }

        public static async Task<Pre1988OcrDocument> LoadLocalFileAsync(
            string filePath,
            string? identifier,
            int? year,
            CancellationToken cancellationToken = default)
        {
            string fullPath = Path.GetFullPath(filePath);
            string text = await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false);
            string resolvedIdentifier = string.IsNullOrWhiteSpace(identifier)
                ? "local-" + Path.GetFileName(fullPath)
                : identifier.Trim();
            return new Pre1988OcrDocument
            {
                Provider = "LocalFile",
                Identifier = resolvedIdentifier,
                Title = Path.GetFileName(fullPath),
                SourceYear = year,
                SourceUrl = new Uri(fullPath).AbsoluteUri,
                OcrUrl = null,
                Rights = "Operator-supplied local OCR file",
                OcrText = text
            };
        }

        private async Task<(string? Body, bool PermanentFailure)> GetStringWithRetryAsync(
            string url,
            CancellationToken cancellationToken,
            string operation)
        {
            for (int attempt = 1; attempt <= 4; attempt++)
            {
                try
                {
                    using var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        return (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), false);
                    }

                    int status = (int)response.StatusCode;
                    bool transient = status == 429 || status >= 500;
                    if (!transient || attempt == 4)
                    {
                        _log($"[pre1988] {operation}: HTTP {status} for {url}");
                        return (null, !transient);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
                {
                    if (attempt == 4)
                    {
                        _log($"[pre1988] {operation}: {ex.Message}");
                        return (null, false);
                    }
                }

                int delayMs = 1500 * (1 << (attempt - 1));
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }

            return (null, false);
        }

        private static bool IsRestricted(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (string propertyName in new[] { "access-restricted-item", "is_dark" })
            {
                if (!element.TryGetProperty(propertyName, out var value))
                {
                    continue;
                }

                if (value.ValueKind == JsonValueKind.True)
                {
                    return true;
                }

                if (value.ValueKind == JsonValueKind.String &&
                    bool.TryParse(value.GetString(), out bool parsed) && parsed)
                {
                    return true;
                }
            }

            return false;
        }

        private static string? JoinRights(string? rights, string? licenseUrl)
        {
            var parts = new[] { rights, licenseUrl }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (parts.Length == 0)
            {
                return null;
            }

            string combined = string.Join(" | ", parts);
            return combined.Length <= 512 ? combined : combined[..512];
        }

        private static string? ReadString(JsonElement element, string propertyName)
        {
            if (element.ValueKind != JsonValueKind.Object ||
                !element.TryGetProperty(propertyName, out var value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.String)
            {
                string? text = value.GetString();
                return string.IsNullOrWhiteSpace(text) ? null : WhitespaceRegex.Replace(text, " ").Trim();
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                return value.GetRawText();
            }

            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? text = item.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            return WhitespaceRegex.Replace(text, " ").Trim();
                        }
                    }
                    else if (item.ValueKind == JsonValueKind.Number)
                    {
                        return item.GetRawText();
                    }
                }
            }

            return null;
        }

        private static int? ReadYear(JsonElement element, string propertyName)
        {
            string? text = ReadString(element, propertyName);
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            var match = Regex.Match(text, @"(?<!\d)(1[6-9]\d{2})(?!\d)", RegexOptions.CultureInvariant);
            if (match.Success &&
                int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int year))
            {
                return year;
            }

            return null;
        }

        public void Dispose()
        {
            _httpClient.Dispose();
        }
    }
}
