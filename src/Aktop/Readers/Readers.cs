using System.Collections.Immutable;

namespace Aktop.Readers;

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
internal readonly record struct CpuTime(ulong? Busy, ulong? Total);
internal readonly record struct CoreTime(string Id, CpuTime Time);
internal sealed record CpuCounters(CpuTime Total, ImmutableArray<CoreTime> Cores);
internal sealed record MemoryReading(ulong? UsedBytes, ulong? TotalBytes, ulong? SwapUsedBytes, ulong? SwapTotalBytes);
internal readonly record struct InterfaceCounters(string Id, ulong? ReceivedBytes, ulong? SentBytes);
internal sealed record NetworkCounters(TimeSpan Timestamp, ImmutableArray<InterfaceCounters> Interfaces);

internal sealed record VolumeCounters(
    TimeSpan Timestamp, string? InstanceId, string? Name, ulong? UsedBytes, ulong? TotalBytes,
    ulong? ReadBytes, ulong? WrittenBytes, TimeSpan? BusyTime);

internal sealed record ProcessCounters(
    TimeSpan Timestamp, DateTimeOffset? StartTime, string? Name, string? Owner, int? ThreadCount,
    TimeSpan? CpuTime, ulong? MemoryBytes, ulong? ReadBytes, ulong? WrittenBytes);

internal sealed record ReaderSet(
    ICpuReader Cpu, IMemoryReader Memory, INetworkReader Network, IVolumeReader Volumes, IProcessReader Processes)
{
    public static ReaderSet Select()
    {
        var unavailable = new UnavailableReaders();
        return new ReaderSet(unavailable, unavailable, unavailable, unavailable, unavailable);
    }
}

internal sealed class UnavailableReaders : ICpuReader, IMemoryReader, INetworkReader, IVolumeReader, IProcessReader
{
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
