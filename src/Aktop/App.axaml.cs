using Akka.Actor;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Aktop.Actors;

namespace Aktop;

internal sealed partial class App(long startedAt) : Application
{
    private readonly TaskCompletionSource _windowClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _hostTask = Task.CompletedTask;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(startedAt);
            desktop.MainWindow = window;
            window.Closed += (_, _) => _windowClosed.TrySetResult();
            window.Opened += (_, _) => _hostTask = Task.Run(() => RunHostAsync(window));
        }
        base.OnFrameworkInitializationCompleted();
    }

    private async Task RunHostAsync(MainWindow window)
    {
        try
        {
            using var host = MonitorHost.Build(PostFrame);
            try
            {
                await host.StartAsync();
                await _windowClosed.Task;
            }
            finally
            {
                await host.StopAsync();
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            Dispatcher.UIThread.Post(() =>
            {
                if (!_windowClosed.Task.IsCompleted)
                    window.ShowError(error.Message);
            });
        }

        void PostFrame(DashboardFrame frame, IActorRef dashboard)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_windowClosed.Task.IsCompleted)
                    return;

                window.Apply(frame);
                dashboard.Tell(new FrameApplied(frame.Sequence));
            });
        }
    }

    public Task StopHostAsync()
    {
        _windowClosed.TrySetResult();
        return _hostTask;
    }
}
