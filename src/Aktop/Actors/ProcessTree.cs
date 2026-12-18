using System.Collections.Immutable;
using System.Numerics;

namespace Aktop.Actors;

internal readonly record struct ProcessKey(int Pid, DateTimeOffset? StartTime);

internal readonly record struct ProcessTotals(
    double? CpuPercent, ulong? MemoryBytes, double? ReadPerSecond, double? WrittenPerSecond)
{
    public static ProcessTotals operator +(ProcessTotals a, ProcessTotals b) => new(
        Sum(a.CpuPercent, b.CpuPercent), Sum(a.MemoryBytes, b.MemoryBytes),
        Sum(a.ReadPerSecond, b.ReadPerSecond), Sum(a.WrittenPerSecond, b.WrittenPerSecond));

    private static T? Sum<T>(T? a, T? b) where T : struct, INumber<T> =>
        a is { } left && b is { } right ? left + right : a ?? b;
}

internal readonly record struct ProcessTreeRow(
    ProcessUsage Process, int Depth, bool HasChildren, bool IsCollapsed, bool ShownForContext,
    ProcessTotals Totals, int DescendantCount, string? LauncherName)
{
    public ProcessKey Key => new(Process.Pid, Process.StartTime);
}

internal static class ProcessTree
{
    private static readonly HashSet<string> LauncherNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "systemd",     // Starts system services and runs per-user service managers.
        "init",        // Starts system services on Linux systems using init.
        "gnome-shell", // Launches apps from the GNOME dock and app grid.
        "plasmashell", // Launches apps from the KDE Plasma menu and taskbar.
        "xfce4-panel", // Runs Xfce's app menu and panel launchers.
        "cinnamon",    // Launches apps from the Cinnamon menu and panel.
        "launchd",     // Starts macOS system and user jobs.
        "explorer.exe", // Launches apps from the Windows Start menu and taskbar.
        "services.exe" // Starts Windows services.
    };

    // Pass a null filter for the normal view. Search temporarily opens the paths to matches.
    public static ImmutableArray<ProcessTreeRow> Build(
        ImmutableSortedDictionary<int, ProcessUsage> processes, ProcessSort sort,
        Func<ProcessUsage, bool>? filter, IReadOnlySet<ProcessKey> collapsed)
    {
        var nodes = new List<Node>(processes.Count);
        var byPid = new Dictionary<int, Node>(processes.Count);
        foreach (var process in processes.Values)
        {
            var node = new Node(process, filter?.Invoke(process) ?? true);
            nodes.Add(node);
            byPid.Add(process.Pid, node);
        }

        foreach (var node in nodes)
        {
            var process = node.Process;
            if (process.ParentPid is not { } pid || pid == 0 || pid == process.Pid ||
                !byPid.TryGetValue(pid, out var parent))
                continue;

            // An unknown start time leaves the OS parent link intact.
            if (parent.Process.StartTime > process.StartTime)
                continue;

            if (parent.Process.Name is { } name && LauncherNames.Contains(name))
                node.LauncherName = name;
            else
                node.Parent = parent;
        }
        BreakCycles(nodes);

        var roots = new List<Node>();
        foreach (var node in nodes)
        {
            if (node.Parent is { } parent)
                (parent.Children ??= []).Add(node);
            else
                roots.Add(node);
        }

        nodes.Clear();
        var pending = new Stack<Node>();
        Comparison<Node> compare = (a, b) => sort.Compare(a.Process, b.Process);
        PushSiblings(roots, pending, compare);
        while (pending.TryPop(out var node))
        {
            node.Depth = node.Parent is { } parent ? parent.Depth + 1 : 0;
            nodes.Add(node);
            if (node.Children is { } children)
                PushSiblings(children, pending, compare);
        }

        // Reverse display order visits descendants before their parent, even behind a collapse.
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var node = nodes[i];
            if (node.Parent is not { } parent)
                continue;
            parent.Totals += node.Totals;
            parent.DescendantCount += 1 + node.DescendantCount;
            parent.HasVisibleChildren |= node.Matches || node.HasVisibleChildren;
        }

        var rows = ImmutableArray.CreateBuilder<ProcessTreeRow>(nodes.Count);
        var collapsedDepth = int.MaxValue;
        foreach (var node in nodes)
        {
            if (node.Depth > collapsedDepth || !(node.Matches || node.HasVisibleChildren))
                continue;

            var process = node.Process;
            var hasChildren = node.Children is not null;
            var isCollapsed = filter is null && hasChildren &&
                collapsed.Contains(new ProcessKey(process.Pid, process.StartTime));
            rows.Add(new ProcessTreeRow(process, node.Depth, hasChildren, isCollapsed,
                !node.Matches, node.Totals, node.DescendantCount, node.LauncherName));
            collapsedDepth = isCollapsed ? node.Depth : int.MaxValue;
        }
        return rows.DrainToImmutable();
    }

    private static void BreakCycles(List<Node> nodes)
    {
        // Walks start in frame order. Only an edge back into the current walk closes a cycle.
        foreach (var start in nodes)
        {
            for (var node = start; node.Walk is null;)
            {
                node.Walk = start;
                if (node.Parent is not { } parent)
                    break;
                if (parent.Walk == start)
                {
                    node.Parent = null;
                    break;
                }
                node = parent;
            }
        }
    }

    private static void PushSiblings(List<Node> siblings, Stack<Node> pending, Comparison<Node> compare)
    {
        if (siblings.Count > 1)
            siblings.Sort(compare);
        for (var i = siblings.Count - 1; i >= 0; i--)
            pending.Push(siblings[i]);
    }

    private sealed class Node(ProcessUsage process, bool matches)
    {
        public ProcessUsage Process { get; } = process;
        public bool Matches { get; } = matches;
        public Node? Parent { get; set; }
        public string? LauncherName { get; set; }
        public List<Node>? Children { get; set; }
        public Node? Walk { get; set; }
        public int Depth { get; set; }
        public int DescendantCount { get; set; }
        public bool HasVisibleChildren { get; set; }
        public ProcessTotals Totals { get; set; } = new(
            process.CpuPercent, process.MemoryBytes, process.ReadPerSecond, process.WrittenPerSecond);
    }
}

internal readonly record struct ProcessSort(ProcessColumn Column, bool Descending)
{
    public int Compare(ProcessUsage a, ProcessUsage b)
    {
        var result = Column switch
        {
            ProcessColumn.Name => CompareNames(a.Name, b.Name),
            ProcessColumn.Pid => Directed(a.Pid.CompareTo(b.Pid)),
            ProcessColumn.Owner => CompareNames(a.Owner, b.Owner),
            ProcessColumn.Cpu => CompareValues(a.CpuPercent, b.CpuPercent),
            ProcessColumn.Memory => CompareValues(a.MemoryBytes, b.MemoryBytes),
            ProcessColumn.Io => CompareValues(Display.Io(a), Display.Io(b)),
            ProcessColumn.Threads => CompareValues(a.ThreadCount, b.ThreadCount),
            _ => throw new ArgumentOutOfRangeException(nameof(Column))
        };
        return result == 0 ? a.Pid.CompareTo(b.Pid) : result;
    }

    private int CompareNames(string? a, string? b) =>
        a is null ? b is null ? 0 : 1 : b is null ? -1 : Directed(StringComparer.OrdinalIgnoreCase.Compare(a, b));

    private int CompareValues<T>(T? a, T? b) where T : struct, IComparable<T> =>
        a is null ? b is null ? 0 : 1 : b is null ? -1 : Directed(a.Value.CompareTo(b.Value));

    private int Directed(int compare) => Descending ? -Math.Sign(compare) : compare;
}
