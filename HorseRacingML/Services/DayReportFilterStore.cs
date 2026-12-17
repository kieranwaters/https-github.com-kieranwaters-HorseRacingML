using System;
using System.IO;
using System.Text.Json;
using HorseRacingML.Models;

namespace HorseRacingML.Services
{
    /// <summary>
    /// Persists the last Day Report filter used from the report page so the
    /// pre-filtered Day Report action can score only qualifying races without
    /// requiring the filter to be re-entered.
    /// </summary>
    public static class DayReportFilterStore
    {
        private static readonly object Sync = new();
        private static readonly JsonSerializerOptions SerializerOptions = new()
        {
            WriteIndented = true
        };

        private static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "HorseRacingML",
            "day-report-filter.json");

        public static SimulatorFilterRequest? Load()
        {
            lock (Sync)
            {
                try
                {
                    if (!File.Exists(FilePath))
                    {
                        return null;
                    }

                    var json = File.ReadAllText(FilePath);
                    return JsonSerializer.Deserialize<SimulatorFilterRequest>(json, SerializerOptions);
                }
                catch
                {
                    // A corrupt/missing saved filter must not break the report.
                    return null;
                }
            }
        }

        public static void Save(SimulatorFilterRequest filter)
        {
            if (filter is null)
            {
                return;
            }

            lock (Sync)
            {
                string? temporaryPath = null;
                try
                {
                    var directory = Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrWhiteSpace(directory))
                    {
                        Directory.CreateDirectory(directory);
                    }

                    // Write to a sibling temp file and move into place so a
                    // crash mid-write cannot corrupt the saved filter.
                    temporaryPath = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
                    File.WriteAllText(
                        temporaryPath,
                        JsonSerializer.Serialize(filter, SerializerOptions));
                    File.Move(temporaryPath, FilePath, overwrite: true);
                    temporaryPath = null;
                }
                catch
                {
                    // Saving the preset is best-effort; the report still applies
                    // the submitted filter for the current request.
                    if (temporaryPath is not null)
                    {
                        try { File.Delete(temporaryPath); } catch { }
                    }
                }
            }
        }
    }
}
