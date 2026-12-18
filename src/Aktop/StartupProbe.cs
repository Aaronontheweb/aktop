using System.Diagnostics;
using Aktop.Actors;
using Aktop.Readers;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;

namespace Aktop;

internal sealed class StartupProbe(string path) : CompositionCustomVisualHandler
{
    private bool _scheduled;
    private volatile bool _drawn;

    public static StartupProbe? FromEnvironment() =>
        Environment.GetEnvironmentVariable("AKTOP_STARTUP_PROBE") is { Length: > 0 } path ? new(path) : null;

    public void AfterApply(MainWindow window, DashboardFrame frame)
    {
        if (_scheduled || !HasData(frame) || ElementComposition.GetElementVisual(window) is not { } visual)
            return;

        _scheduled = true;
        var marker = visual.Compositor.CreateCustomVisual(this);
        marker.Size = new(1, 1);
        ElementComposition.SetElementChildVisual(window, marker);
        _ = ReportAsync(window, visual.Compositor);
    }

    public override void OnRender(ImmediateDrawingContext drawingContext) => _drawn = true;

    private async Task ReportAsync(MainWindow window, Compositor compositor)
    {
        try
        {
            while (window.IsVisible)
            {
                // The batch's Rendered task completes after the compositor draws the target. The
                // marker confirms the window was drawn, since a batch can finish with a surface skipped.
                if (await ReportWhenDrawnAsync(compositor.RequestCompositionBatchCommitAsync().Rendered))
                    return;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"Could not write the startup probe: {error.Message}");
        }
        finally
        {
            Dispatcher.UIThread.Post(() => ElementComposition.SetElementChildVisual(window, null));
        }
    }

    private async Task<bool> ReportWhenDrawnAsync(Task rendered)
    {
        // Stay on the UI thread: the loop in ReportAsync touches the window and the compositor.
        await rendered;
        if (!_drawn)
            return false;

        var renderedAt = DateTime.UtcNow;
        var workingSet = Environment.WorkingSet;
        using var process = Process.GetCurrentProcess();
        var elapsed = renderedAt - process.StartTime.ToUniversalTime();
        var temporaryPath = path + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, Format(elapsed, workingSet));
        File.Move(temporaryPath, path, overwrite: true);
        return true;
    }

    internal static string Format(TimeSpan elapsed, long workingSet) =>
        FormattableString.Invariant($$"""{"elapsedMilliseconds":{{elapsed.TotalMilliseconds}},"workingSetBytes":{{workingSet}}}""") + "\n";

    private static bool HasData(DashboardFrame frame) =>
        frame.Cpu is not null || frame.Memory is not null || frame.Network is not null ||
        frame.CpuMegahertz.HasValue || frame.LoadAverage.HasValue || frame.Temperatures.Hottest.HasValue ||
        frame.Battery is BatteryReading || frame.Volumes.Count > 0 || frame.Processes.Count > 0;
}
