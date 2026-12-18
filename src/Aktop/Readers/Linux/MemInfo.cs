using System.Globalization;

namespace Aktop.Readers.Linux;

internal sealed class LinuxMemoryReader : IMemoryReader
{
    public MemoryReading Read() => Parse(LinuxFiles.ReadOptional("/proc/meminfo") ?? "");

    public static MemoryReading Parse(string text)
    {
        ulong? total = null, available = null, cached = null, free = null, swapTotal = null, swapFree = null;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var separator = line.IndexOf(':');
            if (separator < 0)
                continue;

            var value = line[(separator + 1)..].Trim();
            switch (line[..separator])
            {
                case "MemTotal":
                    total = ParseBytes(value);
                    break;
                case "MemAvailable":
                    available = ParseBytes(value);
                    break;
                case "Cached":
                    cached = ParseBytes(value);
                    break;
                case "MemFree":
                    free = ParseBytes(value);
                    break;
                case "SwapTotal":
                    swapTotal = ParseBytes(value);
                    break;
                case "SwapFree":
                    swapFree = ParseBytes(value);
                    break;
            }
        }

        return new MemoryReading(total - available, total, swapTotal - swapFree, swapTotal, available, cached, free);
    }

    private static ulong ParseBytes(ReadOnlySpan<char> value) =>
        ulong.Parse(value[..value.IndexOfAny(' ', '\t')], CultureInfo.InvariantCulture) * 1024;
}
