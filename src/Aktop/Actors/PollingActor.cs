using Akka.Actor;

namespace Aktop.Actors;

internal sealed record PollingOptions
{
    public TimeSpan Cpu { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan CpuSensors { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Battery { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan NoBattery { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan Memory { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Network { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Volume { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Process { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan ScanVolumes { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan ScanProcesses { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Frame { get; init; } = TimeSpan.FromSeconds(1);
}

internal sealed record SetRefreshInterval(TimeSpan Interval)
{
    public static SetRefreshInterval Default { get; } = new(TimeSpan.FromSeconds(1));
    public TimeSpan Scale(TimeSpan baseline) => baseline * Interval.TotalSeconds;
}

internal sealed record GetRefreshInterval
{
    public static GetRefreshInterval Instance { get; } = new();
}

internal abstract class PollingActor : ReceiveActor, IWithTimers
{
    private sealed record Poll
    {
        public static Poll Tick { get; } = new();
    }

    private readonly TimeSpan _baseline;
    private readonly bool _stagger;
    public ITimerScheduler Timers { get; set; } = null!;
    protected SetRefreshInterval Refresh { get; private set; }
    protected virtual TimeSpan PollInterval => Refresh.Scale(_baseline);

    protected PollingActor(TimeSpan baseline, SetRefreshInterval? refresh = null, bool stagger = false)
    {
        _baseline = baseline;
        _stagger = stagger;
        Refresh = refresh ?? SetRefreshInterval.Default;
        Receive<Poll>(_ =>
        {
            // A stopped actor has no next poll. Failures also skip scheduling it,
            // since PreStart will schedule the first poll of the new instance.
            if (Read())
                Schedule(PollInterval);
            else
                Context.Stop(Self);
        });
        Receive<SetRefreshInterval>(change =>
        {
            Refresh = change;
            StartTimer();
            foreach (var child in Context.GetChildren())
                child.Tell(change, Self);
        });
        Receive<GetRefreshInterval>(_ => Sender.Tell(Refresh, Self));
    }

    protected override void PreStart() => StartTimer();

    protected override void PostRestart(Exception reason)
    {
        base.PostRestart(reason);
        // The parent remembers changes delivered since these props were created.
        Context.Parent.Tell(GetRefreshInterval.Instance, Self);
    }

    protected abstract bool Read();

    private void StartTimer()
    {
        var interval = PollInterval;
        Schedule(_stagger ? TimeSpan.FromTicks(Random.Shared.NextInt64(1, interval.Ticks + 1)) : interval);
    }

    private void Schedule(TimeSpan delay) => Timers.StartSingleTimer(Poll.Tick, Poll.Tick, delay);
}
