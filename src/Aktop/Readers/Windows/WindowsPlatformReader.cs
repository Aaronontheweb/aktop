using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsPlatformReader : IPlatformReader
{
    private const ushort AllProcessorGroups = 0xffff;
    private const byte Workstation = 1;
    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string ProcessorKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";

    public unsafe PlatformInfo Read()
    {
        var version = new OsVersion { Size = (uint)sizeof(OsVersion) };
        var status = RtlGetVersion(ref version);
        if (status != 0)
            throw new InvalidOperationException($"RtlGetVersion failed with NTSTATUS 0x{status:X8}.");

        var coreCount = GetActiveProcessorCount(AllProcessorGroups);
        if (coreCount == 0)
            throw WindowsError.Failure(nameof(GetActiveProcessorCount));

        var bootTime = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(GetTickCount64());
        var osName = WindowsVersionName.Format(version.Major, version.Build, version.ProductType == Workstation,
            ReadRegistryString(CurrentVersionKey, "ProductName"), ReadRegistryString(CurrentVersionKey, "DisplayVersion"));
        return new PlatformInfo(osName, $"{version.Major}.{version.Minor}.{version.Build}",
            RuntimeInformation.OSArchitecture.ToString(), ReadRegistryString(ProcessorKey, "ProcessorNameString"),
            checked((int)coreCount), bootTime)
        {
            CpuShape = WindowsCpuTopology.Read(),
            BatteryLimit = "Battery shows n/a when Windows power status is unavailable or reports an unknown battery.",
            Limits =
            [
                "Process I/O counts all file, device and network I/O, not only disk.",
                "Owner shows n/a for some system processes without admin rights.",
                "Windows has no load average, so that row is hidden.",
                "CPU temperatures show n/a because Windows has no standard unprivileged per-core API.",
                "CPU speed shows n/a if Windows power information is unavailable.",
                "Free memory and disk busy time show n/a if Windows performance counters are unavailable.",
                "Swap shows n/a because Windows commit counters include memory that has never been paged out.",
                "Network use per process needs extra rights, so aktop leaves it out."
            ]
        };
    }

    private static string? ReadRegistryString(string path, string name)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            return (key?.GetValue(name) as string)?.Trim();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (SecurityException)
        {
            return null;
        }
    }

    // RTL_OSVERSIONINFOEXW
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct OsVersion
    {
        public uint Size;
        public uint Major;
        public uint Minor;
        public uint Build;
        public uint PlatformId;
        public fixed ushort ServicePack[128];
        public ushort ServicePackMajor;
        public ushort ServicePackMinor;
        public ushort SuiteMask;
        public byte ProductType;
        public byte Reserved;
    }

    [LibraryImport("ntdll.dll")]
    private static partial int RtlGetVersion(ref OsVersion version);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetActiveProcessorCount(ushort group);

    [LibraryImport("kernel32.dll")]
    private static partial ulong GetTickCount64();
}

internal static class WindowsVersionName
{
    public static string Format(uint major, uint build, bool workstation, string? productName, string? displayVersion)
    {
        var name = string.IsNullOrWhiteSpace(productName) ? null : productName;
        if (workstation && major == 10)
        {
            var family = build >= 22000 ? "Windows 11" : "Windows 10";
            // The Windows 11 registry can still report Windows 10. Keep the edition suffix.
            if (name?.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase) == true ||
                name?.StartsWith("Windows 11", StringComparison.OrdinalIgnoreCase) == true)
                name = family + name["Windows 10".Length..];
            else
                name ??= family;
        }

        name ??= workstation ? "Windows" : "Windows Server";
        return string.IsNullOrWhiteSpace(displayVersion) ? name : $"{name} {displayVersion}";
    }
}
