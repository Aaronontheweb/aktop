using System.Globalization;

namespace Aktop.Readers.Linux;

internal static class CpuInfo
{
    public static string? Parse(string text)
    {
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var separator = line.IndexOf(':');
            if (separator >= 0 && line[..separator].Trim().SequenceEqual("model name"))
            {
                var model = line[(separator + 1)..].Trim();
                if (!model.IsEmpty)
                    return model.ToString();
            }
        }
        return null;
    }

    public static double? ParseMegahertz(string text)
    {
        double total = 0;
        var count = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var separator = line.IndexOf(':');
            if (separator >= 0 && line[..separator].Trim().SequenceEqual("cpu MHz") &&
                double.TryParse(line[(separator + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var megahertz) &&
                double.IsFinite(megahertz) && megahertz > 0)
            {
                total += megahertz;
                count++;
            }
        }
        return count > 0 ? total / count : null;
    }
}
