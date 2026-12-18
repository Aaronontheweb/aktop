using System.Collections.Immutable;
using Aktop.Readers;

namespace Aktop.Tests;

internal sealed class FakeReaders : IPlatformReader, ICpuReader, IMemoryReader, INetworkReader, IVolumeReader, IProcessReader, IBatteryReader
{
    public static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;

    public volatile Func<BatteryReadResult> Battery = () => NoBattery.Instance;
    public volatile Func<CpuCounters> Cpu = () => new(default, []);
    public volatile Func<NetworkCounters> Network = () => new(default, []);
    public volatile Func<ImmutableArray<string>> VolumeList = () => [];
    public volatile Func<ImmutableArray<int>> ProcessList = () => [];
    public volatile Func<string, VolumeReadResult> Volume = _ => Gone.Instance;
    public volatile Func<int, ProcessReadResult> Process = _ => Gone.Instance;
    public volatile Func<int, string?> CommandLine = _ => null;

    public ReaderSet All
    {
        get
        {
            var unavailable = new UnavailableReaders();
            return new(this, this, this, this, this, this, unavailable, unavailable, unavailable, this);
        }
    }

    PlatformInfo IPlatformReader.Read() => new("Test OS", "1.0", "X64", "Test CPU", 4, Start);
    public BatteryReadResult ReadBattery() => Battery();
    CpuCounters ICpuReader.Read() => Cpu();
    NetworkCounters INetworkReader.Read() => Network();
    MemoryReading IMemoryReader.Read() => new(null, null, null, null);
    public ImmutableArray<string> ListVolumes() => VolumeList();
    public VolumeReadResult ReadVolume(string id) => Volume(id);
    public ImmutableArray<int> ListProcesses() => ProcessList();
    public ProcessReadResult ReadProcess(int pid, bool includeCommandLine = false) => Process(pid) switch
    {
        ProcessCounters reading => includeCommandLine ? reading with { CommandLine = CommandLine(pid) } : reading,
        Gone gone => gone
    };

    public static ProcessCounters ProcessSample(double seconds, DateTimeOffset? startTime, string? name,
        double? cpuSeconds, ulong? readBytes = null) =>
        new(TimeSpan.FromSeconds(seconds), startTime, name, null, null,
            cpuSeconds.HasValue ? TimeSpan.FromSeconds(cpuSeconds.Value) : null, null, readBytes, null);
}
