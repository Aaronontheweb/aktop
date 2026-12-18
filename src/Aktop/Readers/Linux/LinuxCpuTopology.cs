using System.Globalization;

namespace Aktop.Readers.Linux;

internal static class LinuxCpuTopology
{
    public static (CpuShape Shape, int? Logical) Read(string cpuRoot, string devicesRoot, string cpuInfo)
    {
        var online = Ranges(LinuxCpuFiles.ReadSensor(Path.Combine(cpuRoot, "online")));
        var performance = Ranges(LinuxCpuFiles.ReadSensor(Path.Combine(devicesRoot, "cpu_core/cpus")));
        var efficiency = Ranges(LinuxCpuFiles.ReadSensor(Path.Combine(devicesRoot, "cpu_atom/cpus")));
        var cores = new HashSet<(int Package, int Core)>();
        var performanceCores = new HashSet<(int, int)>();
        var efficiencyCores = new HashSet<(int, int)>();
        var incomplete = false;
        foreach (var path in LinuxCpuFiles.CpuDirectories(cpuRoot))
        {
            var cpu = int.Parse(Path.GetFileName(path).AsSpan(3), CultureInfo.InvariantCulture);
            if (online.Length > 0 && !Contains(online, cpu))
                continue;

            if (Id(LinuxCpuFiles.ReadSensor(Path.Combine(path, "topology/physical_package_id"))) is not { } package ||
                Id(LinuxCpuFiles.ReadSensor(Path.Combine(path, "topology/core_id"))) is not { } core)
            {
                incomplete = true;
                continue;
            }

            cores.Add((package, core));
            if (Contains(performance, cpu))
                performanceCores.Add((package, core));
            if (Contains(efficiency, cpu))
                efficiencyCores.Add((package, core));
        }

        var logical = online.Length > 0 ? online.Sum(range => range.Last - range.First + 1) : (int?)null;
        if (incomplete || cores.Count == 0)
            return (new(CountProcCores(cpuInfo)), logical);

        var hybrid = performanceCores.Count > 0 && efficiencyCores.Count > 0 &&
                     performanceCores.Count + efficiencyCores.Count == cores.Count &&
                     !performanceCores.Overlaps(efficiencyCores);
        return (hybrid ? new(cores.Count, performanceCores.Count, efficiencyCores.Count) : new(cores.Count), logical);
    }

    public static int? CountProcCores(string cpuInfo)
    {
        var cores = new HashSet<(int, int)>();
        int? package = null;
        int? core = null;
        foreach (var rawLine in cpuInfo.AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (line.IsEmpty)
            {
                if (package is { } p && core is { } c)
                    cores.Add((p, c));
                package = core = null;
                continue;
            }

            var separator = line.IndexOf(':');
            if (separator < 0)
                continue;

            var key = line[..separator].Trim();
            if (key.SequenceEqual("physical id"))
                package = Id(line[(separator + 1)..]);
            else if (key.SequenceEqual("core id"))
                core = Id(line[(separator + 1)..]);
        }

        if (package is { } lastPackage && core is { } lastCore)
            cores.Add((lastPackage, lastCore));
        return cores.Count > 0 ? cores.Count : null;
    }

    private static int? Id(ReadOnlySpan<char> text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id >= 0 ? id : null;

    private static (int First, int Last)[] Ranges(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var ranges = new List<(int, int)>();
        foreach (var item in text.Split(','))
        {
            var separator = item.IndexOf('-');
            var first = Id(separator < 0 ? item : item.AsSpan(0, separator));
            var last = separator < 0 ? first : Id(item.AsSpan(separator + 1));
            if (first is not { } start || last is not { } end || end < start)
                return [];
            ranges.Add((start, end));
        }
        return [.. ranges];
    }

    private static bool Contains((int First, int Last)[] ranges, int cpu) =>
        ranges.Any(range => cpu >= range.First && cpu <= range.Last);
}
