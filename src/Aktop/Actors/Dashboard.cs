using System.Diagnostics;
using Akka.Actor;

namespace Aktop.Actors;

// Closed message families keep the shared handler and the window behaviors exhaustive.
internal closed record DashboardMessage;
internal closed record SamplerReading : DashboardMessage;
internal closed record WindowMessage : DashboardMessage;

internal sealed record FrameApplied(long Sequence) : WindowMessage;
internal sealed record WindowReady : WindowMessage
{
    public static WindowReady Instance { get; } = new();
}
internal sealed record WindowHidden : WindowMessage
{
    public static WindowHidden Instance { get; } = new();
}
internal sealed record WindowShown : WindowMessage
{
    public static WindowShown Instance { get; } = new();
}
// The user picked a refresh interval; frames follow it, so a faster refresh is drawn faster too.
internal sealed record RefreshChanged(SetRefreshInterval Refresh) : WindowMessage;

// The dashboard collects readings and sends the window one frame at a time. Its state lives in
// DashboardState; the actor decides what to do with each message, and that depends on where it is:
//
//   WaitingForWindow --WindowReady--> ReadyToDraw --Draw (changed)--> AwaitingFrameApplied --FrameApplied--> ReadyToDraw
//   ReadyToDraw or AwaitingFrameApplied --WindowHidden--> Hidden --WindowShown--> ReadyToDraw
//
// Readings and stopped samplers are recorded in every behaviour, so history keeps growing while
// the window is hidden or busy.
internal sealed class Dashboard : ReceiveActor, IWithTimers
{
    private sealed record Draw : WindowMessage
    {
        public static Draw Tick { get; } = new();
    }

    private closed record SamplerStopped : DashboardMessage;
    private sealed record VolumeStopped(string Id, IActorRef Actor) : SamplerStopped;
    private sealed record ProcessStopped(int Pid, IActorRef Actor) : SamplerStopped;

    private readonly TimeSpan _baseline;
    private TimeSpan _interval;
    private readonly SamplerOwners _owners = new();
    private DashboardState _state = DashboardState.Empty;
    private IActorRef _window = ActorRefs.Nobody;

    public Dashboard(TimeSpan interval)
    {
        _baseline = _interval = interval;
        Become(WaitingForWindow);
    }

    public ITimerScheduler Timers { get; set; } = null!;

    // Sampling continues in every state. Only the window protocol varies.
    private void ReceiveWindowMessages(Func<WindowMessage, bool> handleWindow) =>
        Receive<DashboardMessage>(message => message switch
        {
            SamplerReading reading => Record(reading),
            SamplerStopped stopped => Forget(stopped),
            WindowMessage window => handleWindow(window)
        });

    // No window yet: there is nothing to draw on.
    private void WaitingForWindow() => ReceiveWindowMessages(message => message switch
    {
        WindowReady => AttachWindow(),
        RefreshChanged change => ChangeRefresh(change, drawing: false),
        Draw or FrameApplied or WindowHidden or WindowShown => Ignore()
    });

    // The window is visible and idle: draw a frame on the next tick if anything changed.
    private void ReadyToDraw() => ReceiveWindowMessages(message => message switch
    {
        Draw => DrawFrame(),
        WindowHidden => Hide(),
        WindowReady => AttachWindow(),
        RefreshChanged change => ChangeRefresh(change, drawing: true),
        // An ack for a frame sent before the window was hidden or restarted.
        FrameApplied or WindowShown => Ignore()
    });

    // A frame is on its way. Send nothing else until the window says it applied this one, so a
    // slow UI gets fewer frames and no actor waits for it.
    private Action AwaitingFrameApplied(long sequence) => () => ReceiveWindowMessages(message => message switch
    {
        FrameApplied ack when ack.Sequence == sequence && Sender.Equals(_window) => Acknowledged(),
        WindowHidden => Hide(),
        // A restarted window actor lost the frame, so start again.
        WindowReady => AttachWindow(),
        RefreshChanged change => ChangeRefresh(change, drawing: true),
        Draw or FrameApplied or WindowShown => Ignore()
    });

    // The window is minimized: keep recording history, stop drawing.
    private void Hidden() => ReceiveWindowMessages(message => message switch
    {
        WindowShown => Show(),
        WindowReady => Remember(Sender),
        RefreshChanged change => ChangeRefresh(change, drawing: false),
        Draw or FrameApplied or WindowHidden => Ignore()
    });

    private bool Record(SamplerReading reading)
    {
        _owners.Watch(Context, Sender, reading);
        _state = _state.Record(reading, Stopwatch.GetTimestamp());
        return true;
    }

    private bool Forget(SamplerStopped stopped)
    {
        if (_owners.Remove(stopped))
        {
            _state = stopped switch
            {
                VolumeStopped volume => _state.ForgetVolume(volume.Id, Stopwatch.GetTimestamp()),
                ProcessStopped process => _state.ForgetProcess(process.Pid)
            };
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
        Become(ReadyToDraw);
        return true;
    }

    // Attaching or unhiding: the window needs the current values now, even if nothing new arrived.
    private bool Show()
    {
        _state = _state.MarkChanged();
        Timers.StartPeriodicTimer(Draw.Tick, Draw.Tick, TimeSpan.Zero, _interval);
        Become(ReadyToDraw);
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
        Become(AwaitingFrameApplied(frame.Sequence));
        return true;
    }

    private static bool Ignore() => true;

    private sealed class SamplerOwners
    {
        // Which actor owns each row, so a late stop notice from a replaced actor removes nothing.
        private readonly Dictionary<string, IActorRef> _volumeActors = new();
        private readonly Dictionary<int, IActorRef> _processActors = new();

        public void Watch(IActorContext context, IActorRef sender, SamplerReading reading)
        {
            switch (reading)
            {
                case VolumeUsage volume when !sender.Equals(_volumeActors.GetValueOrDefault(volume.Id)):
                    _volumeActors[volume.Id] = sender;
                    context.WatchWith(sender, new VolumeStopped(volume.Id, sender));
                    break;
                case ProcessUsage process when !sender.Equals(_processActors.GetValueOrDefault(process.Pid)):
                    _processActors[process.Pid] = sender;
                    context.WatchWith(sender, new ProcessStopped(process.Pid, sender));
                    break;
            }
        }

        public bool Remove(SamplerStopped stopped) => stopped switch
        {
            VolumeStopped volume => RemoveOwner(_volumeActors, volume.Id, volume.Actor),
            ProcessStopped process => RemoveOwner(_processActors, process.Pid, process.Actor)
        };

        private static bool RemoveOwner<TKey>(Dictionary<TKey, IActorRef> owners, TKey key, IActorRef actor)
            where TKey : notnull => actor.Equals(owners.GetValueOrDefault(key)) && owners.Remove(key);
    }
}
