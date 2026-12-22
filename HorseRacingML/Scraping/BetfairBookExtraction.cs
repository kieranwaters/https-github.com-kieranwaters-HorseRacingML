using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace HorseRacingML.Scraping
{
    /// <summary>
    /// Shared JavaScript/C# extraction helpers for the Betfair Exchange
    /// market page. Keeping them in one place means the report/automation
    /// scraper and the dedicated order-book capture use identical selectors.
    /// </summary>
    internal static class BetfairBookExtraction
    {
        internal const string RunnerScript = @"
            const row = arguments[0];
            const textOrEmpty = el => el && el.textContent ? el.textContent.trim() : '';
            const queryText = selector => selector ? textOrEmpty(row.querySelector(selector)) : '';
            const extractPriceText = raw => { if (!raw) { return ''; } const text = raw.trim(); if (!text) { return ''; } if (/^[£€$]/.test(text)) { return ''; } return text; };
            const parseNumber = raw => {
                if (!raw) return '';
                const text = String(raw).replace(/,/g, '').replace(/[£€$]/g, '').trim();
                const m = text.match(/-?[0-9]+(?:\.[0-9]+)?/);
                return m ? m[0] : '';
            };
            const findButtons = type => Array.from(row.querySelectorAll('ours-price-button'))
                .filter(el => (el.getAttribute('type') || '').toLowerCase() === type);
            const readButton = type => {
                let buttons = findButtons(type);
                if (!buttons.length) {
                    const cells = Array.from(row.querySelectorAll('.bet-buttons.' + type + '-cell'));
                    for (const cell of cells) {
                        buttons.push(...Array.from(cell.querySelectorAll('ours-price-button')));
                    }
                }
                return buttons.slice(0, 3).map(button => {
                    const labels = Array.from(button.querySelectorAll('button label, button span'))
                        .map(el => textOrEmpty(el)).filter(t => !!t);
                    let price = '';
                    let size = '';
                    const inner = button.querySelector('button');
                    const labelEls = inner ? Array.from(inner.querySelectorAll('label')).map(el => textOrEmpty(el)).filter(t => !!t) : [];
                    if (labelEls.length > 0) { price = extractPriceText(labelEls[0]); }
                    if (labelEls.length > 1) { size = parseNumber(labelEls[1]); }
                    if (!price && inner) { price = extractPriceText(textOrEmpty(inner)); }
                    if (!price && labels.length > 0) { price = extractPriceText(labels[0]); }
                    if (!size && labels.length > 1) { size = parseNumber(labels[1]); }
                    if (!price) {
                        const btn = button.querySelector('.bet-button-price');
                        price = extractPriceText(textOrEmpty(btn));
                    }
                    return { price: price, size: size };
                });
            };
            const result = {
                cloth: queryText('.runner-number'),
                draw: queryText('.draw'),
                horse: queryText('.name .runner-name'),
                jockey: queryText('.name .jockey-name')
            };
            const readSelectionId = () => {
                const attrs = ['bet-selection-id', 'data-selection-id', 'data-selection-key', 'data-selection-uid', 'data-selectionid', 'data-runner-id'];
                for (const attr of attrs) {
                    const value = row.getAttribute && row.getAttribute(attr);
                    if (value) return value;
                    const child = row.querySelector('[' + attr + ']');
                    if (child) { const v = child.getAttribute(attr); if (v) return v; }
                }
                return '';
            };
            result.selectionId = readSelectionId();
            for (const type of ['back', 'lay']) {
                const buttons = readButton(type);
                for (let i = 0; i < 3; i++) {
                    const entry = buttons[i] || { price: '', size: '' };
                    result[type + (i + 1)] = entry.price;
                    result[type + 'Size' + (i + 1)] = entry.size;
                }
            }
            return result;
        ";

        internal const string HeaderScript = @"
            const text = sel => { const el = document.querySelector(sel); return el ? (el.textContent || '').trim() : ''; };
            const first = sels => { for (const s of sels) { const t = text(s); if (t) return t; } return ''; };
            return JSON.stringify({
                title: first(['[data-testid=\'marketTitle\']','[data-testid=\'market-title\']','[data-testid=\'eventTitle\']','h1[data-testid=\'marketTitle\']','.market-title','.page-title h1']),
                venueText: text('.venue-name'),
                eventDateText: text('.event-date'),
                raceDetailsText: first(['.market-name','[data-testid=\'marketName\']','[data-testid=\'market-name\']','[data-testid=\'marketDescription\']']),
                offTimeText: text('[data-testid=\'startTime\']'),
                backBookText: text('.rh-back-book-percentage-label'),
                layBookText: text('.rh-lay-book-percentage-label'),
                totalMatchedText: first(['.total-matched','.market-matched .total-matched','.market-matched']),
                projectedSpText: first(['.projected-sp','[data-testid=\'projected-sp\']','.projected-odds','[data-testid*=\'projected\']']),
                documentTitle: document.title || ''
            });
        ";

        internal static decimal? ParseAmount(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            string normalized = text.Replace(",", string.Empty).Replace("\u00a0", " ").Trim();
            var match = Regex.Match(normalized, @"(-?\d+(?:\.\d+)?)\s*([kKmM])?");
            if (!match.Success || !decimal.TryParse(match.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }

            if (match.Groups[2].Success)
            {
                char suffix = char.ToLowerInvariant(match.Groups[2].Value[0]);
                if (suffix == 'k') value *= 1_000m;
                if (suffix == 'm') value *= 1_000_000m;
            }

            return value;
        }

        internal static string? ExtractMarketId(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return null;
            }

            var match = Regex.Match(
                url,
                @"(?:/market/|marketId=)(?<id1>[0-9.]+)|(?:betting-)(?<id2>\d+)");
            if (match.Groups["id1"].Success)
            {
                return match.Groups["id1"].Value;
            }
            if (match.Groups["id2"].Success)
            {
                return match.Groups["id2"].Value;
            }
            return null;
        }
    }
}
