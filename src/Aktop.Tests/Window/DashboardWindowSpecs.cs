using System.Collections.Immutable;
using System.Diagnostics;
using Aktop.Actors;
using Aktop.Readers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

using Xunit;

namespace Aktop.Tests.Window;

public sealed partial class DashboardWindowSpecs
{
    private static readonly PlatformInfo Machine = new(
        "Ubuntu 24.04 LTS", "Linux 6.8", "x64", "AMD Ryzen 5 7600X", 12,
        DateTimeOffset.Now.AddDays(-3).AddHours(-4))
    {
        Limits = ["Process disk I/O might require additional privileges."]
    };

    private static readonly ProcessUsage[] SampleProcesses =
    [
        new(12, DateTimeOffset.UnixEpoch, "Zebra", "Ada", 2, 50, 50, 15, 0, "/usr/bin/zebra --worker queue"),
        new(75, null, "alpha", "Carl", 5, 20, 10, 70, 0),
        new(53, null, "Beta", "Bri", 8, 30, 30, 30, 0),
        new(3, null, "zed", null, null, null, null, null, null)
    ];

    [AvaloniaTheory]
    [InlineData(1360, 6, null, null, 12, "6 cores, 12 threads")]
    [InlineData(1360, 10, 6, 4, 16, "10 cores (6 performance, 4 efficiency), 16 threads")]
    [InlineData(1360, 8, null, null, 8, "8 cores")]
    [InlineData(1360, null, null, null, 16, "16 threads")]
    [InlineData(760, 10, 6, 4, 16, "10 cores (6 performance, 4 efficiency), 16 threads")]
    public void Cpu_shape_is_visible_in_the_wide_heading_and_in_the_model_tooltip_on_narrow_windows(
        int width, int? physical, int? performance, int? efficiency, int logical, string expected)
    {
        var window = Open(width, platform: Machine with
        {
            CpuShape = new(physical, performance, efficiency), LogicalCores = logical
        });
        try
        {
            var shape = Find<TextBlock>(window, "CpuShape");
            Assert.Equal(expected, shape.Text);
            Assert.Equal(width == 1360, shape.IsVisible);
            if (!shape.IsVisible)
                Assert.EndsWith(expected, Assert.IsType<string>(ToolTip.GetTip(Find<TextBlock>(window, "CpuModel"))));
            else
            {
                var legend = Find<StackPanel>(window, "CpuLegend");
                var limits = Find<PathIcon>(window, "LimitsNote");
                Assert.True(limits.TranslatePoint(new Point(limits.Bounds.Width, 0), window)?.X
                            <= legend.TranslatePoint(default, window)?.X);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Battery_appearance_tracks_availability_charge_state_and_remaining_time()
    {
        var window = Open();
        try
        {
            var item = Find<StackPanel>(window, "BatteryItem");
            var percent = Find<TextBlock>(window, "BatteryPercent");
            var time = Find<TextBlock>(window, "BatteryTime");
            var mark = Find<PathIcon>(window, "BatteryCharging");
            var fill = Find<Border>(window, "BatteryFill");
            var limits = Find<PathIcon>(window, "LimitsNote");
            window.Apply(new DashboardFrame());
            Assert.False(item.IsVisible);
            Assert.DoesNotContain(Machine.BatteryLimit, Assert.IsType<string>(ToolTip.GetTip(limits)));

            var reading = new BatteryReading(82, BatteryState.Discharging, false, TimeSpan.FromMinutes(134));
            window.Apply(new DashboardFrame { Battery = reading });
            Assert.True(item.IsVisible);
            Assert.Equal("82%", percent.Text);
            Assert.Equal("2 h 14 m left", time.Text);
            Assert.True(time.IsVisible);
            Assert.False(mark.IsVisible);
            Assert.Equal(13 * .82, fill.Width, 6);
            var tip = Assert.IsType<string>(ToolTip.GetTip(item));
            Assert.StartsWith("Discharging", tip);
            Assert.EndsWith("02:14:00", tip);

            foreach (var (value, color) in new[] { (20, "#a9bec5"), (19, "#ffab73"), (10, "#ffab73"), (9, "#e8663f") })
            {
                window.Apply(new DashboardFrame { Battery = reading with { Percent = value } });
                Assert.Equal(Color.Parse(color), Assert.IsAssignableFrom<ISolidColorBrush>(fill.Background).Color);
            }

            window.Apply(new DashboardFrame
            {
                Battery = new BatteryReading(9, BatteryState.Charging, true, TimeSpan.FromMinutes(40))
            });
            Assert.True(mark.IsVisible);
            Assert.Equal("40 m to full", time.Text);
            Assert.Equal(Color.Parse("#a9bec5"), Assert.IsAssignableFrom<ISolidColorBrush>(fill.Background).Color);

            window.Apply(new DashboardFrame { Battery = Unavailable.Instance });
            Assert.True(item.IsVisible);
            Assert.Equal("n/a", percent.Text);
            Assert.False(time.IsVisible);
            Assert.False(mark.IsVisible);
            Assert.Contains(Machine.BatteryLimit, Assert.IsType<string>(ToolTip.GetTip(limits)));

            window.Apply(new DashboardFrame());
            Assert.False(item.IsVisible);
            Assert.DoesNotContain(Machine.BatteryLimit, Assert.IsType<string>(ToolTip.GetTip(limits)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Example_dashboard_with_battery_renders_at_1360_by_900()
    {
        var window = Open(platform: Machine with { CpuShape = new(6) });
        try
        {
            window.Apply(ExampleFrame.CreateWithBattery());
            using var image = window.CaptureRenderedFrame();
            Assert.NotNull(image);
            Assert.Equal(new PixelSize(1360, 900), image.PixelSize);
            Assert.Equal("82%", Find<TextBlock>(window, "BatteryPercent").Text);
            var destination = Path.Combine(AppContext.BaseDirectory, "dashboard-screenshots");
            Directory.CreateDirectory(destination);
            image.Save(Path.Combine(destination, "shape-headless-battery-1360.png"), PngBitmapEncoderOptions.Default);
        }
        finally
        {
            window.Close();
        }
    }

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
    public void Filter_matches_program_pid_owner_and_command_and_both_clear_controls_work()
    {
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var filter = Find<TextBox>(table, "Filter");
            window.Apply(StateWithProcesses().TakeFrame(0).Frame);

            foreach (var (query, pid) in new[] { (" ALP ", 75), ("53", 53), ("aDa", 12), ("WORKER", 12) })
            {
                filter.Text = query;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(pid, Assert.Single(table.VisibleRows).Pid);
            }

            var count = Find<TextBlock>(table, "ProcessCount");
            Assert.Equal("1 matching of 4", count.Text);
            Find<ListBox>(table, "Rows").SelectedIndex = 0;
            Assert.Equal("1 of 1", count.Text);
            filter.Focus();
            using (window.CaptureRenderedFrame())
            {
                var clear = Assert.Single(filter.GetVisualDescendants().OfType<Button>(), button => button.IsVisible);
                Click(window, clear);
            }
            Assert.Equal(4, table.VisibleRows.Count);

            filter.Focus();
            filter.Text = "worker";
            Dispatcher.UIThread.RunJobs();
            Press(window, PhysicalKey.Escape);
            Assert.Equal(4, table.VisibleRows.Count);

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

    [AvaloniaTheory]
    [InlineData(1800, true)]
    [InlineData(1360, false)]
    [InlineData(760, false)]
    public void Process_cells_show_machine_share_and_commands_for_the_available_width(int width, bool showCommand)
    {
        var window = Open(width, 1260, Machine with { LogicalCores = 8 });
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var state = StateWithProcesses().Record(SampleProcesses[0] with { CpuPercent = 3200 }, 0)
                .Record(new CpuUsage(19, 16, 3, []), 0);
            window.Apply(state.TakeFrame(0).Frame);
            using var image = window.CaptureRenderedFrame();

            Assert.Equal("19%", Find<TextBlock>(window, "CpuTotal").Text);
            Assert.Equal($"{1520:N0}m of {8000:N0}m in use (1000m is one core)", ToolTip.GetTip(Find<TextBlock>(window, "CpuTotal")));
            Assert.Equal("Program", Find<Button>(table, "NameHeader").Content);
            Assert.Equal(showCommand, Find<TextBlock>(table, "CommandHeader").IsVisible);
            Assert.Equal("Share of the whole machine's CPU: 100% means every core is busy. Hover a value to see it in millicores.",
                ToolTip.GetTip(Find<Button>(table, "CpuHeader")));

            var rows = Find<ListBox>(table, "Rows");
            var row = Assert.IsType<ListBoxItem>(rows.ContainerFromIndex(0));
            var program = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ProgramCell");
            var command = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CommandCell");
            var cpu = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == $"{400:F1}%");
            Assert.Equal($"{32000:N0}m (1000m is one core fully busy)", ToolTip.GetTip(cpu));
            Assert.True(cpu.TextLayout.Width <= cpu.Bounds.Width);
            Assert.Equal("Zebra", program.Text);
            Assert.Equal(SampleProcesses[0].CommandLine, ToolTip.GetTip(program));
            Assert.Equal(showCommand, command.IsVisible);
            Assert.Equal(SampleProcesses[0].CommandLine, command.Text);
            Assert.Equal(TextTrimming.CharacterEllipsis, command.TextTrimming);
            Assert.Equal("n/a", table.VisibleRows[^1].Cpu);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Idle_rows_dim_only_with_zero_rounded_cpu_and_known_zero_io()
    {
        var window = Open();
        try
        {
            var process = SampleProcesses[0] with { CpuPercent = .04, ReadPerSecond = 0, WrittenPerSecond = 0 };
            var state = DashboardState.Empty.Record(process, 0);
            window.Apply(state.TakeFrame(0).Frame);
            using var image = window.CaptureRenderedFrame();

            var table = Find<ProcessTable>(window, "ProcessPanel");
            var rows = Find<ListBox>(table, "Rows");
            var row = Assert.IsType<ListBoxItem>(rows.ContainerFromIndex(0));
            var cells = Assert.Single(row.GetVisualDescendants().OfType<ProcessCells>());
            Assert.Equal(.45, cells.Opacity);

            foreach (var sample in new[]
            {
                process with { CpuPercent = .06 }, process with { ReadPerSecond = .01 },
                process with { WrittenPerSecond = .01 }, process with { CpuPercent = null },
                process with { ReadPerSecond = null }
            })
            {
                window.Apply(state.Record(sample, 1).TakeFrame(1).Frame);
                Assert.Equal(1, cells.Opacity);
            }

            window.Apply(state.TakeFrame(2).Frame);
            Assert.Equal(.45, cells.Opacity);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Selection_follows_the_process_through_keyboard_moves_sorts_and_frames()
    {
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var rows = Find<ListBox>(table, "Rows");
            var count = Find<TextBlock>(table, "ProcessCount");
            var state = StateWithProcesses();
            for (var i = 100; i < 140; i++)
                state = state.Record(SampleProcesses[3] with { Pid = i }, 0);

            window.Apply(state.TakeFrame(0).Frame);
            using var image = window.CaptureRenderedFrame();
            Assert.Equal("44", count.Text);
            var first = Assert.IsType<ListBoxItem>(rows.ContainerFromIndex(0));
            Click(window, first);
            Assert.True(first.IsSelected);
            Assert.Equal("1 of 44", count.Text);

            Press(window, PhysicalKey.ArrowDown);
            Assert.Equal("2 of 44", count.Text);
            Press(window, PhysicalKey.ArrowUp);
            Assert.Equal("1 of 44", count.Text);
            var viewport = Assert.IsType<ScrollViewer>(rows.Scroll).Viewport.Height;
            var page = (int)(viewport / first.Bounds.Height);
            Assert.InRange(page, 2, 43);
            Press(window, PhysicalKey.PageDown);
            Assert.Equal(page, rows.SelectedIndex);
            Press(window, PhysicalKey.PageUp);
            Assert.Equal("1 of 44", count.Text);
            Press(window, PhysicalKey.End);
            Assert.Equal("44 of 44", count.Text);
            Press(window, PhysicalKey.Home);
            Assert.Equal("1 of 44", count.Text);

            Click(Find<Button>(table, "NameHeader"));
            Assert.Equal(12, Assert.IsType<ProcessSlot>(rows.SelectedItem).Pid);
            Assert.Equal("3 of 44", count.Text);

            var current = SampleProcesses[0];
            state = state.Record(current with { Name = "aardvark" }, 1);
            window.Apply(state.TakeFrame(1).Frame);
            Assert.Equal(12, Assert.IsType<ProcessSlot>(rows.SelectedItem).Pid);
            Assert.Equal("1 of 44", count.Text);

            var reused = state.Record(current with { StartTime = current.StartTime?.AddSeconds(1) }, 2);
            window.Apply(reused.TakeFrame(2).Frame);
            Assert.Null(rows.SelectedItem);
            Assert.Equal("44", count.Text);

            Press(window, PhysicalKey.Home);
            var selectedPid = Assert.IsType<ProcessSlot>(rows.SelectedItem).Pid;
            window.Apply(reused.ForgetProcess(selectedPid).TakeFrame(3).Frame);
            Assert.Null(rows.SelectedItem);
            Assert.Equal("43", count.Text);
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
            var tip = Assert.IsType<string>(ToolTip.GetTip(Find<PathIcon>(window, "LimitsNote")));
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
    public void Per_core_lanes_reuse_their_gradient_across_samples_and_resizes()
    {
        var graph = new CoreHistoryGraph();
        graph.Configure(20, false, 248);
        graph.SetHistory(new DashboardFrame { Cpu = new CpuUsage(30, 25, 5, [new("0", 30)]) });
        var fill = graph.LaneFill;
        Assert.Equal(new RelativePoint(0, 18, RelativeUnit.Absolute), fill.StartPoint);

        graph.SetHistory(new DashboardFrame { Cpu = new CpuUsage(50, 45, 5, [new("0", 50)]) });
        Assert.Same(fill, graph.LaneFill);

        graph.Configure(30, false, 248);
        Assert.Same(fill, graph.LaneFill);
        Assert.Equal(new RelativePoint(0, 28, RelativeUnit.Absolute), fill.StartPoint);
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

    [AvaloniaFact]
    public void Cpu_clock_load_and_temperatures_follow_the_latest_sensor_values()
    {
        var window = Open();
        try
        {
            var state = DashboardState.Empty.Record(new CpuUsage(40, 25, 15,
                [new("17", 30), new("3", 60), new("8", 20)]), 0);
            window.Apply(state.TakeFrame(0).Frame);

            var clock = Find<TextBlock>(window, "CpuClock");
            var load = Find<TextBlock>(window, "CpuLoad");
            var peak = Find<TextBlock>(window, "CpuTemperature");
            var cores = Find<CoreHistoryGraph>(window, "Cores");
            Assert.Equal("n/a", clock.Text);
            Assert.False(load.IsVisible);
            Assert.Equal("Temp n/a", peak.Text);

            var temperatures = new CpuTemperatures(ImmutableDictionary<string, double>.Empty.Add("3", 72).Add("17", 59), 68);
            state = state.Record(new CpuClockSample(3000), 1)
                .Record(new LoadAverageSample(new(.5, 1.25, 2)), 1)
                .Record(new CpuTemperatureSample(temperatures), 1);
            window.Apply(state.TakeFrame(1).Frame);
            Assert.Equal(Display.Gigahertz(3000), clock.Text);
            Assert.True(load.IsVisible);
            Assert.Equal($"Load {.5:F2} / {1.25:F2} / {2d:F2}", load.Text);
            Assert.Equal("Temp 72 °C", peak.Text);
            Assert.Equal(["59 °C", "72 °C", "n/a"], Enumerable.Range(0, 3).Select(cores.TemperatureLabel));

            state = state.Record(new CpuClockSample(null), 2).Record(new LoadAverageSample(null), 2)
                .Record(new CpuTemperatureSample(CpuTemperatures.Unavailable with { Package = 65 }), 2);
            window.Apply(state.TakeFrame(2).Frame);
            Assert.Equal("n/a", clock.Text);
            Assert.False(load.IsVisible);
            Assert.Equal("Package 65 °C", peak.Text);
            Assert.Equal("n/a", cores.TemperatureLabel(0));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(80, "#a9bec5")]
    [InlineData(81, "#ffab73")]
    [InlineData(95, "#ffab73")]
    [InlineData(96, "#e8663f")]
    public void Memory_percentages_and_swap_bar_follow_their_own_totals(int swapUsed, string fill)
    {
        var window = Open();
        try
        {
            var memory = new MemoryReading(600, 1000, (ulong)swapUsed, 100, 400, 250, 150);
            window.Apply(DashboardState.Empty.Record(new MemorySample(memory), 0).TakeFrame(0).Frame);
            foreach (var (name, value) in new[] { ("Used", .6), ("Available", .4), ("Cached", .25), ("Free", .15) })
            {
                Assert.Equal(value, Find<SpaceBar>(window, name + "Bar").Value);
                Assert.Equal(Display.Percent(value * 100), Find<TextBlock>(window, name + "Percent").Text);
            }

            var swap = Find<SpaceBar>(window, "SwapBar");
            Assert.Equal(swapUsed / 100d, swap.Value);
            Assert.Equal(Color.Parse(fill), Assert.IsAssignableFrom<ISolidColorBrush>(swap.Fill).Color);
            Assert.Equal($"{swapUsed}%", Find<TextBlock>(window, "SwapPercent").Text);

            window.Apply(new DashboardFrame());
            Assert.Null(swap.Value);
            Assert.Equal("n/a", Find<TextBlock>(window, "Swap").Text);
            Assert.Equal("n/a", Find<TextBlock>(window, "FreePercent").Text);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Each_disk_has_a_busy_bar_and_an_unavailable_disk_has_no_fill()
    {
        var window = Open();
        try
        {
            window.Apply(DashboardState.Empty
                .Record(new VolumeUsage("a", "Data", 50, 100, 0, 0, 42), 0)
                .Record(new VolumeUsage("b", "Backup", 50, 100, 0, 0, null), 0)
                .TakeFrame(0).Frame);
            using var image = window.CaptureRenderedFrame();
            var volumes = Find<ItemsControl>(window, "Volumes");
            var bars = volumes.GetVisualDescendants().OfType<SpaceBar>().Where(bar => bar.Name == "BusyBar").ToArray();
            Assert.Collection(bars, bar => Assert.Equal(.42, bar.Value), bar => Assert.Null(bar.Value));
            var labels = volumes.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text);
            Assert.Contains("42%", labels);
            Assert.Contains("n/a", labels);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Refresh_buttons_step_and_clamp_and_the_header_shows_local_time()
    {
        var window = Open();
        try
        {
            var changes = new List<TimeSpan>();
            window.RefreshChanged += change => changes.Add(change.Interval);
            var label = Find<TextBlock>(window, "RefreshInterval");
            var faster = Find<Button>(window, "FasterRefresh");
            var slower = Find<Button>(window, "SlowerRefresh");
            Assert.Matches(@"^\d{2}:\d{2}:\d{2}$", Find<TextBlock>(window, "Clock").Text!);
            Assert.Equal("1 s", label.Text);
            Click(faster);
            Assert.False(faster.IsEnabled);
            Click(faster);
            Assert.Equal("500 ms", label.Text);
            foreach (var expected in new[] { "1 s", "2 s", "5 s" })
            {
                Click(slower);
                Assert.Equal(expected, label.Text);
            }
            Assert.False(slower.IsEnabled);
            Click(slower);
            Assert.Equal("5 s", label.Text);
            Assert.Equal([.5, 1, 2, 5], changes.Select(change => change.TotalSeconds));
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
            Find<ToggleButton>(Find<ProcessTable>(window, "ProcessPanel"), "TreeToggle").IsChecked = true;
            if (width < 900)
            {
                Dispatcher.UIThread.RunJobs();
                Find<ScrollViewer>(window, "DashboardScroll").ScrollToEnd();
            }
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
            else
            {
                var table = Find<ProcessTable>(window, "ProcessPanel");
                Assert.True(table.TranslatePoint(new Point(0, table.Bounds.Height), window)?.Y < height);
            }
            var destination = Path.Combine(AppContext.BaseDirectory, "dashboard-screenshots");
            Directory.CreateDirectory(destination);
            image.Save(Path.Combine(destination, $"tree-headless-{width}x{height}.png"), PngBitmapEncoderOptions.Default);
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

    private static void Click(MainWindow window, Control control)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window);
        var position = Assert.IsType<Point>(point);
        window.MouseDown(position, MouseButton.Left);
        window.MouseUp(position, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(MainWindow window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void AssertOrder(ProcessTable table, int[] expected) =>
        Assert.Equal(expected, table.VisibleRows.Select(row => row.Pid));
}
