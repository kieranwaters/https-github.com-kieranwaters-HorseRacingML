using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using HorseRacingML.Models;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Parses the public Tattersalls quickfind results table (one row per
    /// sale lot) into normalised auction-sale records.
    /// </summary>
    public static class TattersallsSaleParser
    {
        private static readonly Regex GoToLotRegex = new(
            @"goToLot\(\s*[""']([^""']+)[""']\s*,\s*[""']([^""']+)[""']\s*\)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

        public static IReadOnlyList<TattersallsSaleInfo> ParseQuickfind(
            string html,
            string? sourceUrl = null)
        {
            var results = new List<TattersallsSaleInfo>();
            if (string.IsNullOrWhiteSpace(html))
            {
                return results;
            }

            var document = new HtmlDocument();
            document.LoadHtml(html);
            var rows = document.DocumentNode.SelectNodes("//tr[td]");
            if (rows is null)
            {
                return results;
            }

            foreach (var row in rows)
            {
                var cells = row.SelectNodes("./td");
                if (cells is null || cells.Count < 5)
                {
                    continue;
                }

                var lotLink = cells[0].SelectSingleNode(".//a[contains(@class,'ll')]") ??
                              cells[0].SelectSingleNode(".//a");
                if (lotLink is null)
                {
                    continue;
                }

                string onClick = lotLink.GetAttributeValue("onclick", string.Empty);
                var match = GoToLotRegex.Match(onClick);
                if (!match.Success)
                {
                    continue;
                }

                string saleCode = Clean(match.Groups[1].Value);
                string lotNumber = Clean(match.Groups[2].Value);
                var nameNode =
                    cells[1].SelectSingleNode(".//span[contains(@class,'hnCurrent')]") ??
                    cells[1].SelectSingleNode(".//a[contains(@class,'hn')]") ??
                    cells[1].SelectSingleNode(".//*[contains(@class,'hn')]");
                string horseName = Clean(nameNode?.InnerText ?? string.Empty);
                if (string.IsNullOrWhiteSpace(horseName))
                {
                    horseName = Clean(cells[1].InnerText);
                }
                if (string.IsNullOrWhiteSpace(horseName) || string.IsNullOrWhiteSpace(lotNumber))
                {
                    continue;
                }

                string type = cells.Count > 2 ? Clean(cells[2].InnerText) : string.Empty;
                string consignor = cells.Count > 3 ? Clean(cells[3].InnerText) : string.Empty;
                string purchaser = cells.Count > 4 ? Clean(cells[4].InnerText) : string.Empty;
                string priceText = cells.Count > 5 ? Clean(cells[5].InnerText) : string.Empty;
                decimal? price = null;
                var digits = Regex.Replace(priceText, @"[^0-9\.]", string.Empty);
                if (!string.IsNullOrWhiteSpace(digits) &&
                    decimal.TryParse(digits, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed))
                {
                    price = parsed;
                }

                string raw = Clean(WebUtility.HtmlDecode(row.InnerText));
                results.Add(new TattersallsSaleInfo
                {
                    Source = "Tattersalls",
                    SaleCode = saleCode,
                    LotNumber = lotNumber,
                    HorseName = horseName,
                    Type = type,
                    Consignor = consignor,
                    Purchaser = purchaser,
                    Price = price,
                    Currency = "GBP",
                    SourceUrl = sourceUrl,
                    RawText = raw
                });
            }

            return results;
        }

        private static string Clean(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            return WhitespaceRegex.Replace(
                WebUtility.HtmlDecode(value).Replace('\u00a0', ' '),
                " ").Trim();
        }
    }
}
