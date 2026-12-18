using System.Collections.Immutable;
using System.Diagnostics;
using Aktop.Readers;

namespace Aktop.Actors;

internal readonly record struct HistoryPoint(long Timestamp, double? Value);
internal readonly record struct CpuPoint(long Timestamp, CpuUsage Usage);
internal readonly record struct DiskPoint(long Timestamp, double? Read, double? Written);

internal sealed record DashboardFrame
{
    public long Sequence { get; init; }
    public long Timestamp { get; init; }
    public CpuUsage? Cpu { get; init; }
    public double? CpuMegahertz { get; init; }
    public LoadAverage? LoadAverage { get; init; }
    public CpuTemperatures Temperatures { get; init; } = CpuTemperatures.Unavailable;
    public BatteryReadResult Battery { get; init; } = NoBattery.Instance;
    public MemoryReading? Memory { get; init; }
    public NetworkUsage? Network { get; init; }
    public ImmutableSortedDictionary<string, VolumeUsage> Volumes { get; init; } =
        ImmutableSortedDictionary.Create<string, VolumeUsage>(StringComparer.Ordinal);
    public ImmutableSortedDictionary<int, ProcessUsage> Processes { get; init; } =
        ImmutableSortedDictionary<int, ProcessUsage>.Empty;
    public ImmutableDictionary<int, ImmutableArray<double?>> ProcessHistory { get; init; } =
        ImmutableDictionary<int, ImmutableArray<double?>>.Empty;
    public int UnavailableProcesses { get; init; }
    public ImmutableArray<CpuPoint> CpuHistory { get; init; } = [];
    public ImmutableArray<HistoryPoint> MemoryHistory { get; init; } = [];
    public ImmutableArray<HistoryPoint> ReceivedHistory { get; init; } = [];
    public ImmutableArray<HistoryPoint> SentHistory { get; init; } = [];
    public ImmutableArray<DiskPoint> DiskHistory { get; init; } = [];
}

// Snapshots share their immutable collections with the state and with earlier frames.
internal sealed record DashboardState
{
    public static readonly TimeSpan HistoryLength = TimeSpan.FromSeconds(60);
    public static DashboardState Empty { get; } = new();

    private DashboardFrame Data { get; init; } = new();
    private long? DiskBucket { get; init; }
    public ImmutableSortedDictionary<int, ProcessUsage> Processes => Data.Processes;
    public ImmutableArray<HistoryPoint> MemoryHistory => Data.MemoryHistory;
    public ImmutableArray<HistoryPoint> ReceivedHistory => Data.ReceivedHistory;
    public ImmutableArray<HistoryPoint> SentHistory => Data.SentHistory;
    public bool Changed { get; private init; }

    public DashboardState Record(SamplerReading reading, long now) => reading switch
    {
        CpuUsage cpu => Update(Data with { Cpu = cpu, CpuHistory = Trim(Data.CpuHistory, now, static p => p.Timestamp).Add(new(now, cpu)) }),
        CpuClockSample clock => Update(Data with { CpuMegahertz = clock.Megahertz }),
        LoadAverageSample load => Update(Data with { LoadAverage = load.Reading }),
        CpuTemperatureSample temperature => Update(Data with { Temperatures = temperature.Reading }),
        BatterySample battery => Update(Data with { Battery = battery.Reading }),
        MemorySample memory => Update(Data with
        {
            Memory = memory.Reading, MemoryHistory = Trim(Data.MemoryHistory, now, static p => p.Timestamp).Add(new(now, memory.Reading.UsedBytes))
        }),
        NetworkUsage network => Update(Data with
        {
            Network = network,
            ReceivedHistory = Trim(Data.ReceivedHistory, now, static p => p.Timestamp).Add(new(now, network.ReceivedPerSecond)),
            SentHistory = Trim(Data.SentHistory, now, static p => p.Timestamp).Add(new(now, network.SentPerSecond))
        }),
        VolumeUsage volume => RecordVolumes(Data.Volumes.SetItem(volume.Id, volume), now),
        ProcessUsage process => RecordProcess(process)
    };

    private DashboardState RecordProcess(ProcessUsage process)
    {
        var prior = Data.Processes.GetValueOrDefault(process.Pid);
        var history = prior?.StartTime == process.StartTime
            ? Data.ProcessHistory.GetValueOrDefault(process.Pid).AsSpan()
            : [];
        // Process sparklines are plotted by sample index. Copy at most 30 values so earlier frames stay immutable.
        if (history.Length == 30)
            history = history[1..];
        var samples = ImmutableArray.CreateBuilder<double?>(history.Length + 1);
        samples.AddRange(history);
        samples.Add(process.CpuPercent);

        return Update(Data with
        {
            Processes = Data.Processes.SetItem(process.Pid, process),
            ProcessHistory = Data.ProcessHistory.SetItem(process.Pid, samples.MoveToImmutable()),
            UnavailableProcesses = Data.UnavailableProcesses - Unavailable(prior) + Unavailable(process)
        });
    }

    private static int Unavailable(ProcessUsage? process) =>
        process is { CpuPercent: null, MemoryBytes: null, ReadPerSecond: null, WrittenPerSecond: null } ? 1 : 0;

    public DashboardState ForgetProcess(int pid) =>
        Data.Processes.TryGetValue(pid, out var process)
            ? Update(Data with
            {
                Processes = Data.Processes.Remove(pid),
                ProcessHistory = Data.ProcessHistory.Remove(pid),
                UnavailableProcesses = Data.UnavailableProcesses - Unavailable(process)
            })
            : this;

    public DashboardState ForgetVolume(string id, long now) =>
        Data.Volumes.ContainsKey(id) ? RecordVolumes(Data.Volumes.Remove(id), now) : this;

    private DashboardState RecordVolumes(ImmutableSortedDictionary<string, VolumeUsage> volumes, long now)
    {
        double? read = null;
        double? written = null;
        foreach (var volume in volumes.Values)
        {
            if (volume.ReadPerSecond is { } r)
                read = (read ?? 0) + r;
            if (volume.WrittenPerSecond is { } w)
                written = (written ?? 0) + w;
        }

        // Volume actors report independently. Keep the latest combined snapshot in each second.
        var bucket = now / Stopwatch.Frequency;
        var point = new DiskPoint(now, read, written);
        var history = Trim(Data.DiskHistory, now, static p => p.Timestamp);
        history = bucket == DiskBucket && !history.IsEmpty
            ? history.SetItem(history.Length - 1, point)
            : history.Add(point);
        return Update(Data with { Volumes = volumes, DiskHistory = history }) with { DiskBucket = bucket };
    }

    private DashboardState Update(DashboardFrame data) => this with { Data = data, Changed = true };

    public DashboardState MarkChanged() => this with { Changed = true };

    public (DashboardState State, DashboardFrame Frame) TakeFrame(long now)
    {
        var trimmed = Trim(now);
        var frame = trimmed.Data with { Sequence = Data.Sequence + 1, Timestamp = now };
        return (trimmed with { Data = frame, Changed = false }, frame);
    }

    public DashboardState Trim(long now)
    {
        var cpu = Trim(Data.CpuHistory, now, static p => p.Timestamp);
        var memory = Trim(Data.MemoryHistory, now, static p => p.Timestamp);
        var received = Trim(Data.ReceivedHistory, now, static p => p.Timestamp);
        var sent = Trim(Data.SentHistory, now, static p => p.Timestamp);
        var disk = Trim(Data.DiskHistory, now, static p => p.Timestamp);
        return cpu == Data.CpuHistory && memory == Data.MemoryHistory && received == Data.ReceivedHistory &&
               sent == Data.SentHistory && disk == Data.DiskHistory
            ? this
            : Update(Data with { CpuHistory = cpu, MemoryHistory = memory, ReceivedHistory = received,
                SentHistory = sent, DiskHistory = disk });
    }

    private static ImmutableArray<T> Trim<T>(ImmutableArray<T> history, long now, Func<T, long> timestamp)
    {
        var expired = 0;
        while (expired < history.Length && Stopwatch.GetElapsedTime(timestamp(history[expired]), now) > HistoryLength)
            expired++;
        return expired == 0 ? history : history.RemoveRange(0, expired);
    }
}
