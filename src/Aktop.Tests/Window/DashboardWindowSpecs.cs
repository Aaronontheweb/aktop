using System.Diagnostics;
using Aktop.Actors;
using Aktop.Readers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

using Xunit;

namespace Aktop.Tests.Window;

public sealed class DashboardWindowSpecs
{
    private static readonly PlatformInfo Machine = new(
        "Ubuntu 24.04 LTS", "Linux 6.8", "x64", "AMD Ryzen 5 7600X", 12,
        DateTimeOffset.Now.AddDays(-3).AddHours(-4))
    {
        Limits = ["Process disk I/O might require additional privileges."]
    };

    private static readonly ProcessUsage[] SampleProcesses =
    [
        new(12, null, "Zebra", "Ada", 2, 50, 50, 15, 0),
        new(75, null, "alpha", "Carl", 5, 20, 10, 70, 0),
        new(53, null, "Beta", "Bri", 8, 30, 30, 30, 0),
        new(3, null, "zed", null, null, null, null, null, null)
    ];

    [AvaloniaFact]
    public void Sorting_each_column_persists_across_frames_and_toggles_direction()
    {
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var state = StateWithProcesses();
            window.Apply(state.TakeFrame(0).Frame);
            AssertOrder(table, [12, 53, 75, 3]);

            (string Header, int[] Order, int[] Reversed)[] columns =
            [
                ("NameHeader", [75, 53, 12, 3], [3, 12, 53, 75]),
                ("PidHeader", [75, 53, 12, 3], [3, 12, 53, 75]),
                ("OwnerHeader", [12, 53, 75, 3], [75, 53, 12, 3]),
                ("CpuHeader", [12, 53, 75, 3], [75, 53, 12, 3]),
                ("MemoryHeader", [12, 53, 75, 3], [75, 53, 12, 3]),
                ("IoHeader", [75, 53, 12, 3], [12, 53, 75, 3]),
                ("ThreadsHeader", [53, 75, 12, 3], [12, 75, 53, 3])
            ];
            var tick = 0L;
            foreach (var (header, expected, reversed) in columns)
            {
                var button = Find<Button>(table, header);
                Click(button);
                AssertOrder(table, expected);

                state = state.Record(SampleProcesses[0] with { StartTime = DateTimeOffset.UnixEpoch.AddTicks(++tick) }, tick);
                window.Apply(state.TakeFrame(tick).Frame);
                AssertOrder(table, expected);

                Click(button);
                AssertOrder(table, reversed);
            }

            window.Apply(state.Record(SampleProcesses[0] with { ThreadCount = 12 }, tick).TakeFrame(tick).Frame);
            AssertOrder(table, [75, 53, 12, 3]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Filter_matches_name_pid_or_owner_and_clear_restores_rows()
    {
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var filter = Find<TextBox>(table, "Filter");
            window.Apply(StateWithProcesses().TakeFrame(0).Frame);

            foreach (var (query, pid) in new[] { (" ALP ", 75), ("53", 53), ("aDa", 12) })
            {
                filter.Text = query;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(pid, Assert.Single(table.VisibleRows).Pid);
            }

            filter.Text = "missing";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(table.VisibleRows);
            var empty = Find<StackPanel>(table, "Empty");
            Assert.True(empty.IsVisible);
            Assert.Contains("No process matches that filter.", empty.Children.OfType<TextBlock>().Select(text => text.Text));
            Click(Assert.Single(empty.Children.OfType<Button>()));
            Dispatcher.UIThread.RunJobs();
            Assert.False(empty.IsVisible);
            Assert.Equal(4, table.VisibleRows.Count);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Unavailable_metrics_show_na_and_the_notice_updates_with_the_count()
    {
        var window = Open(platform: Machine with { OsName = "macOS 26.1" });
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var state = StateWithProcesses().Record(SampleProcesses[3] with { Pid = 99 }, 0);
            window.Apply(state.TakeFrame(0).Frame);
            var notice = Find<TextBlock>(table, "Notice");
            Assert.True(notice.IsVisible);
            Assert.StartsWith("2 processes belong to other users.", notice.Text);
            Assert.True(Find<StackPanel>(table, "NoticeRow").IsVisible);
            Assert.Equal("How to see everything", Find<Button>(table, "FullAccessLink").Content);
            var row = Assert.Single(table.VisibleRows, row => row.Pid == 3);
            Assert.Equal(["n/a", "n/a", "n/a", "n/a", "n/a"], [row.Owner, row.Cpu, row.Memory, row.Io, row.Threads]);
            Assert.Equal("n/a", Find<TextBlock>(window, "CpuTotal").Text);
            Assert.Equal("n/a", Find<TextBlock>(window, "Cached").Text);
            var tip = Assert.IsType<string>(ToolTip.GetTip(Find<TextBlock>(window, "LimitsNote")));
            Assert.StartsWith(Machine.Limits[0], tip);
            Assert.EndsWith("Click for how to see everything.", tip);

            window.Apply(state.ForgetProcess(3).ForgetProcess(99).TakeFrame(0).Frame);
            Assert.False(notice.IsVisible);
            Assert.False(Find<StackPanel>(table, "NoticeRow").IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Per_core_lanes_follow_row_height_and_switch_to_folded_heat_rows()
    {
        var window = Open();
        try
        {
            var cores = Find<CoreHistoryGraph>(window, "Cores");
            (int Count, CoreView Mode, int Fold)[] modes =
            [
                (12, CoreView.Graphs, 1), (64, CoreView.HeatMap, 1), (192, CoreView.Folded, 2)
            ];
            foreach (var (count, mode, fold) in modes)
            {
                var sample = new CpuUsage(35, 30, 5,
                    [.. Enumerable.Range(0, count).Select(i => new CoreUsage(i.ToString(), i < 2 ? 94 : 30))]);
                window.Apply(DashboardState.Empty.Record(sample, 0).TakeFrame(0).Frame);
                Assert.Equal(mode, cores.Mode);
                Assert.Equal(fold, cores.Fold);
                Assert.Equal($"2 of {count} above 90%", Find<TextBlock>(window, "HotCores").Text);
                using var rendered = window.CaptureRenderedFrame();
                Assert.NotNull(rendered);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(559, 3, 0, 1, 2)]
    [InlineData(560, 2, 0, 0, 1)]
    [InlineData(899, 2, 0, 0, 1)]
    [InlineData(900, 0, 0, 1, 2)]
    [InlineData(1279, 0, 0, 1, 2)]
    [InlineData(1280, 0, 0, 1, 0)]
    [InlineData(3840, 0, 0, 1, 0)]
    public void Panels_share_rows_at_the_responsive_breakpoints(int width, int processes, int memory, int network, int disks)
    {
        var window = Open(width);
        try
        {
            Assert.Equal(processes, Grid.GetRow(Find<ProcessTable>(window, "ProcessPanel")));
            Assert.Equal(memory, Grid.GetRow(Find<Grid>(window, "MemoryPanel")));
            Assert.Equal(network, Grid.GetRow(Find<Grid>(window, "NetworkPanel")));
            Assert.Equal(disks, Grid.GetRow(Find<Grid>(window, "DiskPanel")));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_large_table_realizes_only_a_viewport_of_rows_and_can_scroll()
    {
        var window = Open();
        try
        {
            var state = DashboardState.Empty;
            for (var i = 1; i <= 2300; i++)
                state = state.Record(new ProcessUsage(i, null, $"p{i}", "dev", 2, 1, i, 0, 0), 0);

            window.Apply(state.TakeFrame(0).Frame);
            using var image = window.CaptureRenderedFrame();
            var rows = Find<ListBox>(Find<ProcessTable>(window, "ProcessPanel"), "Rows");
            Assert.Equal(2300, rows.ItemCount);
            Assert.InRange(rows.GetRealizedContainers().Count(), 2, 60);
            rows.ScrollIntoView(2299);
            using var scrolled = window.CaptureRenderedFrame();
            Assert.NotNull(rows.ContainerFromIndex(2299));
            Assert.InRange(rows.GetRealizedContainers().Count(), 2, 60);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(1360, 900)]
    [InlineData(1020, 800)]
    [InlineData(760, 900)]
    public void Realistic_dashboard_renders_at_the_requested_size(int width, int height)
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var window = Open(width, height);
        try
        {
            window.Apply(ExampleFrame.Create());
            using var image = window.CaptureRenderedFrame();
            Assert.NotNull(image);
            Assert.Equal(new PixelSize(width, height), image.PixelSize);
            if (width >= 900)
            {
                foreach (var name in new[] { "MemoryGraph", "NetworkGraph", "DiskGraph" })
                {
                    var graph = Find<HistoryGraph>(window, name);
                    Assert.True(graph.Bounds.Height >= 32);
                    Assert.True(graph.TranslatePoint(new Point(0, graph.Bounds.Height), window)?.Y < height);
                }
                Assert.True(Find<TextBlock>(window, "Footer").TranslatePoint(default, window)?.Y < height);
            }
            var destination = Path.Combine(AppContext.BaseDirectory, "dashboard-screenshots");
            Directory.CreateDirectory(destination);
            image.Save(Path.Combine(destination, $"headless-{width}x{height}.png"), PngBitmapEncoderOptions.Default);
        }
        finally
        {
            window.Close();
        }
    }

    private static DashboardState StateWithProcesses() => SampleProcesses.Aggregate(
        DashboardState.Empty, (state, process) => state.Record(process, 0));

    private static MainWindow Open(int width = 1360, int height = 900, PlatformInfo? platform = null)
    {
        var window = new MainWindow(Stopwatch.GetTimestamp(), platform ?? Machine) { Width = width, Height = height };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        parent.FindControl<T>(name) ?? throw new InvalidOperationException($"Control {name} is missing.");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void AssertOrder(ProcessTable table, int[] expected) =>
        Assert.Equal(expected, table.VisibleRows.Select(row => row.Pid));
}
