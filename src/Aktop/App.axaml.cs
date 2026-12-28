using Akka.Actor;
using Akka.Hosting;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Aktop.Actors;
using Aktop.Readers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Avalonia.Threading;

namespace Aktop;

internal sealed partial class App(long startedAt) : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            OpenDashboard(desktop);
        base.OnFrameworkInitializationCompleted();
    }

    private void OpenDashboard(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var readers = ReaderSet.Select();
        var window = new MainWindow(startedAt, readers.Platform.Read(), StartupProbe.FromEnvironment());
        var closing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hostTask = Task.CompletedTask;
        desktop.MainWindow = window;
        window.Opened += (_, _) => hostTask = RunHostAsync(window, readers, closing.Task);
        window.Closing += async (_, args) =>
        {
            if (hostTask.IsCompleted)
                return;

            // Keep the UI dispatcher running until the window actor has stopped.
            args.Cancel = true;
            if (closing.TrySetResult())
            {
                await hostTask;
                window.Close();
            }
        };
    }

    private static async Task RunHostAsync(MainWindow window, ReaderSet readers, Task closing)
    {
        try
        {
            using var host = MonitorHost.Build(readers);
            try
            {
                await host.StartAsync();
                if (closing.IsCompleted)
                    return;

                CloseWindowWhenHostStops(host, window, closing);
                await RunWindowActorAsync(host, window, closing);
            }
            finally
            {
                await host.StopAsync();
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            if (!closing.IsCompleted)
                window.ShowError(error.Message);
        }
    }

    private static async Task RunWindowActorAsync(IHost host, MainWindow window, Task closing)
    {
        var system = host.Services.GetRequiredService<ActorSystem>();
        var registry = host.Services.GetRequiredService<ActorRegistry>();
        var dashboard = registry.Get<Dashboard>();
        var samplers = registry.Get<SamplersSupervisor>();
        // Actor creation captures the UI thread's synchronization context for the dispatcher.
        var windowActor = system.ActorOf(WindowActor.CreateProps(window, dashboard), "window");

        await ForwardWindowEventsAsync(window, dashboard, samplers, windowActor, closing);
    }

    private static async Task ForwardWindowEventsAsync(MainWindow window, IActorRef dashboard,
        IActorRef samplers, IActorRef windowActor, Task closing)
    {
        // A minimized window needs no frames; the dashboard keeps recording history meanwhile.
        void OnWindowStateChanged(object? sender, AvaloniaPropertyChangedEventArgs change)
        {
            if (change.Property == Window.WindowStateProperty)
                dashboard.Tell(window.WindowState == WindowState.Minimized
                    ? WindowHidden.Instance : WindowShown.Instance, windowActor);
        }

        window.PropertyChanged += OnWindowStateChanged;
        void OnRefreshChanged(SetRefreshInterval change)
        {
            samplers.Tell(change);
            dashboard.Tell(new RefreshChanged(change), windowActor);
        }
        window.RefreshChanged += OnRefreshChanged;
        OnRefreshChanged(window.Refresh);
        try
        {
            await closing;
        }
        finally
        {
            window.PropertyChanged -= OnWindowStateChanged;
            window.RefreshChanged -= OnRefreshChanged;
        }
    }

    private static void CloseWindowWhenHostStops(IHost host, MainWindow window, Task closing)
    {
        // The host also stops on SIGTERM or Ctrl+C, which takes the actors with it. Close the window
        // through its normal path then, so the app exits instead of leaving a window nobody updates.
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.Register(() =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!closing.IsCompleted)
                    window.Close();
            }));
    }
}
