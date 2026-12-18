using System.Globalization;

namespace Aktop.Readers.Linux;

internal static class ProcPidStat
{
    internal readonly record struct Counters(
        string? Name, TimeSpan? SinceBoot, TimeSpan? CpuTime, ulong? RssBytes, int? Threads, int? ParentPid);

    public static Counters Parse(string text, long ticksPerSecond, int pageSize)
    {
        var start = text.IndexOf('(');
        var end = text.LastIndexOf(')');
        if (start < 0 || end <= start)
            throw new FormatException("Missing process name in /proc/<pid>/stat.");

        // The suffix starts at field 3. Reserve one extra range for fields after RSS (field 24).
        var suffix = text.AsSpan(end + 1);
        Span<Range> fields = stackalloc Range[23];
        if (suffix.SplitAny(fields, " \t\n", StringSplitOptions.RemoveEmptyEntries) < 22)
            throw new FormatException("Missing process counters in /proc/<pid>/stat.");

        var parent = int.Parse(suffix[fields[4 - 3]], CultureInfo.InvariantCulture);
        var user = ulong.Parse(suffix[fields[14 - 3]], CultureInfo.InvariantCulture);
        var system = ulong.Parse(suffix[fields[15 - 3]], CultureInfo.InvariantCulture);
        var started = ulong.Parse(suffix[fields[22 - 3]], CultureInfo.InvariantCulture);
        var threads = int.Parse(suffix[fields[20 - 3]], CultureInfo.InvariantCulture);
        var pages = long.Parse(suffix[fields[24 - 3]], CultureInfo.InvariantCulture);
        return new Counters(text[(start + 1)..end],
            TimeSpan.FromSeconds((double)started / ticksPerSecond),
            TimeSpan.FromSeconds((double)(user + system) / ticksPerSecond),
            pages >= 0 ? (ulong)pages * (ulong)pageSize : null, threads, parent);
    }
}
