using System.Collections.Immutable;
using System.Globalization;

namespace Aktop.Readers.Linux;

internal union HwmonTemperature(CoreTemperature, PackageTemperature);
internal readonly record struct CoreTemperature(int CoreId, double Celsius);
internal readonly record struct PackageTemperature(double Celsius);

internal sealed class LinuxCpuTemperatureReader : ICpuTemperatureReader
{
    public CpuTemperatures ReadTemperatures()
    {
        var sensors = new List<CoreTemperature>();
        double? packagePeak = null;
        foreach (var device in LinuxCpuFiles.Entries("/sys/class/hwmon", "hwmon*", directories: true))
        {
            var driver = LinuxCpuFiles.ReadSensor(Path.Combine(device, "name"));
            if (driver is not ("coretemp" or "k10temp" or "zenpower"))
                continue;

            foreach (var input in LinuxCpuFiles.Entries(device, "temp*_input"))
            {
                var label = LinuxCpuFiles.ReadSensor(input[..^"_input".Length] + "_label");
                if (Parse(driver, label, LinuxCpuFiles.ReadSensor(input)) is not { } temperature)
                    continue;

                switch (temperature)
                {
                    case CoreTemperature core:
                        sensors.Add(core);
                        break;
                    case PackageTemperature sensor:
                        packagePeak = Hottest(packagePeak, sensor.Celsius);
                        break;
                }
            }
        }

        if (sensors.Count == 0)
            return new CpuTemperatures(ImmutableDictionary<string, double>.Empty, packagePeak);

        var topology = LinuxCpuFiles.CpuDirectories().Select(cpu => new LogicalCore(
            Path.GetFileName(cpu)[3..],
            LinuxCpuFiles.ReadSensor(Path.Combine(cpu, "topology/core_id")),
            LinuxCpuFiles.ReadSensor(Path.Combine(cpu, "topology/thread_siblings_list"))));
        return MapCores(sensors, topology, packagePeak);
    }

    public static CpuTemperatures MapCores(IEnumerable<CoreTemperature> sensors,
        IEnumerable<LogicalCore> topology, double? packagePeak)
    {
        var logicalCores = ImmutableDictionary.CreateBuilder<string, double>();
        var byCoreId = topology.ToLookup(core => ParseId(core.CoreId));
        foreach (var readings in sensors.GroupBy(sensor => sensor.CoreId))
        {
            var matches = byCoreId[readings.Key].ToArray();
            // Core IDs can repeat across sockets or dies. Use a reading only when
            // one sensor matches one physical core, including all its SMT siblings.
            if (readings.Count() == 1 && matches is [{ Siblings: { Length: > 0 } siblings }, ..] &&
                matches.All(core => core.Siblings == siblings))
            {
                foreach (var core in matches)
                    logicalCores.Add(core.Id, readings.First().Celsius);
            }
            else
            {
                packagePeak = Hottest(packagePeak, readings.Max(sensor => sensor.Celsius));
            }
        }
        return new CpuTemperatures(logicalCores.ToImmutable(), packagePeak);
    }

    internal readonly record struct LogicalCore(string Id, string? CoreId, string? Siblings);

    public static HwmonTemperature? Parse(string driver, string? label, string? input)
    {
        if (!long.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out var millidegrees))
            return null;

        var celsius = millidegrees / 1000d;
        if (driver == "coretemp")
        {
            if (label?.StartsWith("Core ", StringComparison.Ordinal) == true && ParseId(label.AsSpan(5)) is { } core)
                return new HwmonTemperature(new CoreTemperature(core, celsius));
            if (label?.StartsWith("Package id ", StringComparison.Ordinal) == true)
                return new HwmonTemperature(new PackageTemperature(celsius));
        }
        if (driver is "k10temp" or "zenpower" &&
            (label is "Tctl" or "Tdie" || label?.StartsWith("Tccd", StringComparison.Ordinal) == true))
            return new HwmonTemperature(new PackageTemperature(celsius));

        return null;
    }

    private static int? ParseId(ReadOnlySpan<char> value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;

    private static double Hottest(double? previous, double value) => Math.Max(previous ?? value, value);
}
