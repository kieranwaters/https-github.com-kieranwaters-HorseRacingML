using System;
using System.Collections.Generic;
using System.Linq;
using HorseRacingML.Models;

namespace HorseRacingML.Services
{
    public sealed class DayReportState
    {
        /// <summary>
        /// Per-report lock guarding mutations of the shared report/filter
        /// model by concurrent recalculate/reparse requests.
        /// </summary>
        public object SyncRoot { get; } = new();

        public string Key { get; init; } = string.Empty;
        public DayReportViewModel Report { get; init; } = new();
        public SimulatorFilterRequest Filter { get; init; } = new();
        public IReadOnlyList<RacecardSnapshot>? Snapshots { get; init; }
        public DateTime SavedUtc { get; init; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Keeps the most recently generated Day Report models in memory so the
    /// per-race Recalculate AI odds / Reparse live odds buttons can update one
    /// race and redraw the full report without re-scraping every market.
    /// </summary>
    public static class DayReportStateStore
    {
        private const int MaxRetainedReports = 4;
        private static readonly object Sync = new();
        private static readonly Dictionary<string, DayReportState> States =
            new(StringComparer.OrdinalIgnoreCase);

        public static string Save(
            DayReportViewModel report,
            SimulatorFilterRequest filter,
            IReadOnlyList<RacecardSnapshot>? snapshots)
        {
            if (report is null) throw new ArgumentNullException(nameof(report));
            if (filter is null) throw new ArgumentNullException(nameof(filter));

            lock (Sync)
            {
                if (string.IsNullOrWhiteSpace(report.ReportKey))
                {
                    report.ReportKey = Guid.NewGuid().ToString("N");
                }

                var key = report.ReportKey;
                States[key] = new DayReportState
                {
                    Key = key,
                    Report = report,
                    Filter = filter,
                    Snapshots = snapshots,
                    SavedUtc = DateTime.UtcNow
                };

                foreach (var stale in States
                             .OrderByDescending(pair => pair.Value.SavedUtc)
                             .Skip(MaxRetainedReports)
                             .Select(pair => pair.Key)
                             .ToList())
                {
                    States.Remove(stale);
                }

                return key;
            }
        }

        public static DayReportState? Get(string? key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return null;
            }

            lock (Sync)
            {
                return States.TryGetValue(key, out var state) ? state : null;
            }
        }
    }
}
