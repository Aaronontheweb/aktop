using Aktop.Readers;
using Aktop.Actors;

namespace Aktop;

internal static class Display
{
    public static string CpuShape(PlatformInfo platform)
    {
        var threads = platform.LogicalCores == 1 ? "1 thread" : $"{platform.LogicalCores} threads";
        if (platform.CpuShape.Physical is not { } physical)
            return threads;

        var cores = physical == 1 ? "1 core" : $"{physical} cores";
        if (platform.CpuShape is { Performance: { } performance, Efficiency: { } efficiency })
            cores += $" ({performance} performance, {efficiency} efficiency)";
        return physical == platform.LogicalCores ? cores : $"{cores}, {threads}";
    }

    public static string BatteryTime(TimeSpan remaining)
    {
        var hours = (long)remaining.TotalHours;
        return hours > 0 ? $"{hours} h {remaining.Minutes} m" : $"{remaining.Minutes} m";
    }

    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];

    public static string Percent(double? value, string format = "F0") =>
        value is { } number ? $"{number.ToString(format)}%" : "n/a";

    public static double? Millicores(double? percent) => percent * 10;

    // A process's share of the whole machine: 100% means every logical core is busy.
    public static double? MachinePercent(double? corePercent, int logicalCores) => corePercent / Math.Max(logicalCores, 1);
    public static string MillicoreText(double? value) => value is { } number ? $"{number:N0}m" : "n/a";

    public static string Count(double? value) => value is { } number ? $"{number:N0}" : "n/a";
    public static string Bytes(double? value) => value is { } number ? Size(number) : "n/a";
    public static string Rate(double? value) => value is { } number ? Size(number) + "/s" : "n/a";
    public static string Gigahertz(double? megahertz) => megahertz is { } value ? $"{value / 1000:F1} GHz" : "n/a";
    public static string Celsius(double? celsius) => celsius is { } value ? $"{value:F0} °C" : "n/a";
    public static double? Fraction(ulong? part, ulong? total) => total > 0 ? (double?)part / total : null;

    public static double? Io(ProcessUsage process) => Io(process.ReadPerSecond, process.WrittenPerSecond);

    public static double? Io(double? read, double? written) => (read, written) switch
    {
        (null, null) => null,
        _ => (read ?? 0) + (written ?? 0)
    };

    public static string RateNumber(double? value, double scale) =>
        value is { } number ? (number / scale).ToString(number / scale < 100 ? "F1" : "N0") : "n/a";

    public static double UnitScale(double value) => Math.Pow(1000, UnitIndex(value));

    public static string Of(double? used, double? total, bool sharedUnit = false)
    {
        if (sharedUnit && used.HasValue && total is > 0)
        {
            var unitIndex = UnitIndex(total.Value);
            var scale = Math.Pow(1000, unitIndex);
            var format = unitIndex == 0 ? "F0" : "F1";
            return $"{(used.Value / scale).ToString(format)} of {(total.Value / scale).ToString(format)} {Units[unitIndex]}";
        }

        var a = Bytes(used);
        var b = Bytes(total);
        var unit = a.IndexOf(' ');
        return unit > 0 && b.EndsWith(a[unit..], StringComparison.Ordinal)
            ? $"{a[..unit]} of {b}"
            : $"{a} of {b}";
    }

    private static string Size(double bytes)
    {
        var unit = UnitIndex(bytes);
        bytes /= Math.Pow(1000, unit);
        return unit == 0 || bytes >= 100 ? $"{bytes:F0} {Units[unit]}" : $"{bytes:F1} {Units[unit]}";
    }

    private static int UnitIndex(double value)
    {
        var unit = 0;
        while (value >= 1000 && unit < Units.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return unit;
    }
}
