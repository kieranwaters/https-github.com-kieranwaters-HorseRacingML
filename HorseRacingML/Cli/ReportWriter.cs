using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HorseRacingML.Cli
{
    /// <summary>
    /// The one place CLI benchmark commands write JSON reports to disk.
    /// Previously each command site hand-wrote the same
    /// File.WriteAllText(Serialize(...)) boilerplate.
    /// </summary>
    internal static class ReportWriter
    {
        private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

        private static readonly JsonSerializerOptions IndentedNamedFloats = new()
        {
            WriteIndented = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        public static void WriteJson(string path, object payload)
            => File.WriteAllText(path, JsonSerializer.Serialize(payload, Indented));

        public static void WriteJsonReport(string path, object payload)
            => File.WriteAllText(path, JsonSerializer.Serialize(payload, IndentedNamedFloats));
    }
}
