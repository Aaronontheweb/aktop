using System.Collections.Immutable;
using System.Globalization;

namespace Aktop.Readers.Linux;

internal sealed class LinuxCpuReader : ICpuReader
{
    private const string Path = "/proc/stat";

    public CpuCounters Read() => Parse(LinuxFiles.ReadOptional(Path) ?? "");

    public static CpuCounters Parse(string text)
    {
        CpuTime total = default;
        var cores = ImmutableArray.CreateBuilder<CoreTime>();
        foreach (var rawLine in text.AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("cpu", StringComparison.Ordinal))
                continue;

            var separator = line.IndexOfAny(' ', '\t');
            var id = line[3..separator];
            var time = ParseTime(line[(separator + 1)..]);
            if (id.IsEmpty)
                total = time;
            else
                cores.Add(new CoreTime(id.ToString(), time));
        }
        return new CpuCounters(total, cores.ToImmutable());
    }

    private static CpuTime ParseTime(ReadOnlySpan<char> text)
    {
        Span<Range> fields = stackalloc Range[9];
        var count = text.SplitAny(fields, " \t", StringSplitOptions.RemoveEmptyEntries);
        Span<ulong> ticks = stackalloc ulong[8];
        ticks.Clear();
        // Linux already includes guest and guest_nice in user and nice.
        for (var i = 0; i < Math.Min(count, ticks.Length); i++)
            ticks[i] = ulong.Parse(text[fields[i]], CultureInfo.InvariantCulture);

        if (count < 4)
            throw new FormatException("Missing CPU counters in /proc/stat.");

        var user = ticks[0] + ticks[1];
        var system = ticks[2] + ticks[5] + ticks[6];
        var busy = user + system + ticks[7]; // steal
        return new CpuTime(busy, busy + ticks[3] + ticks[4], user, system);
    }

    public static DateTimeOffset? ReadBootTime() => ParseBootTime(LinuxFiles.ReadOptional(Path) ?? "");

    public static DateTimeOffset? ParseBootTime(string text)
    {
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (line.StartsWith("btime ", StringComparison.Ordinal))
                return DateTimeOffset.FromUnixTimeSeconds(long.Parse(line[6..], CultureInfo.InvariantCulture));
        }
        return null;
    }
}
