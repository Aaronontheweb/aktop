using Akka.Actor;

namespace Aktop.Actors;

internal interface IDashboardView
{
    void Apply(DashboardFrame frame);
}

internal sealed class WindowActor : ReceiveActor
{
    private readonly IActorRef _dashboard;

    public WindowActor(IDashboardView view, IActorRef dashboard)
    {
        _dashboard = dashboard;
        Receive<DashboardFrame>(frame =>
        {
            view.Apply(frame);
            _dashboard.Tell(new FrameApplied(frame.Sequence), Self);
        });
    }

    public static Props CreateProps(IDashboardView view, IActorRef dashboard) =>
        Props.Create<WindowActor>(view, dashboard).WithDispatcher("akka.actor.synchronized-dispatcher");

    protected override void PreStart() => _dashboard.Tell(WindowReady.Instance, Self);
}
