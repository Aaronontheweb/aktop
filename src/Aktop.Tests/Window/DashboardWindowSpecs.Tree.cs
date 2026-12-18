using System.Collections.Immutable;
using System.Diagnostics;
using Aktop.Actors;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace Aktop.Tests.Window;

public sealed partial class DashboardWindowSpecs
{
    private static DashboardFrame TreeFrame() => new()
    {
        Processes = new[]
        {
            new ProcessUsage(1, DateTimeOffset.UnixEpoch, "Browser", "dev", 2, 1_000, 10, 4, 10, "browser --profile dev"),
            new ProcessUsage(2, DateTimeOffset.UnixEpoch, "Renderer", "dev", 2, 2_000, 30, 20, 15, ParentPid: 1),
            new ProcessUsage(3, DateTimeOffset.UnixEpoch, "Worker", "dev", 2, 3_000, 40, 12, 9, ParentPid: 2),
            new ProcessUsage(4, DateTimeOffset.UnixEpoch, "GPU", "dev", 2, 4_000, 20, 2, 8, ParentPid: 1),
            new ProcessUsage(5, DateTimeOffset.UnixEpoch, "Editor", "dev", 2, 5_000, 15, 0, 0)
        }.ToImmutableSortedDictionary(process => process.Pid, process => process)
    };

    [AvaloniaFact]
    public void Tree_uses_indented_recycled_rows_and_discloses_only_parents()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var window = Open(1800, 1000);
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var rows = Find<ListBox>(table, "Rows");
            var toggle = Find<ToggleButton>(table, "TreeToggle");
            var frame = TreeFrame();
            window.Apply(frame with
            {
                Processes = frame.Processes.Add(6, frame.Processes[3] with { Pid = 6, ParentPid = 3 })
                    .Add(7, frame.Processes[3] with { Pid = 7, ParentPid = 6 })
            });
            using var flat = window.CaptureRenderedFrame();
            Assert.False(toggle.IsChecked);
            Assert.False(Find<ToggleButton>(table, "ReverseToggle").IsChecked);
            AssertOrder(table, [3, 6, 7, 2, 4, 5, 1]);
            Assert.False(RowControl<Button>(rows, 0, "Disclosure").IsVisible);
            var firstSlot = table.VisibleRows[0];

            Click(window, toggle);
            using var tree = window.CaptureRenderedFrame();
            Assert.True(toggle.IsChecked);
            AssertOrder(table, [5, 1, 2, 3, 6, 7, 4]);
            Assert.Same(firstSlot, table.VisibleRows[0]);
            var program = RowControl<TextBlock>(rows, 1, "ProgramCell");
            var command = RowControl<TextBlock>(rows, 1, "CommandCell");
            var disclosure = RowControl<Button>(rows, 1, "Disclosure");
            Assert.Equal("Collapse child processes", AutomationProperties.GetName(disclosure));
            Assert.True(disclosure.IsVisible);
            Assert.Equal("browser --profile dev", ToolTip.GetTip(program));
            Assert.True(command.IsVisible);
            Assert.Equal(command.Text, ToolTip.GetTip(command));
            Assert.False(RowControl<Button>(rows, 5, "Disclosure").IsVisible);

            var root = ProgramX(rows, window, 1);
            Assert.Equal(root + 14, ProgramX(rows, window, 2));
            Assert.Equal(root + 28, ProgramX(rows, window, 3));
            Assert.Equal(root + 42, ProgramX(rows, window, 4));
            Assert.Equal(root + 42, ProgramX(rows, window, 5));

            Click(window, toggle);
            AssertOrder(table, [3, 6, 7, 2, 4, 5, 1]);
            Assert.False(RowControl<Button>(rows, 0, "Disclosure").IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Program_tooltip_shows_the_real_parent_of_a_promoted_row()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var rows = Find<ListBox>(table, "Rows");
            var toggle = Find<ToggleButton>(table, "TreeToggle");
            toggle.IsChecked = true;
            var frame = TreeFrame();
            var browser = frame.Processes[1] with { ParentPid = 2140 };
            var launcher = new ProcessUsage(2140, DateTimeOffset.UnixEpoch, "gnome-shell", "dev", null, null, null, null, null);
            var processes = frame.Processes.SetItem(1, browser).Add(2140, launcher);
            window.Apply(frame with { Processes = processes });
            using var tree = window.CaptureRenderedFrame();

            AssertOrder(table, [5, 1, 2, 3, 4, 2140]);
            var program = RowControl<TextBlock>(rows, 1, "ProgramCell");
            Assert.Equal("browser --profile dev\nStarted by gnome-shell (PID 2140)", ToolTip.GetTip(program));

            window.Apply(frame with { Processes = processes.SetItem(1, browser with { CommandLine = null }) });
            Assert.Equal("Started by gnome-shell (PID 2140)", ToolTip.GetTip(program));

            toggle.IsChecked = false;
            AssertOrder(table, [3, 2, 4, 5, 1, 2140]);
            Assert.Null(ToolTip.GetTip(RowControl<TextBlock>(rows, 4, "ProgramCell")));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Disclosure_click_moves_hidden_selection_to_parent_and_shows_subtree_totals()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var rows = Find<ListBox>(table, "Rows");
            var count = Find<TextBlock>(table, "ProcessCount");
            Find<ToggleButton>(table, "TreeToggle").IsChecked = true;
            window.Apply(TreeFrame());
            using var expanded = window.CaptureRenderedFrame();
            Click(window, RowControl<TextBlock>(rows, 3, "ProgramCell"));
            Assert.Equal("4 of 5", count.Text);
            Click(window, RowControl<Button>(rows, 1, "Disclosure"));
            using var collapsed = window.CaptureRenderedFrame();

            AssertOrder(table, [5, 1]);
            var parent = Assert.IsType<ProcessSlot>(rows.SelectedItem);
            Assert.Equal(1, parent.Pid);
            Assert.Equal("2 of 2", count.Text);
            Assert.Equal([$"{100d / 12:F1}%", "10.0 KB", "80 B/s"], [parent.Cpu, parent.Memory, parent.Io]);
            var disclosure = RowControl<Button>(rows, 1, "Disclosure");
            Assert.Equal("Expand child processes", AutomationProperties.GetName(disclosure));
            var marker = RowControl<TextBlock>(rows, 1, "CollapsedCount");
            Assert.True(marker.IsVisible);
            Assert.Equal("+3", marker.Text);
            Assert.Equal("Values include 3 child processes.\nbrowser --profile dev", ToolTip.GetTip(marker));

            Click(window, disclosure);
            AssertOrder(table, [5, 1, 2, 3, 4]);
            Assert.Equal([$"{10d / 12:F1}%", "1.0 KB", "14 B/s"], [parent.Cpu, parent.Memory, parent.Io]);
            Assert.False(marker.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Left_and_right_collapse_and_expand_and_the_key_survives_frames_and_sorts()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            var rows = Find<ListBox>(table, "Rows");
            var toggle = Find<ToggleButton>(table, "TreeToggle");
            toggle.IsChecked = true;
            var frame = TreeFrame();
            window.Apply(frame);
            using var image = window.CaptureRenderedFrame();
            Click(window, RowControl<TextBlock>(rows, 1, "ProgramCell"));
            Press(window, PhysicalKey.ArrowLeft);
            Press(window, PhysicalKey.ArrowLeft);
            AssertOrder(table, [5, 1]);
            Press(window, PhysicalKey.ArrowRight);
            Press(window, PhysicalKey.ArrowRight);
            AssertOrder(table, [5, 1, 2, 3, 4]);
            Press(window, PhysicalKey.ArrowLeft);

            var updated = frame.Processes.SetItem(2, frame.Processes[2] with { CpuPercent = 50 });
            window.Apply(frame with { Processes = updated });
            AssertOrder(table, [5, 1]);
            Assert.Equal($"{120d / 12:F1}%", table.VisibleRows[1].Cpu);
            Click(Find<Button>(table, "NameHeader"));
            AssertOrder(table, [1, 5]);
            Assert.Equal(1, Assert.IsType<ProcessSlot>(rows.SelectedItem).Pid);
            toggle.IsChecked = false;
            AssertOrder(table, [1, 5, 4, 2, 3]);
            toggle.IsChecked = true;
            AssertOrder(table, [1, 5]);

            var start = DateTimeOffset.UnixEpoch.AddSeconds(1);
            var reused = updated.SetItems(updated.Values.Select(process =>
                KeyValuePair.Create(process.Pid, process with { StartTime = start })));
            window.Apply(frame with { Processes = reused });
            AssertOrder(table, [1, 4, 2, 3, 5]);
            Assert.Null(rows.SelectedItem);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reverse_and_the_sorted_header_flip_the_same_order(bool tree)
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            Find<ToggleButton>(table, "TreeToggle").IsChecked = tree;
            var reverse = Find<ToggleButton>(table, "ReverseToggle");
            var cpu = Find<Button>(table, "CpuHeader");
            window.Apply(TreeFrame());
            using var image = window.CaptureRenderedFrame();
            var normal = tree ? new[] { 5, 1, 2, 3, 4 } : [3, 2, 4, 5, 1];
            var reversed = tree ? new[] { 1, 4, 2, 3, 5 } : [1, 5, 4, 2, 3];
            AssertOrder(table, normal);

            Click(window, reverse);
            AssertOrder(table, reversed);
            Assert.Equal("CPU ↑", cpu.Content);
            Assert.True(reverse.IsChecked);
            Click(window, cpu);
            AssertOrder(table, normal);
            Assert.Equal("CPU ↓", cpu.Content);
            Assert.False(reverse.IsChecked);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_filter_dims_context_rows_and_temporarily_opens_collapsed_paths()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            Find<ToggleButton>(table, "TreeToggle").IsChecked = true;
            var filter = Find<TextBox>(table, "Filter");
            var rows = Find<ListBox>(table, "Rows");
            window.Apply(TreeFrame());
            using var initial = window.CaptureRenderedFrame();
            Click(window, RowControl<Button>(rows, 1, "Disclosure"));

            filter.Text = "worker";
            Dispatcher.UIThread.RunJobs();
            using var filtered = window.CaptureRenderedFrame();
            AssertOrder(table, [1, 2, 3]);
            Assert.Equal("1 matching of 5", Find<TextBlock>(table, "ProcessCount").Text);
            Assert.Equal([.45, .45, 1], Enumerable.Range(0, 3).Select(i =>
                RowControl<ProcessCells>(rows, i, "Cells").Opacity));
            Assert.False(RowControl<Button>(rows, 0, "Disclosure").IsEnabled);

            filter.Clear();
            Dispatcher.UIThread.RunJobs();
            AssertOrder(table, [5, 1]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Updates_a_thousand_process_rows_within_a_generous_budget(bool tree)
    {
        var cancellation = TestContext.Current.CancellationToken;
        const int count = 1000;
        const int iterations = 200;
        var processes = Enumerable.Range(1, count).Select(pid =>
            new ProcessUsage(pid, null, $"p{pid}", "dev", 2, 1, pid % 7, 0, 0, ParentPid: pid / 4))
            .ToImmutableSortedDictionary(process => process.Pid, process => process);
        var a = new DashboardFrame { Processes = processes };
        var b = a with
        {
            Processes = processes.SetItems(processes.Select(pair =>
                KeyValuePair.Create(pair.Key, pair.Value with { CpuPercent = (pair.Key + 1) % 7 })))
        };
        var window = Open();
        try
        {
            var table = Find<ProcessTable>(window, "ProcessPanel");
            Find<ToggleButton>(table, "TreeToggle").IsChecked = tree;
            table.Apply(a);
            using var image = window.CaptureRenderedFrame();
            var rows = Find<ListBox>(table, "Rows");
            var first = table.VisibleRows[0];
            for (var i = 0; i < 30; i++)
                table.Apply(i % 2 == 0 ? b : a);

            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < iterations; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                table.Apply(i % 2 == 0 ? b : a);
            }
            var milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds / iterations;
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"Tree {tree}, {count} processes, {iterations} frames, mean {milliseconds:F3} ms/frame");
            Assert.Equal(count, table.VisibleRows.Count);
            Assert.Same(first, table.VisibleRows[0]);
            Assert.InRange(rows.GetRealizedContainers().Count(), 2, 60);
            Assert.InRange(milliseconds, 0, 20);
        }
        finally
        {
            window.Close();
        }
    }

    private static T RowControl<T>(ListBox rows, int index, string name) where T : Control =>
        Assert.IsType<ListBoxItem>(rows.ContainerFromIndex(index))
            .GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static double ProgramX(ListBox rows, MainWindow window, int index) =>
        RowControl<TextBlock>(rows, index, "ProgramCell").TranslatePoint(default, window)!.Value.X;
}
