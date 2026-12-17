using System.Globalization;

namespace Aktop.Readers.Linux;

internal static class ProcUptime
{
    public static TimeSpan? Parse(string text)
    {
        var fields = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return fields.Length == 0 ? null : TimeSpan.FromSeconds(double.Parse(fields[0], CultureInfo.InvariantCulture));
    }
}
