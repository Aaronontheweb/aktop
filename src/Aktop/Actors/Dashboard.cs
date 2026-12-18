using System.Diagnostics;
using Akka.Actor;

namespace Aktop.Actors;

// Every message the dashboard accepts. Each behaviour below is one exhaustive switch over this
// hierarchy, so adding a message fails the build until every behaviour decides what to do with it.
internal closed record DashboardMessage;

// What the samplers report. Every behaviour records these the same way.
internal closed record SamplerReading : DashboardMessage;

internal sealed record FrameApplied(long Sequence) : DashboardMessage;
internal sealed record WindowReady : DashboardMessage
{
    public static WindowReady Instance { get; } = new();
}
internal sealed record WindowHidden : DashboardMessage
{
    public static WindowHidden Instance { get; } = new();
}
internal sealed record WindowShown : DashboardMessage
{
    public static WindowShown Instance { get; } = new();
}
// The user picked a refresh interval; frames follow it, so a faster refresh is drawn faster too.
internal sealed record RefreshChanged(SetRefreshInterval Refresh) : DashboardMessage;

// The dashboard collects readings and sends the window one frame at a time. Its state lives in
// DashboardState; the actor decides what to do with each message, and that depends on where it is:
//
//   WaitingForWindow --WindowReady--> Showing --Draw (changed)--> AwaitingAck --FrameApplied--> Showing
//   Showing or AwaitingAck --WindowHidden--> Hidden --WindowShown--> Showing
//
// Readings and stopped samplers are recorded in every behaviour, so history keeps growing while
// the window is hidden or busy.
internal sealed class Dashboard : ReceiveActor, IWithTimers
{
    private sealed record Draw : DashboardMessage
    {
        public static Draw Tick { get; } = new();
    }

    private closed record SamplerStopped : DashboardMessage;
    private sealed record VolumeStopped(string Id, IActorRef Actor) : SamplerStopped;
    private sealed record ProcessStopped(int Pid, IActorRef Actor) : SamplerStopped;

    private readonly TimeSpan _baseline;
    private TimeSpan _interval;
    // Which actor owns each row, so a late stop notice from a replaced actor removes nothing.
    private readonly Dictionary<string, IActorRef> _volumeActors = new();
    private readonly Dictionary<int, IActorRef> _processActors = new();
    private DashboardState _state = DashboardState.Empty;
    private IActorRef _window = ActorRefs.Nobody;

    public Dashboard(TimeSpan interval)
    {
        _baseline = _interval = interval;
        Become(WaitingForWindow);
    }

    public ITimerScheduler Timers { get; set; } = null!;

    // No window yet: there is nothing to draw on.
    private void WaitingForWindow() => Receive<DashboardMessage>(message => message switch
    {
        SamplerReading reading => Record(reading),
        SamplerStopped stopped => Forget(stopped),
        WindowReady => AttachWindow(),
        RefreshChanged change => ChangeRefresh(change, drawing: false),
        Draw or FrameApplied or WindowHidden or WindowShown => Ignore()
    });

    // The window is visible and idle: draw a frame on the next tick if anything changed.
    private void Showing() => Receive<DashboardMessage>(message => message switch
    {
        SamplerReading reading => Record(reading),
        SamplerStopped stopped => Forget(stopped),
        Draw => DrawFrame(),
        WindowHidden => Hide(),
        WindowReady => AttachWindow(),
        RefreshChanged change => ChangeRefresh(change, drawing: true),
        // An ack for a frame sent before the window was hidden or restarted.
        FrameApplied or WindowShown => Ignore()
    });

    // A frame is on its way. Send nothing else until the window says it applied this one, so a
    // slow UI gets fewer frames and no actor waits for it.
    private Action AwaitingAck(long sequence) => () => Receive<DashboardMessage>(message => message switch
    {
        SamplerReading reading => Record(reading),
        SamplerStopped stopped => Forget(stopped),
        FrameApplied ack when ack.Sequence == sequence && Sender.Equals(_window) => Acknowledged(),
        WindowHidden => Hide(),
        // A restarted window actor lost the frame, so start again.
        WindowReady => AttachWindow(),
        RefreshChanged change => ChangeRefresh(change, drawing: true),
        Draw or FrameApplied or WindowShown => Ignore()
    });

    // The window is minimized: keep recording history, stop drawing.
    private void Hidden() => Receive<DashboardMessage>(message => message switch
    {
        SamplerReading reading => Record(reading),
        SamplerStopped stopped => Forget(stopped),
        WindowShown => Show(),
        WindowReady => Remember(Sender),
        RefreshChanged change => ChangeRefresh(change, drawing: false),
        Draw or FrameApplied or WindowHidden => Ignore()
    });

    private bool Record(SamplerReading reading)
    {
        switch (reading)
        {
            case VolumeUsage volume when !Sender.Equals(_volumeActors.GetValueOrDefault(volume.Id)):
                _volumeActors[volume.Id] = Sender;
                Context.WatchWith(Sender, new VolumeStopped(volume.Id, Sender));
                break;
            case ProcessUsage process when !Sender.Equals(_processActors.GetValueOrDefault(process.Pid)):
                _processActors[process.Pid] = Sender;
                Context.WatchWith(Sender, new ProcessStopped(process.Pid, Sender));
                break;
        }

        _state = _state.Record(reading, Stopwatch.GetTimestamp());
        return true;
    }

    private bool Forget(SamplerStopped stopped)
    {
        switch (stopped)
        {
            case VolumeStopped volume when volume.Actor.Equals(_volumeActors.GetValueOrDefault(volume.Id)):
                _volumeActors.Remove(volume.Id);
                _state = _state.ForgetVolume(volume.Id, Stopwatch.GetTimestamp());
                break;
            case ProcessStopped process when process.Actor.Equals(_processActors.GetValueOrDefault(process.Pid)):
                _processActors.Remove(process.Pid);
                _state = _state.ForgetProcess(process.Pid);
                break;
        }
        return true;
    }

    private bool AttachWindow()
    {
        Remember(Sender);
        return Show();
    }

    private bool Remember(IActorRef window)
    {
        _window = window;
        return true;
    }

    private bool Acknowledged()
    {
        Become(Showing);
        return true;
    }

    // Attaching or unhiding: the window needs the current values now, even if nothing new arrived.
    private bool Show()
    {
        _state = _state.MarkChanged();
        Timers.StartPeriodicTimer(Draw.Tick, Draw.Tick, TimeSpan.Zero, _interval);
        Become(Showing);
        return true;
    }

    // Drawing states restart the draw timer now; the others use the new interval when they next show.
    private bool ChangeRefresh(RefreshChanged change, bool drawing)
    {
        _interval = change.Refresh.Scale(_baseline);
        if (drawing)
            Timers.StartPeriodicTimer(Draw.Tick, Draw.Tick, _interval, _interval);
        return true;
    }

    private bool Hide()
    {
        Timers.Cancel(Draw.Tick);
        Become(Hidden);
        return true;
    }

    private bool DrawFrame()
    {
        var now = Stopwatch.GetTimestamp();
        _state = _state.Trim(now);
        if (!_state.Changed)
            return true;

        (_state, var frame) = _state.TakeFrame(now);
        _window.Tell(frame, Self);
        Become(AwaitingAck(frame.Sequence));
        return true;
    }

    private static bool Ignore() => true;
}
