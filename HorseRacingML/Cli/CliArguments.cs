using System;
using System.Globalization;

namespace HorseRacingML.Cli
{
    /// <summary>
    /// Single implementation of the <c>--flag value</c> parsing that Program.cs
    /// previously re-implemented in ~24 near-identical local helpers. Unlike
    /// the old copies, a following flag is never mistaken for a value:
    /// <c>--id --output x</c> yields null for <c>--id</c> instead of the
    /// literal string "--output".
    /// </summary>
    internal static class CliArguments
    {
        public static bool HasFlag(string[] arguments, string name)
            => Array.FindIndex(
                arguments,
                argument => string.Equals(argument, name, StringComparison.OrdinalIgnoreCase)) >= 0;

        public static string? ReadOption(string[] arguments, string name)
        {
            var index = Array.FindIndex(
                arguments,
                argument => string.Equals(argument, name, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 1 >= arguments.Length)
            {
                return null;
            }

            var next = arguments[index + 1];
            return next.StartsWith("--", StringComparison.Ordinal) ? null : next;
        }

        public static int? ReadInt(string[] arguments, string name)
            => int.TryParse(ReadOption(arguments, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;

        public static double? ReadDouble(string[] arguments, string name)
            => double.TryParse(ReadOption(arguments, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                ? value
                : null;

        public static bool? ReadBool(string[] arguments, string name)
            => bool.TryParse(ReadOption(arguments, name), out var value) ? value : null;

        public static DateTime? ReadDate(string[] arguments, string name)
            => DateTime.TryParseExact(
                ReadOption(arguments, name),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var value)
                ? value.Date
                : null;
    }
}
