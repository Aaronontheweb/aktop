using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Aktop.Readers;

// Read once at startup. A plain record will do: it never changes while the app runs.
internal interface IPlatformReader
{
    PlatformInfo Read();
}

internal interface ICpuReader
{
    CpuCounters Read();
}

internal interface ICpuClockReader
{
    double? ReadMegahertz();
}

internal interface ILoadAverageReader
{
    LoadAverage? ReadLoadAverage();
}

internal interface ICpuTemperatureReader
{
    CpuTemperatures ReadTemperatures();
}

internal interface IBatteryReader
{
    BatteryReadResult ReadBattery();
}

internal interface IMemoryReader
{
    MemoryReading Read();
}

internal interface INetworkReader
{
    NetworkCounters Read();
}

internal interface IVolumeReader
{
    ImmutableArray<string> ListVolumes();
    VolumeReadResult ReadVolume(string id);
}

internal interface IProcessReader
{
    ImmutableArray<int> ListProcesses();

    // Owner and CommandLine are filled when available only if includeIdentity is true.
    ProcessReadResult ReadProcess(int pid, bool includeIdentity = false);
}

// The compiler checks that each result switch handles both a reading and a gone item.
internal union VolumeReadResult(VolumeCounters, Gone);
internal union ProcessReadResult(ProcessCounters, Gone);
internal union BatteryReadResult(NoBattery, BatteryReading, Unavailable);

internal sealed record NoBattery
{
    public static NoBattery Instance { get; } = new();
}

internal sealed record Unavailable
{
    public static Unavailable Instance { get; } = new();
}

internal enum BatteryState { Charging, Discharging, Full, NotCharging }

internal sealed record BatteryReading(double Percent, BatteryState State, bool? OnAc, TimeSpan? Remaining = null);

internal readonly record struct CpuShape(int? Physical, int? Performance = null, int? Efficiency = null);

internal sealed record Gone
{
    public static Gone Instance { get; } = new();
}

// Null fields are unavailable, including when access is denied. An empty list starts no actors.
// Timestamp is monotonic elapsed time from a fixed origin chosen by the reader.
// Busy and Total drive the percentages. User and System split Busy, where the OS says how.
internal readonly record struct CpuTime(ulong? Busy, ulong? Total, ulong? User = null, ulong? System = null);
internal readonly record struct CoreTime(string Id, CpuTime Time);
internal sealed record CpuCounters(CpuTime Total, ImmutableArray<CoreTime> Cores);
internal readonly record struct LoadAverage(double OneMinute, double FiveMinutes, double FifteenMinutes);
internal sealed record CpuTemperatures(ImmutableDictionary<string, double> Cores, double? Package)
{
    public static CpuTemperatures Unavailable { get; } = new(ImmutableDictionary<string, double>.Empty, null);
    public double? Hottest => Cores.Values.Select(value => (double?)value).Append(Package).Max();
}

internal sealed record MemoryReading(
    ulong? UsedBytes, ulong? TotalBytes, ulong? SwapUsedBytes, ulong? SwapTotalBytes,
    ulong? AvailableBytes = null, ulong? CachedBytes = null, ulong? FreeBytes = null);
// Errors and Drops are running totals since boot, shown as counts, not rates. Loopback stays out of totals.
internal readonly record struct InterfaceCounters(
    string Id, ulong? ReceivedBytes, ulong? SentBytes, ulong? Errors = null, ulong? Drops = null, bool IsLoopback = false);
internal sealed record NetworkCounters(TimeSpan Timestamp, ImmutableArray<InterfaceCounters> Interfaces);

internal sealed record VolumeCounters(
    TimeSpan Timestamp, string? InstanceId, string? Name, ulong? UsedBytes, ulong? TotalBytes,
    ulong? ReadBytes, ulong? WrittenBytes, TimeSpan? BusyTime, TimeSpan? IdleTime = null);

internal sealed record ProcessCounters(
    TimeSpan Timestamp, DateTimeOffset? StartTime, string? Name, string? Owner, int? ThreadCount,
    TimeSpan? CpuTime, ulong? MemoryBytes, ulong? ReadBytes, ulong? WrittenBytes, string? CommandLine = null, int? ParentPid = null);

internal sealed record PlatformInfo(
    string? OsName, string? KernelVersion, string Architecture, string? CpuModel, int LogicalCores,
    DateTimeOffset? BootTime)
{
    public CpuShape CpuShape { get; init; }
    public string BatteryLimit { get; init; } = "Battery shows n/a when power information is unavailable.";

    public const string FullAccessUrl = "https://github.com/Aaronontheweb/aktop/blob/dev/docs/full-access.md";

    // What this OS won't show without extra rights, or doesn't have at all, in plain words.
    // These are fixed per OS, so they are stated once here rather than on every reading.
    public ImmutableArray<string> Limits { get; init; } = [];
}

internal sealed record ReaderSet(
    IPlatformReader Platform, ICpuReader Cpu, IMemoryReader Memory, INetworkReader Network,
    IVolumeReader Volumes, IProcessReader Processes, ICpuClockReader CpuClock,
    ILoadAverageReader LoadAverage, ICpuTemperatureReader CpuTemperature, IBatteryReader Battery)
{
    // Each OS gets its readers here, once, at startup. Each slot is replaced by that OS's PR.
    public static ReaderSet Select()
    {
        if (OperatingSystem.IsLinux())
            return new ReaderSet(
                new Linux.LinuxPlatformReader(), new Linux.LinuxCpuReader(), new Linux.LinuxMemoryReader(),
                new Linux.LinuxNetworkReader(), new Linux.LinuxVolumeReader(), new Linux.LinuxProcessReader(),
                new Linux.LinuxCpuClockReader(), new UnixLoadAverageReader(), new Linux.LinuxCpuTemperatureReader(), new Linux.LinuxBatteryReader());

        if (OperatingSystem.IsWindows())
            return new ReaderSet(
                new Windows.WindowsPlatformReader(), new Windows.WindowsCpuReader(), new Windows.WindowsMemoryReader(),
                new Windows.WindowsNetworkReader(), new Windows.WindowsVolumeReader(), new Windows.WindowsProcessReader(),
                new Windows.WindowsCpuClockReader(), new UnavailableReaders(), new UnavailableReaders(), new Windows.WindowsBatteryReader());

        if (OperatingSystem.IsMacOS())
            return new ReaderSet(
                new MacOS.MacOSPlatformReader(), new MacOS.MacOSCpuReader(), new MacOS.MacOSMemoryReader(),
                new MacOS.MacOSNetworkReader(), new MacOS.MacOSVolumeReader(), new MacOS.MacOSProcessReader(),
                new MacOS.MacOSCpuClockReader(), new UnixLoadAverageReader(), new UnavailableReaders(), new MacOS.MacOSBatteryReader());

        return Unavailable();
    }

    public static ReaderSet Unavailable()
    {
        var unavailable = new UnavailableReaders();
        return new ReaderSet(unavailable, unavailable, unavailable, unavailable, unavailable, unavailable,
            unavailable, unavailable, unavailable, unavailable);
    }
}

internal sealed class UnavailableReaders
    : IPlatformReader, ICpuReader, IMemoryReader, INetworkReader, IVolumeReader, IProcessReader,
      ICpuClockReader, ILoadAverageReader, ICpuTemperatureReader, IBatteryReader
{
    PlatformInfo IPlatformReader.Read() => new(
        null, null, RuntimeInformation.OSArchitecture.ToString(), null, Environment.ProcessorCount, null)
    {
        Limits = ["aktop can't read this OS yet, so every value shows n/a."]
    };
    CpuCounters ICpuReader.Read() => new(default, []);
    public BatteryReadResult ReadBattery() => Unavailable.Instance;
    public double? ReadMegahertz() => null;
    public LoadAverage? ReadLoadAverage() => null;
    public CpuTemperatures ReadTemperatures() => CpuTemperatures.Unavailable;
    MemoryReading IMemoryReader.Read() => new(null, null, null, null);
    NetworkCounters INetworkReader.Read() => new(default, []);
    public ImmutableArray<string> ListVolumes() => [];
    public VolumeReadResult ReadVolume(string id) =>
        new VolumeCounters(default, null, null, null, null, null, null, null);
    public ImmutableArray<int> ListProcesses() => [];
    public ProcessReadResult ReadProcess(int pid, bool includeIdentity = false) =>
        new ProcessCounters(default, null, null, null, null, null, null, null, null);
}
