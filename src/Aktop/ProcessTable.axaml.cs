using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Aktop.Actors;
using Aktop.Readers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Aktop;

internal enum ProcessColumn { Name, Pid, Owner, Cpu, Memory, Io, Threads }

internal sealed partial class ProcessTable : UserControl
{
    private readonly ObservableCollection<ProcessSlot> _slots = [];
    private readonly List<ProcessUsage> _sorted = [];
    private readonly HashSet<ProcessKey> _collapsed = [];
    private readonly Comparison<ProcessUsage> _compare;
    private readonly Func<ProcessUsage, bool> _matches;
    private readonly (ProcessColumn Column, Button Header, string Label)[] _headers;
    private ImmutableSortedDictionary<int, ProcessUsage>? _processes;
    private ImmutableDictionary<int, ImmutableArray<double?>> _history = ImmutableDictionary<int, ImmutableArray<double?>>.Empty;
    private ImmutableArray<ProcessTreeRow> _treeRows = [];
    private ProcessSort _sort = new(ProcessColumn.Cpu, Descending: true);
    private ProcessProfile _profile;
    private string _query = "";
    private int _matchCount;
    private int _unavailable;

    public ProcessTable()
    {
        InitializeComponent();
        _compare = (a, b) => _sort.Compare(a, b);
        _matches = Matches;
        _headers =
        [
            (ProcessColumn.Name, NameHeader, "Program"), (ProcessColumn.Pid, PidHeader, "PID"),
            (ProcessColumn.Owner, OwnerHeader, "Owner"), (ProcessColumn.Cpu, CpuHeader, "CPU"),
            (ProcessColumn.Memory, MemoryHeader, "Memory"),
            (ProcessColumn.Io, IoHeader, OperatingSystem.IsWindows() ? "I/O" : "Disk I/O"),
            (ProcessColumn.Threads, ThreadsHeader, "Threads")
        ];
        Rows.ItemsSource = _slots;
        Rows.SelectionChanged += (_, _) => UpdateCount();
        Rows.AddHandler(KeyDownEvent, OnRowsKeyDown, RoutingStrategies.Tunnel);
        Filter.AddHandler(KeyDownEvent, OnFilterKeyDown, RoutingStrategies.Tunnel);
        UpdateHeaders();
    }

    internal bool ShowUnavailableNotice { get; set; }
    internal IReadOnlyList<ProcessSlot> VisibleRows => _slots;

    public void SetWidth(double width)
    {
        // The table shares its row with memory, network and disks, so the command line only gets
        // its own column on very wide windows; below that it is the Program cell's tooltip.
        var profile = new ProcessProfile(width >= 900, width >= 1020, width >= 1700,
            width >= 1700 ? 224 : width >= 1020 ? 124 : width < 560 ? 106 : 136);
        if (profile == _profile)
            return;

        _profile = profile;
        Headers.Profile = profile;
        foreach (var slot in _slots)
            slot.SetProfile(profile);
    }

    // Set once by the window, before the first frame. Process CPU is shown as a share of all these cores.
    public int LogicalCores { get; set; } = 1;

    public void Apply(DashboardFrame frame)
    {
        if (ShowUnavailableNotice && _unavailable != frame.UnavailableProcesses)
        {
            _unavailable = frame.UnavailableProcesses;
            NoticeRow.IsVisible = Notice.IsVisible = _unavailable > 0;
            Notice.Text = _unavailable == 1
                ? "1 process belongs to another user. macOS hides its use without admin rights."
                : $"{_unavailable:N0} processes belong to other users. macOS hides their use without admin rights.";
        }

        if (ReferenceEquals(_processes, frame.Processes) && ReferenceEquals(_history, frame.ProcessHistory))
            return;
        var sortNeeded = !ReferenceEquals(_processes, frame.Processes);
        _processes = frame.Processes;
        _history = frame.ProcessHistory;
        Refresh(sortNeeded);
    }

    private void OnSort(object? sender, RoutedEventArgs e)
    {
        foreach (var (column, header, _) in _headers)
        {
            if (sender != header)
                continue;

            SetSort(column == _sort.Column
                ? _sort with { Descending = !_sort.Descending }
                : new ProcessSort(column, DefaultsToDescending(column)));
            break;
        }
    }

    private void OnReverse(object? sender, RoutedEventArgs e) => SetSort(_sort with { Descending = !_sort.Descending });

    private void SetSort(ProcessSort sort)
    {
        _sort = sort;
        UpdateHeaders();
        Refresh(sortNeeded: true);
    }

    private static bool DefaultsToDescending(ProcessColumn column) =>
        column is not (ProcessColumn.Name or ProcessColumn.Owner);

    private void UpdateHeaders()
    {
        foreach (var (column, header, label) in _headers)
            header.Content = _sort.Column == column ? label + (_sort.Descending ? " ↓" : " ↑") : label;
        ReverseToggle.IsChecked = _sort.Descending != DefaultsToDescending(_sort.Column);
    }

    private void OnTreeChanged(object? sender, RoutedEventArgs e) => Refresh(sortNeeded: true);

    private void OnFilterChanged(object? sender, TextChangedEventArgs e)
    {
        var query = Filter.Text?.Trim() ?? "";
        if (query == _query)
            return;

        _query = query;
        Refresh(sortNeeded: true);
        var scroll = Rows.FindDescendantOfType<ScrollViewer>();
        scroll?.ScrollToHome();
    }

    private void OnFullAccess(object? sender, RoutedEventArgs e) => OpenFullAccessGuide(this);

    // Opens docs/full-access.md, which explains how to give aktop the rights to read everything.
    internal static void OpenFullAccessGuide(Visual from) =>
        _ = TopLevel.GetTopLevel(from)?.Launcher.LaunchUriAsync(new Uri(PlatformInfo.FullAccessUrl));

    private void OnClearFilter(object? sender, RoutedEventArgs e)
    {
        Filter.Clear();
        Filter.Focus();
    }

    private void OnFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        Filter.Clear();
        e.Handled = true;
    }

    private void OnRowsKeyDown(object? sender, KeyEventArgs e)
    {
        if (_slots.Count == 0)
            return;

        var current = Rows.SelectedIndex;
        if (TreeToggle.IsChecked == true && current >= 0 && e.Key is Key.Left or Key.Right)
        {
            SetCollapsed(current, e.Key == Key.Left);
            e.Handled = true;
            return;
        }

        var target = e.Key switch
        {
            Key.Up => current - 1,
            Key.Down => current + 1,
            Key.PageUp => current - PageSize(),
            Key.PageDown => Math.Max(current, 0) + PageSize(),
            Key.Home => 0,
            Key.End => _slots.Count - 1,
            _ => (int?)null
        };
        if (target is not { } index)
            return;

        e.Handled = true;
        Rows.SelectedIndex = Math.Clamp(index, 0, _slots.Count - 1);
        Rows.Focus();
        Rows.ScrollIntoView(Rows.SelectedIndex);
    }

    private void OnDisclosure(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.FindAncestorOfType<ProcessCells>()?.DataContext is ProcessSlot slot)
        {
            SetCollapsed(_slots.IndexOf(slot), !slot.Branch.IsCollapsed);
            Rows.Focus();
        }
    }

    private void SetCollapsed(int index, bool collapsed)
    {
        // Search keeps the paths to matches open.
        if (_query.Length != 0 || index < 0 || index >= _treeRows.Length)
            return;
        var row = _treeRows[index];
        if (!row.HasChildren || row.IsCollapsed == collapsed)
            return;

        if (collapsed)
            _collapsed.Add(row.Key);
        else
            _collapsed.Remove(row.Key);

        var selected = Rows.SelectedIndex;
        var hidesSelection = false;
        if (collapsed)
        {
            for (var i = index + 1; i <= selected && _treeRows[i].Depth > row.Depth; i++)
                hidesSelection = i == selected;
        }
        Refresh(sortNeeded: true, hidesSelection ? row.Key : null);
        if (hidesSelection)
            Rows.ScrollIntoView(Rows.SelectedIndex);
    }

    private int PageSize()
    {
        var viewport = Rows.FindDescendantOfType<ScrollViewer>()?.Viewport.Height ?? Rows.Bounds.Height;
        var rowHeight = Rows.GetRealizedContainers().FirstOrDefault()?.Bounds.Height;
        return Math.Max(1, (int)(viewport / (rowHeight is > 0 ? rowHeight.Value : 30)));
    }

    private void UpdateCount()
    {
        if (_processes is null)
            return;

        ProcessCount.Text = Rows.SelectedIndex >= 0
            ? $"{Rows.SelectedIndex + 1:N0} of {_slots.Count:N0}"
            : _query.Length == 0 ? $"{_processes.Count:N0}" : $"{_matchCount:N0} matching of {_processes.Count:N0}";
    }

    private void Refresh(bool sortNeeded, ProcessKey? selection = null)
    {
        if (_processes is null)
            return;

        var tree = TreeToggle.IsChecked == true;
        if (sortNeeded)
        {
            _sorted.Clear();
            if (tree)
            {
                if (_collapsed.Count > 0)
                    _collapsed.RemoveWhere(KeyIsGone);
                _treeRows = ProcessTree.Build(_processes, _sort, _query.Length == 0 ? null : _matches, _collapsed);
                _matchCount = _query.Length == 0 ? _processes.Count : _treeRows.Count(row => !row.ShownForContext);
            }
            else
            {
                _treeRows = [];
                foreach (var process in _processes.Values)
                {
                    if (_query.Length == 0 || Matches(process))
                        _sorted.Add(process);
                }
                _sorted.Sort(_compare);
                _matchCount = _sorted.Count;
            }
        }

        var count = tree ? _treeRows.Length : _sorted.Count;
        var peak = 1d;
        var peakRows = Math.Min(60, count);
        for (var i = 0; i < peakRows; i++)
        {
            if (tree && _treeRows[i].IsCollapsed)
                continue;
            var pid = tree ? _treeRows[i].Process.Pid : _sorted[i].Pid;
            foreach (var point in _history.GetValueOrDefault(pid).AsSpan())
                peak = Math.Max(peak, point ?? 0);
        }

        // Keep a stable collection of row slots. Avalonia only binds the realized containers and
        // changing a slot preserves the scroll offset even as the processes exchange ranks.
        var selected = selection ?? (Rows.SelectedItem as ProcessSlot)?.Identity;
        var selectedIndex = -1;
        for (var i = 0; i < count; i++)
        {
            var process = tree ? _treeRows[i].Process : _sorted[i];
            if (selected == new ProcessKey(process.Pid, process.StartTime))
                selectedIndex = i;
            if (i == _slots.Count)
                _slots.Add(new ProcessSlot(_profile, LogicalCores));
            var slot = _slots[i];
            var history = _history.GetValueOrDefault(process.Pid);
            if (tree)
                slot.Set(_treeRows[i], history, peak, canToggle: _query.Length == 0);
            else
                slot.Set(process, history, peak);
        }
        while (_slots.Count > count)
            _slots.RemoveAt(_slots.Count - 1);

        Rows.SelectedIndex = selectedIndex;
        UpdateCount();
        Empty.IsVisible = _slots.Count == 0 && _query.Length > 0;
    }

    private bool KeyIsGone(ProcessKey key) =>
        !_processes!.TryGetValue(key.Pid, out var process) || process.StartTime != key.StartTime;

    private bool Matches(ProcessUsage process) =>
        Matches(process.Name) || Matches(process.Owner) || Matches(process.Pid.ToString()) || Matches(process.CommandLine);

    private bool Matches(string? value) => value?.Contains(_query, StringComparison.OrdinalIgnoreCase) == true;
}

internal sealed class ProcessSlot(ProcessProfile profile, int logicalCores) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs AllProperties = new(null);
    private static readonly PropertyChangedEventArgs ProfileProperty = new(nameof(Profile));
    private static readonly PropertyChangedEventArgs SparkProperty = new(nameof(Spark));

    private ProcessUsage? _process;
    private ImmutableArray<double?> _history;
    private ProcessTotals? _totals;
    private ProcessBranch? _branch;
    private double _peak;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ProcessProfile Profile { get; private set; } = profile;
    public string Name => _process?.Name ?? "n/a";
    public string Owner => _process?.Owner ?? "n/a";
    public int Pid => _process?.Pid ?? 0;
    public string? CommandLine => _process?.CommandLine;
    public ProcessKey? Identity => _process is { } process
        ? new ProcessKey(process.Pid, process.StartTime)
        : null;
    public ProcessBranch Branch => _branch ??= new();
    public string? ProgramTip
    {
        get
        {
            var tip = _branch is { HiddenChildren: > 0 } branch
                ? $"Values include {branch.HiddenChildren:N0} child {(branch.HiddenChildren == 1 ? "process" : "processes")}.\n{CommandLine}".TrimEnd()
                : CommandLine;
            if (_branch?.State.LauncherName is not { } launcher)
                return tip;

            var startedBy = $"Started by {launcher} (PID {_process?.ParentPid})";
            return string.IsNullOrEmpty(tip) ? startedBy : $"{tip}\n{startedBy}";
        }
    }
    public string Cpu => Display.Percent(Display.MachinePercent(CorePercent, logicalCores), "F1");
    public string CpuTip => $"{Display.MillicoreText(Display.Millicores(CorePercent))} (1000m is one core fully busy)";
    private double? CorePercent => _totals?.CpuPercent ?? _process?.CpuPercent;
    public double Opacity { get; private set; } = 1;
    public string Memory => Display.Bytes(_totals?.MemoryBytes ?? _process?.MemoryBytes);
    public string Io => Display.Rate(_totals is { } totals
        ? Display.Io(totals.ReadPerSecond, totals.WrittenPerSecond)
        : Display.Io(_process?.ReadPerSecond, _process?.WrittenPerSecond));
    public string Threads => Display.Count(_process?.ThreadCount);
    public SparkSeries? Spark => _history.IsDefaultOrEmpty || _process?.CpuPercent is null ? null : new(_history, _peak);

    public void Set(ProcessUsage process, ImmutableArray<double?> history, double peak)
    {
        var wasInTree = _branch?.IsInTree == true;
        var cellsChanged = _process != process || wasInTree;
        if (!cellsChanged && _history == history && _peak == peak)
            return;

        if (cellsChanged)
            Opacity = RowOpacity(process.CpuPercent, process.ReadPerSecond, process.WrittenPerSecond);
        if (wasInTree)
        {
            Branch.Set(default);
            _totals = null;
        }
        Update(process, history, peak, cellsChanged);
    }

    public void Set(ProcessTreeRow row, ImmutableArray<double?> history, double peak, bool canToggle)
    {
        var branch = new ProcessBranchState(row.Depth, row.HasChildren, canToggle,
            row.IsCollapsed ? row.DescendantCount : 0, row.LauncherName);
        var totals = row.IsCollapsed ? row.Totals : (ProcessTotals?)null;
        if (row.IsCollapsed)
            history = default;
        var process = row.Process;
        var opacity = row.ShownForContext ? .45 : RowOpacity(totals?.CpuPercent ?? process.CpuPercent,
            totals?.ReadPerSecond ?? process.ReadPerSecond, totals?.WrittenPerSecond ?? process.WrittenPerSecond);
        var cellsChanged = _process != process || Branch.State != branch || _totals != totals || Opacity != opacity;
        if (!cellsChanged && _history == history && _peak == peak)
            return;

        Branch.Set(branch);
        _totals = totals;
        Opacity = opacity;
        Update(process, history, peak, cellsChanged);
    }

    private void Update(ProcessUsage process, ImmutableArray<double?> history, double peak, bool cellsChanged)
    {
        _process = process;
        _history = history;
        _peak = peak;
        PropertyChanged?.Invoke(this, cellsChanged ? AllProperties : SparkProperty);
    }

    private static double RowOpacity(double? cpuPercent, double? read, double? written) =>
        Display.Millicores(cpuPercent) is { } cpu && Math.Round(cpu) == 0 && read == 0 && written == 0 ? .45 : 1;

    public void SetProfile(ProcessProfile profile)
    {
        Profile = profile;
        PropertyChanged?.Invoke(this, ProfileProperty);
    }
}

internal readonly record struct ProcessBranchState(
    int? Depth, bool HasChildren, bool CanToggle, int HiddenChildren, string? LauncherName);

internal sealed class ProcessBranch : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs AllProperties = new(null);
    private static readonly Geometry ExpandedArrow = Geometry.Parse("M0,0 L8,0 4,5 Z");
    private static readonly Geometry CollapsedArrow = Geometry.Parse("M0,0 L5,4 0,8 Z");

    public event PropertyChangedEventHandler? PropertyChanged;
    public ProcessBranchState State { get; private set; }
    public bool IsInTree => State.Depth.HasValue;
    public Thickness Indent => new(Math.Min(State.Depth ?? 0, 3) * 14, 0, 0, 0);
    public bool HasChildren => State.HasChildren;
    public bool CanToggle => State.CanToggle;
    public int HiddenChildren => State.HiddenChildren;
    public bool IsCollapsed => HiddenChildren > 0;
    // Draw the arrow directly so it never needs a system font just for this glyph.
    public Geometry Disclosure => IsCollapsed ? CollapsedArrow : ExpandedArrow;
    public string DisclosureLabel => IsCollapsed ? "Expand child processes" : "Collapse child processes";
    public string? CollapsedCount => IsCollapsed ? $"+{HiddenChildren:N0}" : null;

    public void Set(ProcessBranchState state)
    {
        if (State == state)
            return;
        State = state;
        PropertyChanged?.Invoke(this, AllProperties);
    }
}

internal readonly record struct ProcessProfile(bool Pid, bool Full, bool Command, double CpuWidth);

internal sealed class ProcessCells : Grid
{
    public static readonly StyledProperty<ProcessProfile> ProfileProperty =
        AvaloniaProperty.Register<ProcessCells, ProcessProfile>(nameof(Profile));

    public ProcessCells()
    {
        ColumnDefinitions = new ColumnDefinitions("2*,0,0,0,74,84,0,0");
        Children.CollectionChanged += (_, _) => UpdateColumns();
    }

    public ProcessProfile Profile
    {
        get => GetValue(ProfileProperty);
        set => SetValue(ProfileProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ProfileProperty)
            UpdateColumns();
    }

    private void UpdateColumns()
    {
        ColumnDefinitions[1].Width = new GridLength(Profile.Pid ? 56 : 0);
        ColumnDefinitions[2].Width = new GridLength(Profile.Full ? 72 : 0);
        ColumnDefinitions[3].Width = new GridLength(Profile.CpuWidth);
        ColumnDefinitions[4].Width = new GridLength(Profile.Full ? 68 : 74);
        ColumnDefinitions[5].Width = new GridLength(Profile.Full ? 80 : 84);
        ColumnDefinitions[6].Width = new GridLength(Profile.Full ? 54 : 0);
        ColumnDefinitions[7].Width = Profile.Command ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        foreach (var child in Children)
            child.IsVisible = GetColumn(child) switch { 1 => Profile.Pid, 2 or 6 => Profile.Full, 7 => Profile.Command, _ => true };
    }
}
