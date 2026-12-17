using System.Collections.Immutable;
using System.Diagnostics;
using Aktop.Readers;

namespace Aktop.Actors;

internal readonly record struct HistoryPoint(long Timestamp, double? Value);

internal sealed record DashboardFrame(
    long Sequence,
    CpuUsage? Cpu, MemoryReading? Memory, NetworkUsage? Network,
    ImmutableArray<VolumeUsage> Volumes, ImmutableArray<ProcessUsage> Processes,
    ImmutableArray<HistoryPoint> CpuHistory, ImmutableArray<HistoryPoint> MemoryHistory,
    ImmutableArray<HistoryPoint> ReceivedHistory, ImmutableArray<HistoryPoint> SentHistory);

// Everything the dashboard knows about the computer, kept apart from the actor so tests can drive it
// without an actor system or a clock. Each method returns a new state; timestamps come from the caller.
internal sealed record DashboardState
{
    public static readonly TimeSpan HistoryLength = TimeSpan.FromSeconds(60);
    public static DashboardState Empty { get; } = new();

    public CpuUsage? Cpu { get; private init; }
    public MemoryReading? Memory { get; private init; }
    public NetworkUsage? Network { get; private init; }
    public ImmutableSortedDictionary<string, VolumeUsage> Volumes { get; private init; } =
        ImmutableSortedDictionary.Create<string, VolumeUsage>(StringComparer.Ordinal);
    public ImmutableSortedDictionary<int, ProcessUsage> Processes { get; private init; } =
        ImmutableSortedDictionary<int, ProcessUsage>.Empty;
    public ImmutableQueue<HistoryPoint> CpuHistory { get; private init; } = [];
    public ImmutableQueue<HistoryPoint> MemoryHistory { get; private init; } = [];
    public ImmutableQueue<HistoryPoint> ReceivedHistory { get; private init; } = [];
    public ImmutableQueue<HistoryPoint> SentHistory { get; private init; } = [];

    // True when the window hasn't seen the latest values yet.
    public bool Changed { get; private init; }
    public long Sequence { get; private init; }

    public DashboardState Record(SamplerReading reading, long now) => reading switch
    {
        CpuUsage cpu => this with
        {
            Cpu = cpu, CpuHistory = CpuHistory.Enqueue(new(now, cpu.TotalPercent)), Changed = true
        },
        MemorySample memory => this with
        {
            Memory = memory.Reading, MemoryHistory = MemoryHistory.Enqueue(new(now, memory.Reading.UsedBytes)),
            Changed = true
        },
        NetworkUsage network => this with
        {
            Network = network,
            ReceivedHistory = ReceivedHistory.Enqueue(new(now, network.ReceivedPerSecond)),
            SentHistory = SentHistory.Enqueue(new(now, network.SentPerSecond)),
            Changed = true
        },
        VolumeUsage volume => this with { Volumes = Volumes.SetItem(volume.Id, volume), Changed = true },
        ProcessUsage process => this with { Processes = Processes.SetItem(process.Pid, process), Changed = true }
    };

    public DashboardState ForgetVolume(string id) =>
        Volumes.ContainsKey(id) ? this with { Volumes = Volumes.Remove(id), Changed = true } : this;

    public DashboardState ForgetProcess(int pid) =>
        Processes.ContainsKey(pid) ? this with { Processes = Processes.Remove(pid), Changed = true } : this;

    // A window that comes back needs the current values even if nothing new has arrived.
    public DashboardState MarkChanged() => this with { Changed = true };

    public (DashboardState State, DashboardFrame Frame) TakeFrame(long now)
    {
        var trimmed = Trim(now);
        var next = trimmed with { Sequence = Sequence + 1, Changed = false };
        var frame = new DashboardFrame(next.Sequence, Cpu, Memory, Network,
            [.. Volumes.Values], [.. Processes.Values],
            [.. trimmed.CpuHistory], [.. trimmed.MemoryHistory], [.. trimmed.ReceivedHistory], [.. trimmed.SentHistory]);
        return (next, frame);
    }

    // Points older than the history window drop off; that alone is a change worth drawing.
    public DashboardState Trim(long now)
    {
        var (cpu, memory, received, sent) =
            (Trim(CpuHistory, now), Trim(MemoryHistory, now), Trim(ReceivedHistory, now), Trim(SentHistory, now));
        return cpu == CpuHistory && memory == MemoryHistory && received == ReceivedHistory && sent == SentHistory
            ? this
            : this with { CpuHistory = cpu, MemoryHistory = memory, ReceivedHistory = received, SentHistory = sent, Changed = true };
    }

    private static ImmutableQueue<HistoryPoint> Trim(ImmutableQueue<HistoryPoint> history, long now)
    {
        while (!history.IsEmpty && Stopwatch.GetElapsedTime(history.Peek().Timestamp, now) > HistoryLength)
            history = history.Dequeue();
        return history;
    }
}
