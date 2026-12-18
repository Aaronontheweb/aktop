using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Aktop.Actors;
using Aktop.Readers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Aktop;

internal enum ProcessColumn { Name, Pid, Owner, Cpu, Memory, Io, Threads }

internal sealed partial class ProcessTable : UserControl
{
    private readonly ObservableCollection<ProcessSlot> _slots = [];
    private readonly List<ProcessUsage> _sorted = [];
    private readonly Comparison<ProcessUsage> _compare;
    private readonly (ProcessColumn Column, Button Header, string Label)[] _headers;
    private ImmutableSortedDictionary<int, ProcessUsage>? _processes;
    private ImmutableDictionary<int, ImmutableList<HistoryPoint>>? _history;
    private ProcessColumn _sort = ProcessColumn.Cpu;
    private bool _descending = true;
    private ProcessProfile _profile;
    private string _query = "";
    private int _unavailable;

    public ProcessTable()
    {
        InitializeComponent();
        _compare = Compare;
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

            _descending = _sort == column ? !_descending : column is not (ProcessColumn.Name or ProcessColumn.Owner);
            _sort = column;
            UpdateHeaders();
            Refresh(sortNeeded: true);
            break;
        }
    }

    private void UpdateHeaders()
    {
        foreach (var (column, header, label) in _headers)
            header.Content = _sort == column ? label + (_descending ? " ↓" : " ↑") : label;
    }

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
            : _query.Length == 0 ? $"{_processes.Count:N0}" : $"{_slots.Count:N0} matching of {_processes.Count:N0}";
    }

    private void Refresh(bool sortNeeded)
    {
        if (_processes is null)
            return;

        if (sortNeeded)
        {
            _sorted.Clear();
            foreach (var process in _processes.Values)
            {
                if (_query.Length == 0 || Matches(process.Name) || Matches(process.Owner) ||
                    Matches(process.Pid.ToString()) || Matches(process.CommandLine))
                    _sorted.Add(process);
            }
            _sorted.Sort(_compare);
        }

        var peak = 1d;
        var peakRows = Math.Min(60, _sorted.Count);
        for (var i = 0; i < peakRows; i++)
        {
            if (_history?.GetValueOrDefault(_sorted[i].Pid) is not { } series)
                continue;
            foreach (var point in series)
                peak = Math.Max(peak, point.Value ?? 0);
        }

        // Keep a stable collection of row slots. Avalonia only binds the realized containers and
        // changing a slot preserves the scroll offset even as the processes exchange ranks.
        var selected = (Rows.SelectedItem as ProcessSlot)?.Identity;
        var selectedIndex = -1;
        for (var i = 0; i < _sorted.Count; i++)
        {
            var process = _sorted[i];
            if (selected == (process.Pid, process.StartTime))
                selectedIndex = i;
            if (i == _slots.Count)
                _slots.Add(new ProcessSlot(_profile));
            _slots[i].Set(process, _history?.GetValueOrDefault(process.Pid), peak);
        }
        while (_slots.Count > _sorted.Count)
            _slots.RemoveAt(_slots.Count - 1);

        Rows.SelectedIndex = selectedIndex;
        UpdateCount();
        Empty.IsVisible = _slots.Count == 0 && _query.Length > 0;
    }

    private bool Matches(string? value) => value?.Contains(_query, StringComparison.OrdinalIgnoreCase) == true;

    private int Compare(ProcessUsage a, ProcessUsage b)
    {
        var result = _sort switch
        {
            ProcessColumn.Name => CompareNames(a.Name, b.Name),
            ProcessColumn.Pid => Directed(a.Pid.CompareTo(b.Pid)),
            ProcessColumn.Owner => CompareNames(a.Owner, b.Owner),
            ProcessColumn.Cpu => CompareValues(a.CpuPercent, b.CpuPercent),
            ProcessColumn.Memory => CompareValues(a.MemoryBytes, b.MemoryBytes),
            ProcessColumn.Io => CompareValues(Display.Io(a), Display.Io(b)),
            ProcessColumn.Threads => CompareValues(a.ThreadCount, b.ThreadCount),
            _ => throw new ArgumentOutOfRangeException(nameof(_sort))
        };
        return result == 0 ? a.Pid.CompareTo(b.Pid) : result;
    }

    private int CompareNames(string? a, string? b) =>
        a is null ? b is null ? 0 : 1 : b is null ? -1 : Directed(StringComparer.OrdinalIgnoreCase.Compare(a, b));

    private int CompareValues<T>(T? a, T? b) where T : struct, IComparable<T> =>
        a is null ? b is null ? 0 : 1 : b is null ? -1 : Directed(a.Value.CompareTo(b.Value));

    private int Directed(int compare) => _descending ? -Math.Sign(compare) : compare;
}

internal sealed class ProcessSlot(ProcessProfile profile) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs AllProperties = new(null);
    private static readonly PropertyChangedEventArgs ProfileProperty = new(nameof(Profile));

    private ProcessUsage? _process;
    private ImmutableList<HistoryPoint>? _history;
    private double _peak;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ProcessProfile Profile { get; private set; } = profile;
    public string Name => _process?.Name ?? "n/a";
    public string Owner => _process?.Owner ?? "n/a";
    public int Pid => _process?.Pid ?? 0;
    public string? CommandLine => _process?.CommandLine;
    public (int Pid, DateTimeOffset? StartTime)? Identity => _process is { } process
        ? (process.Pid, process.StartTime)
        : null;
    public string Cpu => Display.MillicoreText(Display.Millicores(_process?.CpuPercent));
    public double Opacity { get; private set; } = 1;
    public string Memory => Display.Bytes(_process?.MemoryBytes);
    public string Io => _process is { } process ? Display.Rate(Display.Io(process)) : "n/a";
    public string Threads => Display.Count(_process?.ThreadCount);
    public SparkSeries? Spark => _history is null || _process?.CpuPercent is null ? null : new(_history, _peak);

    public void Set(ProcessUsage process, ImmutableList<HistoryPoint>? history, double peak)
    {
        if (_process == process && ReferenceEquals(_history, history) && _peak == peak)
            return;

        if (_process != process)
        {
            Opacity = Display.Millicores(process.CpuPercent) is { } cpu && Math.Round(cpu) == 0 &&
                process.ReadPerSecond == 0 && process.WrittenPerSecond == 0 ? .45 : 1;
            _process = process;
        }
        _history = history;
        _peak = peak;
        PropertyChanged?.Invoke(this, AllProperties);
    }

    public void SetProfile(ProcessProfile profile)
    {
        Profile = profile;
        PropertyChanged?.Invoke(this, ProfileProperty);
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
