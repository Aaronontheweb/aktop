using System.Collections.Immutable;
using System.Diagnostics;
using Akka.Actor;
using Aktop.Readers;

namespace Aktop.Actors;

// The compiler checks that the dashboard's switch expression handles every message in this hierarchy.
internal closed record DashboardMessage;

internal readonly record struct HistoryPoint(long Timestamp, double? Value);
internal sealed record DashboardFrame(
    long Sequence,
    CpuUsage? Cpu, MemoryReading? Memory, NetworkUsage? Network,
    ImmutableArray<VolumeUsage> Volumes, ImmutableArray<ProcessUsage> Processes,
    ImmutableArray<HistoryPoint> CpuHistory, ImmutableArray<HistoryPoint> MemoryHistory,
    ImmutableArray<HistoryPoint> ReceivedHistory, ImmutableArray<HistoryPoint> SentHistory);
internal sealed record FrameApplied(long Sequence) : DashboardMessage;
internal sealed record WindowReady : DashboardMessage
{
    public static WindowReady Instance { get; } = new();
}

internal sealed class Dashboard : ReceiveActor, IWithTimers
{
    private sealed record Draw : DashboardMessage
    {
        public static Draw Tick { get; } = new();
    }

    private sealed record VolumeStopped(string Id, IActorRef Actor) : DashboardMessage;
    private sealed record ProcessStopped(int Pid, IActorRef Actor) : DashboardMessage;

    public static readonly TimeSpan HistoryLength = TimeSpan.FromSeconds(60);

    private readonly TimeSpan _interval;
    private readonly Dictionary<string, (IActorRef Actor, VolumeUsage Reading)> _volumes = new();
    private readonly Dictionary<int, (IActorRef Actor, ProcessUsage Reading)> _processes = new();
    private readonly Queue<HistoryPoint> _cpuHistory = new();
    private readonly Queue<HistoryPoint> _memoryHistory = new();
    private readonly Queue<HistoryPoint> _receivedHistory = new();
    private readonly Queue<HistoryPoint> _sentHistory = new();
    private CpuUsage? _cpu;
    private MemoryReading? _memory;
    private NetworkUsage? _network;
    private bool _changed;
    private long _sequence;
    private long? _inFlight;
    private IActorRef? _window;

    public Dashboard(TimeSpan interval)
    {
        _interval = interval;

        Receive<DashboardMessage>(message => message switch
        {
            CpuUsage reading => Update(reading),
            MemorySample sample => Update(sample.Reading),
            NetworkUsage reading => Update(reading),
            VolumeUsage reading => Update(reading),
            ProcessUsage reading => Update(reading),
            VolumeStopped stopped => Remove(stopped),
            ProcessStopped stopped => Remove(stopped),
            WindowReady => AttachWindow(),
            FrameApplied ack => AcknowledgeFrame(ack),
            Draw => DrawFrame()
        });
    }

    public ITimerScheduler Timers { get; set; } = null!;

    protected override void PreStart() => Timers.StartPeriodicTimer(Draw.Tick, Draw.Tick, _interval);

    // Each handler returns true to mark the message as handled, even when it needs no action.
    private bool Update(CpuUsage reading)
    {
        _cpu = reading;
        Remember(_cpuHistory, reading.TotalPercent, Stopwatch.GetTimestamp());
        return true;
    }

    private bool Update(MemoryReading reading)
    {
        _memory = reading;
        Remember(_memoryHistory, reading.UsedBytes, Stopwatch.GetTimestamp());
        return true;
    }

    private bool Update(NetworkUsage reading)
    {
        _network = reading;
        var now = Stopwatch.GetTimestamp();
        Remember(_receivedHistory, reading.ReceivedPerSecond, now);
        Remember(_sentHistory, reading.SentPerSecond, now);
        return true;
    }

    private bool Update(VolumeUsage reading)
    {
        if (_volumes.GetValueOrDefault(reading.Id).Actor != Sender)
            Context.WatchWith(Sender, new VolumeStopped(reading.Id, Sender));
        _volumes[reading.Id] = (Sender, reading);
        _changed = true;
        return true;
    }

    private bool Update(ProcessUsage reading)
    {
        if (_processes.GetValueOrDefault(reading.Pid).Actor != Sender)
            Context.WatchWith(Sender, new ProcessStopped(reading.Pid, Sender));
        _processes[reading.Pid] = (Sender, reading);
        _changed = true;
        return true;
    }

    private bool Remove(VolumeStopped stopped)
    {
        if (_volumes.GetValueOrDefault(stopped.Id).Actor == stopped.Actor)
            _changed |= _volumes.Remove(stopped.Id);
        return true;
    }

    private bool Remove(ProcessStopped stopped)
    {
        if (_processes.GetValueOrDefault(stopped.Pid).Actor == stopped.Actor)
            _changed |= _processes.Remove(stopped.Pid);
        return true;
    }

    private bool AttachWindow()
    {
        _window = Sender;
        _changed |= _inFlight.HasValue;
        _inFlight = null;
        return true;
    }

    private bool AcknowledgeFrame(FrameApplied ack)
    {
        if (Sender == _window && ack.Sequence == _inFlight)
            _inFlight = null;
        return true;
    }

    private bool DrawFrame()
    {
        var now = Stopwatch.GetTimestamp();
        Trim(_cpuHistory, now);
        Trim(_memoryHistory, now);
        Trim(_receivedHistory, now);
        Trim(_sentHistory, now);
        if (_window is null || !_changed || _inFlight.HasValue)
            return true;

        var frame = new DashboardFrame(++_sequence, _cpu, _memory, _network,
            [.. _volumes.Values.Select(row => row.Reading).OrderBy(row => row.Id, StringComparer.Ordinal)],
            [.. _processes.Values.Select(row => row.Reading).OrderBy(row => row.Pid)],
            [.. _cpuHistory], [.. _memoryHistory], [.. _receivedHistory], [.. _sentHistory]);

        _changed = false;
        _inFlight = frame.Sequence;
        _window.Tell(frame, Self);
        return true;
    }

    private void Remember(Queue<HistoryPoint> history, double? value, long now)
    {
        history.Enqueue(new HistoryPoint(now, value));
        _changed = true;
    }

    private void Trim(Queue<HistoryPoint> history, long now)
    {
        while (history.TryPeek(out var point) && Stopwatch.GetElapsedTime(point.Timestamp, now) > HistoryLength)
        {
            history.Dequeue();
            _changed = true;
        }
    }
}
