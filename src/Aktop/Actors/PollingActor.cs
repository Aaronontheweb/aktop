using Akka.Actor;

namespace Aktop.Actors;

internal sealed record PollingOptions
{
    public TimeSpan Cpu { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Memory { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Network { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan Volume { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Process { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan ScanVolumes { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan ScanProcesses { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Frame { get; init; } = TimeSpan.FromMilliseconds(100);
}

internal abstract class PollingActor : ReceiveActor, IWithTimers
{
    private sealed record Poll
    {
        public static Poll Tick { get; } = new();
    }

    private readonly TimeSpan _initialDelay;
    public ITimerScheduler Timers { get; set; } = null!;

    protected PollingActor(TimeSpan interval, TimeSpan? initialDelay = null)
    {
        _initialDelay = initialDelay ?? interval;
        Receive<Poll>(_ =>
        {
            // A stopped actor has no next poll. Failures also skip scheduling it,
            // since PreStart will schedule the first poll of the new instance.
            if (Read())
                Schedule(interval);
            else
                Context.Stop(Self);
        });
    }

    protected override void PreStart() => Schedule(_initialDelay);

    protected abstract bool Read();

    private void Schedule(TimeSpan delay) => Timers.StartSingleTimer(Poll.Tick, Poll.Tick, delay);
}
