using System.Collections.Immutable;
using System.Diagnostics;
using Akka.Actor;
using Aktop.Readers;

namespace Aktop.Actors;

internal readonly record struct HistoryPoint(long Timestamp, double? Value);
internal sealed record DashboardFrame(
    long Sequence,
    CpuUsage? Cpu, MemoryReading? Memory, NetworkUsage? Network,
    ImmutableArray<VolumeUsage> Volumes, ImmutableArray<ProcessUsage> Processes,
    ImmutableArray<HistoryPoint> CpuHistory, ImmutableArray<HistoryPoint> MemoryHistory,
    ImmutableArray<HistoryPoint> ReceivedHistory, ImmutableArray<HistoryPoint> SentHistory);
internal sealed record FrameApplied(long Sequence);
internal sealed record WindowReady
{
    public static WindowReady Instance { get; } = new();
}

internal sealed class Dashboard : ReceiveActor, IWithTimers
{
    private sealed record Draw
    {
        public static Draw Tick { get; } = new();
    }

    private sealed record VolumeStopped(string Id, IActorRef Actor);
    private sealed record ProcessStopped(int Pid, IActorRef Actor);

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

        Receive<CpuUsage>(reading =>
        {
            _cpu = reading;
            Remember(_cpuHistory, reading.TotalPercent, Stopwatch.GetTimestamp());
        });
        Receive<MemoryReading>(reading =>
        {
            _memory = reading;
            Remember(_memoryHistory, reading.UsedBytes, Stopwatch.GetTimestamp());
        });
        Receive<NetworkUsage>(reading =>
        {
            _network = reading;
            var now = Stopwatch.GetTimestamp();
            Remember(_receivedHistory, reading.ReceivedPerSecond, now);
            Remember(_sentHistory, reading.SentPerSecond, now);
        });
        Receive<VolumeUsage>(reading =>
        {
            if (_volumes.GetValueOrDefault(reading.Id).Actor != Sender)
                Context.WatchWith(Sender, new VolumeStopped(reading.Id, Sender));
            _volumes[reading.Id] = (Sender, reading);
            _changed = true;
        });
        Receive<ProcessUsage>(reading =>
        {
            if (_processes.GetValueOrDefault(reading.Pid).Actor != Sender)
                Context.WatchWith(Sender, new ProcessStopped(reading.Pid, Sender));
            _processes[reading.Pid] = (Sender, reading);
            _changed = true;
        });
        Receive<VolumeStopped>(stopped =>
        {
            if (_volumes.GetValueOrDefault(stopped.Id).Actor == stopped.Actor)
                _changed |= _volumes.Remove(stopped.Id);
        });
        Receive<ProcessStopped>(stopped =>
        {
            if (_processes.GetValueOrDefault(stopped.Pid).Actor == stopped.Actor)
                _changed |= _processes.Remove(stopped.Pid);
        });
        Receive<WindowReady>(_ =>
        {
            _window = Sender;
            _changed |= _inFlight.HasValue;
            _inFlight = null;
        });
        Receive<FrameApplied>(ack =>
        {
            if (Sender == _window && ack.Sequence == _inFlight)
                _inFlight = null;
        });
        Receive<Draw>(_ => DrawFrame());
    }

    public ITimerScheduler Timers { get; set; } = null!;

    protected override void PreStart() => Timers.StartPeriodicTimer(Draw.Tick, Draw.Tick, _interval);

    private void DrawFrame()
    {
        var now = Stopwatch.GetTimestamp();
        Trim(_cpuHistory, now);
        Trim(_memoryHistory, now);
        Trim(_receivedHistory, now);
        Trim(_sentHistory, now);
        if (_window is null || !_changed || _inFlight.HasValue)
            return;

        var frame = new DashboardFrame(++_sequence, _cpu, _memory, _network,
            [.. _volumes.Values.Select(row => row.Reading).OrderBy(row => row.Id, StringComparer.Ordinal)],
            [.. _processes.Values.Select(row => row.Reading).OrderBy(row => row.Pid)],
            [.. _cpuHistory], [.. _memoryHistory], [.. _receivedHistory], [.. _sentHistory]);

        _changed = false;
        _inFlight = frame.Sequence;
        _window.Tell(frame, Self);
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
