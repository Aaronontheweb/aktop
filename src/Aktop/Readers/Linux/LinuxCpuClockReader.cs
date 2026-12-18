using System.Globalization;

namespace Aktop.Readers.Linux;

internal sealed class LinuxCpuClockReader : ICpuClockReader
{
    public double? ReadMegahertz() =>
        AverageMegahertz(LinuxCpuFiles.CpuDirectories().Select(cpu =>
            LinuxCpuFiles.ReadSensor(Path.Combine(cpu, "cpufreq/scaling_cur_freq"))))
        ?? CpuInfo.ParseMegahertz(LinuxFiles.ReadOptional("/proc/cpuinfo") ?? "");

    public static double? AverageMegahertz(IEnumerable<string?> values) => values
        .Select(value => ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var kilohertz)
                         && kilohertz > 0 ? (double?)kilohertz / 1000 : null)
        .Average();
}

internal static class LinuxCpuFiles
{
    public static IEnumerable<string> CpuDirectories(string directory = "/sys/devices/system/cpu") =>
        Entries(directory, "cpu*", directories: true)
            .Where(path => int.TryParse(Path.GetFileName(path).AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out _));

    public static string[] Entries(string directory, string pattern, bool directories = false)
    {
        try
        {
            return directories ? Directory.GetDirectories(directory, pattern) : Directory.GetFiles(directory, pattern);
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    public static string? ReadSensor(string path)
    {
        try
        {
            return LinuxFiles.ReadOptional(path)?.Trim();
        }
        catch (IOException error) when (error.HResult is 6 or 19 or 61) // ENXIO, ENODEV, ENODATA
        {
            return null;
        }
    }
}
