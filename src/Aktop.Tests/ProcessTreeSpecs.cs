using System.Collections.Immutable;
using System.Diagnostics;
using Aktop.Actors;
using Xunit;

namespace Aktop.Tests;

public sealed class ProcessTreeSpecs(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch;
    private static readonly ProcessSort ByPid = new(ProcessColumn.Pid, Descending: false);

    [Theory]
    [InlineData(nameof(ProcessColumn.Name))]
    [InlineData(nameof(ProcessColumn.Pid))]
    [InlineData(nameof(ProcessColumn.Owner))]
    [InlineData(nameof(ProcessColumn.Cpu))]
    [InlineData(nameof(ProcessColumn.Memory))]
    [InlineData(nameof(ProcessColumn.Io))]
    [InlineData(nameof(ProcessColumn.Threads))]
    public void Both_sort_directions_keep_subtrees_together_and_use_the_table_order(string columnName)
    {
        var column = Enum.Parse<ProcessColumn>(columnName);
        var processes = Frame(
            Process(10),
            Process(11, 10) with { Name = "Z", Owner = "Z", CpuPercent = 7, MemoryBytes = 7, ReadPerSecond = 1, WrittenPerSecond = 7, ThreadCount = 7 },
            Process(12, 10) with { Name = "apple", Owner = "apple", CpuPercent = 2, MemoryBytes = 2, WrittenPerSecond = 3, ThreadCount = 2 },
            Process(13, 10) with { Name = "APPLE", Owner = "APPLE", CpuPercent = 2, MemoryBytes = 2, ReadPerSecond = 3, ThreadCount = 2 },
            Process(14, 10),
            Process(16, 12));

        var asc = ProcessTree.Build(processes, new(column, false), null, ImmutableHashSet<ProcessKey>.Empty);
        var desc = ProcessTree.Build(processes, new(column, true), null, ImmutableHashSet<ProcessKey>.Empty);

        int[] ascending = column == ProcessColumn.Pid ? [10, 11, 12, 16, 13, 14] : [10, 12, 16, 13, 11, 14];
        int[] descending = column == ProcessColumn.Pid ? [10, 14, 13, 12, 16, 11] : [10, 11, 12, 16, 13, 14];
        Assert.Equal(ascending, Pids(asc));
        Assert.Equal(descending, Pids(desc));
        Assert.Equal(2, Assert.Single(asc, row => row.Process.Pid == 16).Depth);
    }

    [Fact]
    public void Launcher_chain_promotes_apps_and_totals_only_include_remaining_descendants()
    {
        var rows = Build(GnomeFrame());

        Assert.Equal(new (int Pid, int Depth, string? LauncherName)[]
        {
            (1, 0, null), (100, 0, "systemd"), (2140, 0, "systemd"),
            (3000, 0, "gnome-shell"), (3001, 1, null)
        }, rows.Select(row => (row.Process.Pid, row.Depth, row.LauncherName)));
        Assert.All(rows[..3], row =>
        {
            Assert.False(row.HasChildren);
            Assert.Equal(0, row.DescendantCount);
            Assert.Equal(new ProcessTotals(1, null, null, null), row.Totals);
        });
        Assert.Equal(1, rows[3].DescendantCount);
        Assert.Equal(new ProcessTotals(30, 300, 5, 3), rows[3].Totals);
        Assert.Equal(2140, rows[3].Process.ParentPid);
    }

    [Theory]
    [InlineData("init")]
    [InlineData("GNOME-SHELL")]
    [InlineData("plasmashell")]
    [InlineData("xfce4-panel")]
    [InlineData("cinnamon")]
    [InlineData("launchd")]
    [InlineData("explorer.exe")]
    [InlineData("SERVICES.EXE")]
    public void Children_of_launchers_become_roots_regardless_of_name_casing(string launcher)
    {
        var rows = Build(Frame(Process(10) with { Name = launcher }, Process(11, 10)));

        Assert.Equal(new[] { 0, 0 }, rows.Select(row => row.Depth));
        Assert.Equal(launcher, rows[1].LauncherName);
    }

    [Theory]
    [InlineData("kthreadd")]
    [InlineData("terminal")]
    public void Children_of_other_processes_stay_nested(string parent)
    {
        var rows = Build(Frame(Process(10) with { Name = parent }, Process(11, 10)));

        Assert.Equal(new[] { 0, 1 }, rows.Select(row => row.Depth));
        Assert.Null(rows[1].LauncherName);
    }

    [Fact]
    public void Search_finds_a_promoted_app_and_opens_its_path_to_matching_workers()
    {
        var processes = GnomeFrame();
        var collapsed = ImmutableHashSet.Create(new ProcessKey(3000, Start));
        var browser = ProcessTree.Build(processes, ByPid, process => process.Name == "brave", collapsed);
        Assert.Equal(3000, Assert.Single(browser).Process.Pid);

        var renderer = ProcessTree.Build(processes, ByPid, process => process.Name == "renderer", collapsed);
        Assert.Equal(new[] { (3000, 0, true), (3001, 1, false) },
            renderer.Select(row => (row.Process.Pid, row.Depth, row.ShownForContext)));
        Assert.False(renderer[0].IsCollapsed);
        Assert.Equal("gnome-shell", renderer[0].LauncherName);
    }

    [Fact]
    public void Missing_zero_self_and_reused_parents_make_roots()
    {
        var rows = Build(Frame(
            Process(0), Process(1, 0), Process(2, 99), Process(3, 3),
            Process(4, 5), Process(5) with { StartTime = Start.AddSeconds(1) },
            Process(6, 3), Process(7, 5) with { StartTime = null }));

        Assert.Equal(new[] { (0, 0), (1, 0), (2, 0), (3, 0), (6, 1), (4, 0), (5, 0), (7, 1) },
            rows.Select(row => (row.Process.Pid, row.Depth)));
    }

    [Fact]
    public void A_newer_launcher_with_a_reused_pid_is_not_the_real_parent()
    {
        var rows = Build(Frame(Process(10) with { Name = "systemd", StartTime = Start.AddSeconds(1) }, Process(11, 10)));

        Assert.Equal(0, rows[1].Depth);
        Assert.Null(rows[1].LauncherName);
    }

    [Fact]
    public void Cycles_have_one_root_each_regardless_of_sort_direction()
    {
        var processes = Frame(Process(1, 2), Process(2, 3), Process(3, 1), Process(4, 2), Process(5, 6), Process(6, 5));

        Assert.Equal(new[] { (3, 0), (2, 1), (1, 2), (4, 2), (6, 0), (5, 1) },
            Build(processes).Select(row => (row.Process.Pid, row.Depth)));
        var reversed = ProcessTree.Build(processes, ByPid with { Descending = true }, null, ImmutableHashSet<ProcessKey>.Empty);
        Assert.Equal(new[] { 6, 5, 3, 2, 4, 1 }, Pids(reversed));
    }

    [Fact]
    public void Filtering_shows_matching_paths_and_temporarily_opens_collapsed_ancestors()
    {
        var processes = Frame(
            Process(1), Process(2, 1), Process(3, 1), Process(4, 2), Process(5, 4) with { CpuPercent = 5 }, Process(6));
        var collapsed = ImmutableHashSet.Create(new ProcessKey(1, Start), new ProcessKey(2, Start));

        var filtered = ProcessTree.Build(processes, ByPid, process => process.Pid is 1 or 4, collapsed);

        Assert.Equal(new[] { (1, 0, false), (2, 1, true), (4, 2, false) },
            filtered.Select(row => (row.Process.Pid, row.Depth, row.ShownForContext)));
        Assert.All(filtered, row => Assert.False(row.IsCollapsed));
        Assert.True(filtered[2].HasChildren);
        Assert.Equal(5, filtered[0].Totals.CpuPercent);
        Assert.Empty(ProcessTree.Build(processes, ByPid, _ => false, collapsed));
        Assert.Equal(new[] { 1, 6 }, Pids(ProcessTree.Build(processes, ByPid, null, collapsed)));
    }

    [Fact]
    public void Collapse_totals_include_all_descendants_and_the_key_survives_sort_but_expires_on_reuse()
    {
        var processes = Frame(
            Process(1) with { CpuPercent = 10, MemoryBytes = 100, ReadPerSecond = 2 },
            Process(2, 1) with { MemoryBytes = 200, WrittenPerSecond = 3 },
            Process(3, 2) with { CpuPercent = 20, ReadPerSecond = 5, WrittenPerSecond = 1 },
            Process(4, 1) with { CpuPercent = 0 },
            Process(5) with { CpuPercent = 50 });
        var expanded = Build(processes);
        var collapsed = ImmutableHashSet.Create(expanded[0].Key);

        var byPid = ProcessTree.Build(processes, ByPid, null, collapsed);
        var byCpu = ProcessTree.Build(processes, new(ProcessColumn.Cpu, true), null, collapsed);
        Assert.Equal(new[] { 1, 5 }, Pids(byPid));
        Assert.Equal(new[] { 5, 1 }, Pids(byCpu));
        Assert.True(byPid[0].HasChildren);
        Assert.True(byPid[0].IsCollapsed);
        Assert.Equal(3, byPid[0].DescendantCount);
        Assert.Equal(byPid[0], byCpu[1]);
        Assert.Equal(new ProcessTotals(30, 300, 7, 4), byPid[0].Totals);
        Assert.Equal(expanded[0].Totals, byPid[0].Totals);
        Assert.Equal(new ProcessTotals(50, null, null, null), byPid[1].Totals);

        var replacement = Start.AddSeconds(1);
        var reused = Frame(Process(1) with { StartTime = replacement }, Process(2, 1) with { StartTime = replacement });
        var newRows = ProcessTree.Build(reused, ByPid, null, collapsed);
        Assert.Equal(new[] { 1, 2 }, Pids(newRows));
        Assert.False(newRows[0].IsCollapsed);
        Assert.Equal(1, newRows[1].Depth);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Builds_a_thousand_processes_within_a_generous_time_bound(bool deep)
    {
        const int count = 1_000;
        const int iterations = 100;
        var processes = Frame(Enumerable.Range(1, count).Select(pid =>
            Process(pid, deep ? pid - 1 : pid / 4) with { CpuPercent = pid % 7 }).ToArray());
        var sort = new ProcessSort(ProcessColumn.Cpu, true);
        var collapsed = ImmutableHashSet<ProcessKey>.Empty;

        for (var i = 0; i < iterations; i++)
            ProcessTree.Build(processes, sort, null, collapsed);

        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < iterations; i++)
            ProcessTree.Build(processes, sort, null, collapsed);
        var milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds / iterations;

        var rows = ProcessTree.Build(processes, sort, null, collapsed);
        Assert.Equal(count, rows.Length);
        if (deep)
            Assert.Equal(count - 1, rows[^1].Depth);
        output.WriteLine($"{(deep ? "Chain" : "Branching tree")}, {count} processes, mean {milliseconds:F3} ms/build");
        Assert.InRange(milliseconds, 0, 5);
    }

    private static ImmutableArray<ProcessTreeRow> Build(ImmutableSortedDictionary<int, ProcessUsage> frame) =>
        ProcessTree.Build(frame, ByPid, null, ImmutableHashSet<ProcessKey>.Empty);

    private static ImmutableSortedDictionary<int, ProcessUsage> Frame(params ProcessUsage[] processes) =>
        processes.ToImmutableSortedDictionary(process => process.Pid, process => process);

    private static ImmutableSortedDictionary<int, ProcessUsage> GnomeFrame() => Frame(
        Process(1) with { Name = "systemd", CpuPercent = 1 },
        Process(100, 1) with { Name = "systemd", CommandLine = "systemd --user", CpuPercent = 1 },
        Process(2140, 100) with { Name = "gnome-shell", CpuPercent = 1 },
        Process(3000, 2140) with { Name = "brave", CpuPercent = 10, MemoryBytes = 100, ReadPerSecond = 5 },
        Process(3001, 3000) with { Name = "renderer", CpuPercent = 20, MemoryBytes = 200, WrittenPerSecond = 3 });

    private static IEnumerable<int> Pids(ImmutableArray<ProcessTreeRow> rows) =>
        rows.Select(row => row.Process.Pid);

    private static ProcessUsage Process(int pid, int? parent = null) =>
        new(pid, Start, null, null, null, null, null, null, null, ParentPid: parent);
}
