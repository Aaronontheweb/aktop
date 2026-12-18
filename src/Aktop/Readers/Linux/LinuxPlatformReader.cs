using System.Runtime.InteropServices;

namespace Aktop.Readers.Linux;

internal sealed class LinuxPlatformReader : IPlatformReader
{
    public PlatformInfo Read()
    {
        var uptime = ProcUptime.Parse(LinuxFiles.ReadOptional("/proc/uptime") ?? "");
        var bootTime = uptime is { } elapsed ? DateTimeOffset.UtcNow - elapsed : LinuxCpuReader.ReadBootTime();
        var cpuInfo = LinuxFiles.ReadOptional("/proc/cpuinfo") ?? "";
        var (shape, logical) = LinuxCpuTopology.Read("/sys/devices/system/cpu", "/sys/devices", cpuInfo);
        return new PlatformInfo(
            OsRelease.Parse(LinuxFiles.ReadOptional("/etc/os-release") ?? ""),
            LinuxFiles.ReadOptional("/proc/sys/kernel/osrelease")?.Trim(),
            RuntimeInformation.OSArchitecture.ToString(),
            CpuInfo.Parse(cpuInfo),
            logical ?? Environment.ProcessorCount,
            bootTime)
        {
            CpuShape = shape,
            BatteryLimit = "Battery shows n/a when Linux power_supply data is unreadable or incomplete.",
            Limits =
            [
                "Disk I/O of other users' processes shows n/a without extra rights.",
                "CPU speed shows n/a when neither cpufreq nor /proc/cpuinfo reports it.",
                "CPU temperatures need readable coretemp, k10temp or zenpower sensors. Unmapped sensors only contribute to the package peak.",
                "Disk busy time needs readable block-device statistics.",
                "Network use per process needs extra rights, so aktop leaves it out."
            ]
        };
    }
}
