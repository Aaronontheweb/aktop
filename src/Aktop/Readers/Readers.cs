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
    ProcessReadResult ReadProcess(int pid);
}

// The compiler checks that each result switch handles both a reading and a gone item.
internal union VolumeReadResult(VolumeCounters, Gone);
internal union ProcessReadResult(ProcessCounters, Gone);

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
internal sealed record MemoryReading(
    ulong? UsedBytes, ulong? TotalBytes, ulong? SwapUsedBytes, ulong? SwapTotalBytes,
    ulong? AvailableBytes = null, ulong? CachedBytes = null);
// Errors and Drops are running totals since boot, shown as counts, not rates. Loopback stays out of totals.
internal readonly record struct InterfaceCounters(
    string Id, ulong? ReceivedBytes, ulong? SentBytes, ulong? Errors = null, ulong? Drops = null, bool IsLoopback = false);
internal sealed record NetworkCounters(TimeSpan Timestamp, ImmutableArray<InterfaceCounters> Interfaces);

internal sealed record VolumeCounters(
    TimeSpan Timestamp, string? InstanceId, string? Name, ulong? UsedBytes, ulong? TotalBytes,
    ulong? ReadBytes, ulong? WrittenBytes, TimeSpan? BusyTime);

internal sealed record ProcessCounters(
    TimeSpan Timestamp, DateTimeOffset? StartTime, string? Name, string? Owner, int? ThreadCount,
    TimeSpan? CpuTime, ulong? MemoryBytes, ulong? ReadBytes, ulong? WrittenBytes);

internal sealed record PlatformInfo(
    string? OsName, string? KernelVersion, string Architecture, string? CpuModel, int LogicalCores,
    DateTimeOffset? BootTime)
{
    public const string FullAccessUrl = "https://github.com/Aaronontheweb/aktop/blob/dev/docs/full-access.md";

    // What this OS won't show without extra rights, or doesn't have at all, in plain words.
    // These are fixed per OS, so they are stated once here rather than on every reading.
    public ImmutableArray<string> Limits { get; init; } = [];
}

internal sealed record ReaderSet(
    IPlatformReader Platform, ICpuReader Cpu, IMemoryReader Memory, INetworkReader Network,
    IVolumeReader Volumes, IProcessReader Processes)
{
    // Each OS gets its readers here, once, at startup. Each slot is replaced by that OS's PR.
    public static ReaderSet Select()
    {
        if (OperatingSystem.IsLinux())
            return new ReaderSet(
                new Linux.LinuxPlatformReader(), new Linux.LinuxCpuReader(), new Linux.LinuxMemoryReader(),
                new Linux.LinuxNetworkReader(), new Linux.LinuxVolumeReader(), new Linux.LinuxProcessReader());

        if (OperatingSystem.IsWindows())
            return new ReaderSet(
                new Windows.WindowsPlatformReader(), new Windows.WindowsCpuReader(), new Windows.WindowsMemoryReader(),
                new Windows.WindowsNetworkReader(), new Windows.WindowsVolumeReader(), new Windows.WindowsProcessReader());

        if (OperatingSystem.IsMacOS())
            return new ReaderSet(
                new MacOS.MacOSPlatformReader(), new MacOS.MacOSCpuReader(), new MacOS.MacOSMemoryReader(),
                new MacOS.MacOSNetworkReader(), new MacOS.MacOSVolumeReader(), new MacOS.MacOSProcessReader());

        return Unavailable();
    }

    public static ReaderSet Unavailable()
    {
        var unavailable = new UnavailableReaders();
        return new ReaderSet(unavailable, unavailable, unavailable, unavailable, unavailable, unavailable);
    }
}

internal sealed class UnavailableReaders
    : IPlatformReader, ICpuReader, IMemoryReader, INetworkReader, IVolumeReader, IProcessReader
{
    PlatformInfo IPlatformReader.Read() => new(
        null, null, RuntimeInformation.OSArchitecture.ToString(), null, Environment.ProcessorCount, null)
    {
        Limits = ["aktop can't read this OS yet, so every value shows n/a."]
    };
    CpuCounters ICpuReader.Read() => new(default, []);
    MemoryReading IMemoryReader.Read() => new(null, null, null, null);
    NetworkCounters INetworkReader.Read() => new(default, []);
    public ImmutableArray<string> ListVolumes() => [];
    public VolumeReadResult ReadVolume(string id) =>
        new VolumeCounters(default, null, null, null, null, null, null, null);
    public ImmutableArray<int> ListProcesses() => [];
    public ProcessReadResult ReadProcess(int pid) =>
        new ProcessCounters(default, null, null, null, null, null, null, null, null);
}
