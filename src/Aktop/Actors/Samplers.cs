using System.Collections.Immutable;
using Akka.Actor;
using Aktop.Readers;

namespace Aktop.Actors;

internal sealed record CpuUsage(
    double? TotalPercent, double? UserPercent, double? SystemPercent, ImmutableArray<CoreUsage> Cores) : SamplerReading
{
    public TimeSpan SampleInterval { get; init; } = TimeSpan.FromSeconds(1);
}
internal readonly record struct CoreUsage(string Id, double? Percent);
internal sealed record MemorySample(MemoryReading Reading) : SamplerReading;
internal sealed record NetworkUsage(
    double? ReceivedPerSecond, double? SentPerSecond, ImmutableArray<InterfaceUsage> Interfaces) : SamplerReading;
internal readonly record struct InterfaceUsage(
    string Id, double? ReceivedPerSecond, double? SentPerSecond, ulong? Errors = null, ulong? Drops = null,
    bool IsLoopback = false);
internal sealed record VolumeUsage(
    string Id, string? Name, ulong? UsedBytes, ulong? TotalBytes,
    double? ReadPerSecond, double? WrittenPerSecond, double? BusyPercent) : SamplerReading;
internal sealed record ProcessUsage(
    int Pid, DateTimeOffset? StartTime, string? Name, string? Owner, int? ThreadCount, ulong? MemoryBytes,
    double? CpuPercent, double? ReadPerSecond, double? WrittenPerSecond, string? CommandLine = null, int? ParentPid = null) : SamplerReading;

internal sealed class CpuSampler(ICpuReader reader, IActorRef dashboard, TimeSpan interval) : PollingActor(interval)
{
    private CpuTime _previousTotal;
    private Dictionary<string, CpuTime> _previousCores = new();

    protected override bool Read()
    {
        var reading = reader.Read();
        var cores = ImmutableArray.CreateBuilder<CoreUsage>(reading.Cores.Length);
        foreach (var core in reading.Cores)
            cores.Add(new CoreUsage(core.Id, Percent(core.Time, _previousCores.GetValueOrDefault(core.Id))));

        var (now, before) = (reading.Total, _previousTotal);
        dashboard.Tell(new CpuUsage(
            Percent(now, before),
            Share(now.User, before.User, now, before),
            Share(now.System, before.System, now, before),
            cores.MoveToImmutable()) { SampleInterval = PollInterval });
        _previousTotal = reading.Total;
        _previousCores = reading.Cores.ToDictionary(core => core.Id, core => core.Time);
        return true;
    }

    private static double? Percent(CpuTime current, CpuTime previous) =>
        Share(current.Busy, previous.Busy, current, previous);

    // The part's share of all CPU time that passed between two readings.
    private static double? Share(ulong? part, ulong? previousPart, CpuTime current, CpuTime previous)
    {
        var used = Rates.Delta(part, previousPart);
        var total = Rates.Delta(current.Total, previous.Total);
        return total > 0 && used <= total ? 100 * used / total : null;
    }
}

internal sealed class MemorySampler(IMemoryReader reader, IActorRef dashboard, TimeSpan interval) : PollingActor(interval)
{
    protected override bool Read()
    {
        dashboard.Tell(new MemorySample(reader.Read()));
        return true;
    }
}

internal sealed class NetworkSampler(INetworkReader reader, IActorRef dashboard, TimeSpan interval) : PollingActor(interval)
{
    private TimeSpan _previousTimestamp;
    private Dictionary<string, InterfaceCounters> _previousInterfaces = new();

    protected override bool Read()
    {
        var reading = reader.Read();
        var elapsed = reading.Timestamp - _previousTimestamp;
        var interfaces = ImmutableArray.CreateBuilder<InterfaceUsage>(reading.Interfaces.Length);
        double? received = reading.Interfaces.IsEmpty ? null : 0;
        double? sent = reading.Interfaces.IsEmpty ? null : 0;

        foreach (var current in reading.Interfaces)
        {
            var previous = _previousInterfaces.GetValueOrDefault(current.Id);
            var row = new InterfaceUsage(current.Id,
                Rates.PerSecond(current.ReceivedBytes, previous.ReceivedBytes, elapsed),
                Rates.PerSecond(current.SentBytes, previous.SentBytes, elapsed),
                current.Errors, current.Drops, current.IsLoopback);

            interfaces.Add(row);
            if (row.IsLoopback)
                continue;

            received += row.ReceivedPerSecond;
            sent += row.SentPerSecond;
        }

        dashboard.Tell(new NetworkUsage(received, sent, interfaces.MoveToImmutable()));
        _previousInterfaces = reading.Interfaces.ToDictionary(row => row.Id);
        _previousTimestamp = reading.Timestamp;
        return true;
    }
}

internal sealed class VolumeSampler(
    IVolumeReader reader, string id, IActorRef dashboard, TimeSpan interval, SetRefreshInterval refresh)
    : PollingActor(interval, refresh)
{
    // A restarted actor learns these again from its next read.
    private string? _instanceId;
    private VolumeCounters? _previous;

    protected override bool Read() => reader.ReadVolume(id) switch
    {
        VolumeCounters reading => Report(reading),
        Gone => false
    };

    private bool Report(VolumeCounters reading)
    {
        // Same path, different volume: this one is gone. The scanner starts a new actor.
        if (_instanceId is { } known && reading.InstanceId is { } current && known != current)
            return false;

        _instanceId ??= reading.InstanceId;

        var elapsed = reading.Timestamp - (_previous?.Timestamp ?? reading.Timestamp);
        dashboard.Tell(new VolumeUsage(id, reading.Name, reading.UsedBytes, reading.TotalBytes,
            Rates.PerSecond(reading.ReadBytes, _previous?.ReadBytes, elapsed),
            Rates.PerSecond(reading.WrittenBytes, _previous?.WrittenBytes, elapsed),
            Rates.BusyPercent(reading, _previous, elapsed)));

        _previous = reading;
        return true;
    }
}

internal sealed class ProcessSampler(
    IProcessReader reader, int pid, IActorRef dashboard, TimeSpan interval, SetRefreshInterval refresh)
    : PollingActor(interval, refresh, stagger: true)
{
    // A restarted actor learns these again from its next read.
    private DateTimeOffset? _startTime;
    private ProcessCounters? _previous;
    private (string? Name, string? Owner, string? CommandLine)? _identity;

    protected override bool Read() => Read(includeIdentity: _identity is null);

    private bool Read(bool includeIdentity) => reader.ReadProcess(pid, includeIdentity) switch
    {
        ProcessCounters reading => Report(reading, includeIdentity),
        Gone => false
    };

    private bool Report(ProcessCounters reading, bool includeIdentity)
    {
        // Same PID, different start time: the OS reused the PID. The scanner starts a new actor.
        if (_startTime is { } known && reading.StartTime is { } current && known != current)
            return false;

        _startTime ??= reading.StartTime;
        // An exec can change the name without changing the start time.
        if (!includeIdentity && reading.Name != _identity?.Name)
            return Read(includeIdentity: true);

        if (includeIdentity)
            _identity = (reading.Name, reading.Owner, reading.CommandLine);

        var elapsed = reading.StartTime.HasValue && _previous is { } previous
            ? reading.Timestamp - previous.Timestamp
            : TimeSpan.Zero;
        dashboard.Tell(new ProcessUsage(pid, reading.StartTime, reading.Name, _identity?.Owner, reading.ThreadCount,
            reading.MemoryBytes,
            Rates.TimePercent(reading.CpuTime, _previous?.CpuTime, elapsed),
            Rates.PerSecond(reading.ReadBytes, _previous?.ReadBytes, elapsed),
            Rates.PerSecond(reading.WrittenBytes, _previous?.WrittenBytes, elapsed), _identity?.CommandLine, reading.ParentPid));

        // Without a start time the next reading cannot be paired safely with this one.
        _previous = reading.StartTime.HasValue ? reading : null;
        return true;
    }
}

internal static class Rates
{
    public static double? Delta(ulong? current, ulong? previous) =>
        current is { } now && previous is { } before && now >= before ? now - before : null;

    public static double? PerSecond(ulong? current, ulong? previous, TimeSpan elapsed) =>
        elapsed > TimeSpan.Zero ? Delta(current, previous) / elapsed.TotalSeconds : null;

    public static double? TimePercent(TimeSpan? current, TimeSpan? previous, TimeSpan elapsed) =>
        elapsed > TimeSpan.Zero && current is { } now && previous is { } before && now >= before
            ? (now - before) / elapsed * 100
            : null;

    public static double? BusyPercent(VolumeCounters current, VolumeCounters? previous, TimeSpan elapsed)
    {
        var busy = current.BusyTime.HasValue
            ? TimePercent(current.BusyTime, previous?.BusyTime, elapsed)
            : 100 - TimePercent(current.IdleTime, previous?.IdleTime, elapsed);
        return busy is { } percent ? Math.Clamp(percent, 0, 100) : null;
    }
}
