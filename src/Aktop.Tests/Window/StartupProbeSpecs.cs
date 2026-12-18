using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Aktop.Actors;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Rendering.Composition;
using Xunit;

namespace Aktop.Tests.Window;

public sealed partial class DashboardWindowSpecs
{
    [Fact]
    public void Startup_probe_formats_one_json_line_with_numeric_values_in_any_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var line = StartupProbe.Format(TimeSpan.FromMilliseconds(123.5), 4_294_967_296);
            Assert.Equal("{\"elapsedMilliseconds\":123.5,\"workingSetBytes\":4294967296}\n", line);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [AvaloniaFact]
    public async Task Startup_probe_waits_for_a_render_with_dashboard_data()
    {
        var directory = Directory.CreateTempSubdirectory("aktop-startup-");
        var path = Path.Combine(directory.FullName, "probe.json");
        var window = new MainWindow(Stopwatch.GetTimestamp(), Machine, new StartupProbe(path));
        try
        {
            window.Show();
            window.Apply(new DashboardFrame());
            using var emptyFrame = window.CaptureRenderedFrame();
            Assert.Null(ElementComposition.GetElementChildVisual(window));
            Assert.False(File.Exists(path));

            window.Apply(ExampleFrame.CreateWithBattery());
            Assert.False(File.Exists(path));
            using var dataFrame = window.CaptureRenderedFrame();
            Assert.NotNull(dataFrame);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!File.Exists(path))
                await Task.Delay(10, timeout.Token);

            using var probe = JsonDocument.Parse(File.ReadAllText(path));
            Assert.True(probe.RootElement.GetProperty("elapsedMilliseconds").GetDouble() > 0);
            Assert.True(probe.RootElement.GetProperty("workingSetBytes").GetInt64() > 0);
        }
        finally
        {
            window.Close();
            directory.Delete(recursive: true);
        }
    }
}
