using System.Globalization;

namespace Aktop.Readers.Linux;

internal static class ProcPidStatus
{
    public static uint? ParseRealUid(string text)
    {
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (!line.StartsWith("Uid:", StringComparison.Ordinal))
                continue;

            var ids = line[4..].Trim();
            var separator = ids.IndexOfAny(' ', '\t');
            return uint.Parse(separator < 0 ? ids : ids[..separator], CultureInfo.InvariantCulture);
        }
        return null;
    }
}
