using System.Diagnostics;
using Aktop.Actors;
using Aktop.Readers;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Xunit;

namespace Aktop.Tests.Window;

public sealed partial class DashboardWindowSpecs
{
    [AvaloniaTheory]
    [InlineData("CpuGraph", .5, "Total 48%", "User 38%", "System 8%")]
    [InlineData("MemoryGraph", .5, "Used 480 MB", "Cached 250 MB")]
    [InlineData("NetworkGraph", .1, "In 480 MB/s", "Out 960 MB/s")]
    [InlineData("NetworkGraph", .9, "In 480 MB/s", "Out 960 MB/s")]
    [InlineData("DiskGraph", .1, "Read 192 MB/s", "Write 288 MB/s")]
    [InlineData("DiskGraph", .9, "Read 192 MB/s", "Write 288 MB/s")]
    public void History_hover_snaps_to_the_nearest_sample_and_shows_each_band(
        string name, double height, params string[] expected)
    {
        var window = Open();
        try
        {
            window.Apply(HoverHistory().TakeFrame(Ticks(60)).Frame);
            using var initial = window.CaptureRenderedFrame();
            var graph = Find<HistoryGraph>(window, name);
            window.MouseMove(WindowPoint(window, graph, graph.Bounds.Width * (1 - 12.4 / 60), graph.Bounds.Height * height));

            var sample = Assert.IsType<HoverSample>(window.HoverTooltip.Sample);
            Assert.Equal("12 s ago", sample.Time);
            Assert.Equal(graph.Bounds.Width * .8, sample.X, 6);
            Assert.Equal(expected, Lines(sample));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(12, "Core 7 55%")]
    [InlineData(64, "Core 7 55%")]
    [InlineData(192, "Cores 14 to 15 63%")]
    public void Core_hover_reads_the_lane_or_heat_map_cell_under_the_pointer(int count, string expected)
    {
        var window = Open();
        try
        {
            window.Apply(HoverHistory(count).TakeFrame(Ticks(60)).Frame);
            using var initial = window.CaptureRenderedFrame();
            var graph = Find<CoreHistoryGraph>(window, "Cores");
            var width = graph.Bounds.Width - CoreHistoryGraph.Gutter - 248;
            var fraction = graph.Mode == CoreView.Graphs ? 1 - 12.4 / 60 : 96.5 / 120;
            var rowHeight = graph.Bounds.Height / (count / graph.Fold);
            window.MouseMove(WindowPoint(window, graph, CoreHistoryGraph.Gutter + width * fraction, 7.5 * rowHeight));

            var sample = Assert.IsType<HoverSample>(window.HoverTooltip.Sample);
            Assert.Equal("12 s ago", sample.Time);
            Assert.Equal(expected, Assert.Single(Lines(sample)));
            Assert.Equal(CoreHistoryGraph.Gutter + width * (graph.Mode == CoreView.Graphs ? .8 : fraction), sample.X, 6);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_stationary_pointer_keeps_its_offset_on_a_new_frame_until_it_exits()
    {
        var window = Open();
        try
        {
            var state = HoverHistory();
            window.Apply(state.TakeFrame(Ticks(60)).Frame);
            using var initial = window.CaptureRenderedFrame();
            var graph = Find<HistoryGraph>(window, "NetworkGraph");
            window.MouseMove(WindowPoint(window, graph, graph.Bounds.Width * (1 - 12.4 / 60), 8));
            var before = Assert.IsType<HoverSample>(window.HoverTooltip.Sample);
            Assert.Equal(["In 480 MB/s", "Out 960 MB/s"], Lines(before));

            window.Apply(state.Record(new NetworkUsage(0, null, []), Ticks(61)).TakeFrame(Ticks(61)).Frame);
            var after = Assert.IsType<HoverSample>(window.HoverTooltip.Sample);
            Assert.Equal("12 s ago", after.Time);
            Assert.Equal(before.X, after.X, 6);
            Assert.Equal(["In 490 MB/s", "Out 980 MB/s"], Lines(after));

            window.MouseMove(new Point(2, 2));
            Assert.Null(window.HoverTooltip.Sample);
            window.Apply(state.TakeFrame(Ticks(60)).Frame);
            Assert.Null(window.HoverTooltip.Sample);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_tooltip_flips_at_the_right_edge_and_touch_release_hides_it()
    {
        var window = Open();
        try
        {
            var state = HoverHistory().Record(new VolumeUsage("disk", "Data", 0, 1, 700, null, null), Ticks(60));
            window.Apply(state.TakeFrame(Ticks(60)).Frame);
            using var initial = window.CaptureRenderedFrame();
            var graph = Find<HistoryGraph>(window, "DiskGraph");
            var pointer = WindowPoint(window, graph, graph.Bounds.Width - 2, 8);
            using var touch = window.TouchBegin(pointer);
            var sample = Assert.IsType<HoverSample>(window.HoverTooltip.Sample);
            Assert.Equal("now", sample.Time);
            Assert.Equal(["Read 700 B/s", "Write n/a"], Lines(sample));

            using var hovered = window.CaptureRenderedFrame();
            var bounds = window.HoverTooltip.TooltipBounds;
            Assert.True(new Rect(window.ClientSize).Contains(bounds));
            Assert.True(bounds.Right < pointer.X);

            window.TouchEnd(touch, pointer);
            Assert.Null(window.HoverTooltip.Sample);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("NetworkGraph", 12, "network")]
    [InlineData("Cores", 64, "heat-map")]
    public void Hover_renders_on_the_dashboard(string name, int cores, string screenshot)
    {
        var window = Open();
        try
        {
            window.Apply(ExampleFrame.Create(cores));
            using var initial = window.CaptureRenderedFrame();
            var graph = Find<HoverGraph>(window, name);
            window.MouseMove(WindowPoint(window, graph, graph.Bounds.Width * .64, graph.Bounds.Height * .31));
            Assert.IsType<HoverSample>(window.HoverTooltip.Sample);

            using var image = window.CaptureRenderedFrame();
            Assert.NotNull(image);
            Assert.True(window.HoverTooltip.TooltipBounds.Width > 0);
            var destination = Environment.GetEnvironmentVariable("AKTOP_HOVER_SCREENSHOTS") ??
                Path.Combine(AppContext.BaseDirectory, "dashboard-screenshots");
            Directory.CreateDirectory(destination);
            image.Save(Path.Combine(destination, $"hover-{screenshot}.png"), PngBitmapEncoderOptions.Default);
        }
        finally
        {
            window.Close();
        }
    }

    private static Point WindowPoint(MainWindow window, HoverGraph graph, double x, double y) =>
        graph.TranslatePoint(new Point(x, y), window) ?? throw new InvalidOperationException("Graph is detached.");

    private static string[] Lines(HoverSample sample) =>
        sample.Rows.Select(row => $"{row.Label} {row.Value}").ToArray();

    private static long Ticks(int seconds) => seconds * Stopwatch.Frequency;

    private static DashboardState HoverHistory(int cores = 12)
    {
        var state = DashboardState.Empty;
        foreach (var second in new[] { 47, 48, 49, 60 })
        {
            var time = Ticks(second);
            state = state.Record(new CpuUsage(second, second - 10, second - 40,
                    [.. Enumerable.Range(0, cores).Select(i => new CoreUsage(i.ToString(), (second + i) % 100))]), time)
                .Record(new MemorySample(new((ulong)second * 10_000_000, 1_000_000_000, 0, 0, null, 250_000_000)), time)
                .Record(new NetworkUsage(second * 10_000_000d, second * 20_000_000d, []), time)
                .Record(new VolumeUsage("disk", "Data", 0, 1, second * 4_000_000d, second * 6_000_000d, null), time);
        }
        return state;
    }
}
