using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Media;
using Avalonia.Threading;
using Aktop.Actors;
using Aktop.Readers;

namespace Aktop;

internal sealed partial class MainWindow : Window, IDashboardView
{
    internal static readonly FontFamily Archivo = new("avares://aktop/Fonts#Archivo");
    private static readonly TimeSpan[] RefreshIntervals =
        [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];
    private static readonly IBrush SwapWarning = HistoryGraph.Brush("#ffab73");
    private static readonly IBrush SwapCritical = HistoryGraph.Brush("#e8663f");
    private static readonly IBrush BatteryNormal = HistoryGraph.Brush("#a9bec5");
    private readonly long _startedAt;
    private readonly PlatformInfo _platform;
    private readonly StartupProbe? _startupProbe;
    private int _refreshIndex = 1;
    private DashboardFrame? _previous;
    private TimeSpan? _startupTime;
    private long _lastFooterUpdate;
    private double _networkScale = 1;
    private double _diskScale = 1;
    private bool _wide;
    private bool _narrow;

    public event Action<SetRefreshInterval>? RefreshChanged;
    public SetRefreshInterval Refresh => new(RefreshIntervals[_refreshIndex]);

    public MainWindow(long startedAt, PlatformInfo platform, StartupProbe? startupProbe = null)
    {
        _startedAt = startedAt;
        _platform = platform;
        _startupProbe = startupProbe;
        InitializeComponent();
        FasterRefresh.Click += (_, _) => ChangeRefresh(-1);
        SlowerRefresh.Click += (_, _) => ChangeRefresh(1);
        ShowRefresh();
        UpdateClock();
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => UpdateClock();
        Opened += (_, _) => { UpdateClock(); clock.Start(); };
        Closed += (_, _) => clock.Stop();
        OsName.Text = platform.OsName ?? RuntimeInformation.OSDescription;
        Kernel.Text = $"{platform.KernelVersion ?? "n/a"}, {platform.Architecture}";
        CpuModel.Text = platform.CpuModel ?? "CPU model n/a";
        CpuShape.Text = Display.CpuShape(platform);
        ProcessPanel.LogicalCores = platform.LogicalCores;
        ProcessPanel.ShowUnavailableNotice = OperatingSystem.IsMacOS() ||
            platform.OsName?.StartsWith("macOS", StringComparison.OrdinalIgnoreCase) == true;
        ShowLimits(batteryUnavailable: false);
        LimitsNote.PointerPressed += (_, _) => ProcessTable.OpenFullAccessGuide(this);
        SizeChanged += (_, args) => ArrangeDashboard(args.NewSize);
        NetworkPanel.SizeChanged += (_, args) => NetworkScroll.MaxHeight =
            Math.Clamp(args.NewSize.Height - NetworkGraph.MinHeight - 47, 0, 176);
        ArrangeDashboard(new Size(Width, Height));
    }

    public void Apply(DashboardFrame frame)
    {
        Dispatcher.UIThread.VerifyAccess();
        UpdateMachine(frame);
        if (_previous is null || !_previous.Battery.Equals(frame.Battery))
            ShowBattery(frame.Battery);
        ProcessPanel.Apply(frame);
        UpdateCpu(frame);
        UpdateMemory(frame);
        UpdateNetwork(frame);
        UpdateDisks(frame);
        _previous = frame;
        _startupProbe?.AfterApply(this, frame);
    }

    private void UpdateCpu(DashboardFrame frame)
    {
        if (_previous is null || _previous.CpuMegahertz != frame.CpuMegahertz)
            CpuClock.Text = Display.Gigahertz(frame.CpuMegahertz);

        if (_previous is null || _previous.LoadAverage != frame.LoadAverage)
        {
            CpuLoad.IsVisible = frame.LoadAverage.HasValue;
            CpuLoad.Text = frame.LoadAverage is { } load
                ? $"Load {load.OneMinute:F2} / {load.FiveMinutes:F2} / {load.FifteenMinutes:F2}"
                : null;
        }

        if (_previous is null || _previous.Temperatures != frame.Temperatures)
        {
            var temperatures = frame.Temperatures;
            var label = temperatures.Cores.IsEmpty && temperatures.Package.HasValue ? "Package" : "Temp";
            CpuTemperature.Text = $"{label} {Display.Celsius(temperatures.Hottest)}";
            Cores.SetTemperatures(temperatures);
        }

        if (_previous is null || _previous.CpuHistory != frame.CpuHistory || _previous.Cpu != frame.Cpu)
        {
            CpuTotal.Text = Display.Percent(frame.Cpu?.TotalPercent);
            var capacity = _platform.LogicalCores * 1000d;
            var used = Display.Millicores(frame.Cpu?.TotalPercent) * _platform.LogicalCores;
            ToolTip.SetTip(CpuTotal, $"{Display.MillicoreText(used)} of {Display.MillicoreText(capacity)} in use (1000m is one core)");
            CpuUser.Text = Display.Percent(frame.Cpu?.UserPercent);
            CpuSystem.Text = Display.Percent(frame.Cpu?.SystemPercent);
            Cores.SetHistory(frame);
            CoreMode.Text = Cores.FoldText;
            var cores = frame.Cpu?.Cores ?? [];
            HotCores.Text = cores.IsEmpty ? "" : $"{cores.Count(core => core.Percent > 90)} of {cores.Length} above 90%";
            CpuGraph.SetCpuHistory(frame.Timestamp, frame.CpuHistory);
        }
    }

    private void UpdateMemory(DashboardFrame frame)
    {
        if (_previous is null || _previous.Memory != frame.Memory || _previous.MemoryHistory != frame.MemoryHistory)
        {
            var memory = frame.Memory;
            MemoryUsed.Text = Display.Bytes(memory?.UsedBytes);
            MemoryTotal.Text = "of " + Display.Bytes(memory?.TotalBytes);
            ApplyMemoryRow(Used, UsedPercent, UsedBar, memory?.UsedBytes, memory?.TotalBytes);
            ApplyMemoryRow(Available, AvailablePercent, AvailableBar, memory?.AvailableBytes, memory?.TotalBytes);
            ApplyMemoryRow(Cached, CachedPercent, CachedBar, memory?.CachedBytes, memory?.TotalBytes);
            ApplyMemoryRow(Free, FreePercent, FreeBar, memory?.FreeBytes, memory?.TotalBytes);
            var swap = memory is { SwapUsedBytes: 0, SwapTotalBytes: 0 }
                ? 0 : Display.Fraction(memory?.SwapUsedBytes, memory?.SwapTotalBytes);
            Swap.Text = memory is { SwapUsedBytes: { } used, SwapTotalBytes: { } total }
                ? Display.Of(used, total, sharedUnit: true) : "n/a";
            SwapPercent.Text = Display.Percent(swap * 100);
            SwapBar.Value = swap;
            SwapBar.Fill = swap switch
            {
                > .95 => SwapCritical,
                > .80 => SwapWarning,
                _ => SpaceBar.DefaultFill
            };
            var cache = memory?.CachedBytes;
            MemoryGraph.SetHistory(frame.Timestamp, frame.MemoryHistory,
                frame.MemoryHistory.Select(p => new HistoryPoint(p.Timestamp, p.Value + cache)).ToArray(),
                memory?.TotalBytes ?? 1);
        }
    }

    private void UpdateNetwork(DashboardFrame frame)
    {
        if (_previous is null || _previous.ReceivedHistory != frame.ReceivedHistory || _previous.SentHistory != frame.SentHistory)
            _networkScale = SetTraffic(NetworkGraph, NetworkPeak, frame.Timestamp, frame.ReceivedHistory, frame.SentHistory);

        if (_previous is null || _previous.Network != frame.Network)
        {
            Interfaces.ItemsSource = frame.Network?.Interfaces.Select(row => new InterfaceRow(
                row.IsLoopback ? $"{row.Id} (loopback)" : row.Id, Display.RateNumber(row.ReceivedPerSecond, _networkScale),
                Display.RateNumber(row.SentPerSecond, _networkScale), Display.Count(row.Errors), Display.Count(row.Drops))).ToArray();
        }
    }

    private void UpdateDisks(DashboardFrame frame)
    {
        if (_previous is null || _previous.DiskHistory != frame.DiskHistory)
            _diskScale = SetTraffic(DiskGraph, DiskPeak, frame.Timestamp,
                frame.DiskHistory.Select(p => new HistoryPoint(p.Timestamp, p.Read)).ToArray(),
                frame.DiskHistory.Select(p => new HistoryPoint(p.Timestamp, p.Written)).ToArray());

        if (_previous is null || !ReferenceEquals(_previous.Volumes, frame.Volumes) || _previous.DiskHistory != frame.DiskHistory)
            ApplyVolumes(frame.Volumes);
    }

    public void ShowError(string message) => Footer.Text = $"Monitoring failed. {message}";

    private void UpdateClock() => Clock.Text = DateTime.Now.ToString("HH':'mm':'ss");

    private void ChangeRefresh(int step)
    {
        var next = Math.Clamp(_refreshIndex + step, 0, RefreshIntervals.Length - 1);
        if (next == _refreshIndex)
            return;

        _refreshIndex = next;
        ShowRefresh();
        RefreshChanged?.Invoke(Refresh);
    }

    private void ShowRefresh()
    {
        var interval = RefreshIntervals[_refreshIndex];
        RefreshInterval.Text = interval.TotalSeconds < 1 ? $"{interval.TotalMilliseconds:F0} ms" : $"{interval.TotalSeconds:F0} s";
        FasterRefresh.IsEnabled = _refreshIndex > 0;
        SlowerRefresh.IsEnabled = _refreshIndex < RefreshIntervals.Length - 1;
    }

    private static void ApplyMemoryRow(TextBlock size, TextBlock percent, SpaceBar bar, ulong? bytes, ulong? total)
    {
        size.Text = Display.Bytes(bytes);
        bar.Value = Display.Fraction(bytes, total);
        percent.Text = Display.Percent(bar.Value * 100);
    }

    private void UpdateMachine(DashboardFrame frame)
    {
        if (_previous is null || !ReferenceEquals(_previous.Processes, frame.Processes))
        {
            ProcessTotal.Text = Display.Count(frame.Processes.Count);
            long threads = 0;
            var hasThreads = false;
            foreach (var process in frame.Processes.Values)
            {
                if (process.ThreadCount is not { } count)
                    continue;

                hasThreads = true;
                threads += count;
            }
            ThreadTotal.Text = Display.Count(hasThreads ? threads : null);
        }

        var now = Stopwatch.GetTimestamp();
        _startupTime ??= Stopwatch.GetElapsedTime(_startedAt, now);
        if (_previous is not null && Stopwatch.GetElapsedTime(_lastFooterUpdate, now).TotalSeconds < 1)
            return;

        _lastFooterUpdate = now;
        Uptime.Text = _platform.BootTime is { } boot ? FormatUptime(DateTimeOffset.Now - boot) : "n/a";
        var build = RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "Native AOT";
        Footer.Text = $"This app: {build} build, started in {_startupTime.Value.TotalMilliseconds:N0} ms, using {Environment.WorkingSet / 1_000_000d:N0} MB";
    }

    private static string FormatUptime(TimeSpan up) => up.Days > 0 ? $"{up.Days} d {up.Hours} h" :
        up.Hours > 0 ? $"{up.Hours} h {up.Minutes} min" : $"{up.Minutes} min";

    private void ApplyVolumes(ImmutableSortedDictionary<string, VolumeUsage> volumes)
    {
        var tall = volumes.Count <= (_wide ? 6 : 1);
        Volumes.ItemsSource = volumes.Values.Select(volume => new VolumeRow(
            volume.Name ?? volume.Id, Display.Of(volume.UsedBytes, volume.TotalBytes),
            Display.Fraction(volume.UsedBytes, volume.TotalBytes),
            Display.RateNumber(volume.ReadPerSecond, _diskScale), Display.RateNumber(volume.WrittenPerSecond, _diskScale),
            volume.BusyPercent / 100, tall)).ToArray();
    }

    private static double SetTraffic(HistoryGraph graph, TextBlock peak, long timestamp,
        IReadOnlyList<HistoryPoint> first, IReadOnlyList<HistoryPoint> second)
    {
        var max = first.Select(p => p.Value).Max();
        var low = second.Select(p => p.Value).Max();
        var topScale = ChartScale(max ?? 0);
        var bottomScale = ChartScale(low ?? 0);
        var displayedScale = max.HasValue ? topScale : bottomScale;
        peak.Text = max.HasValue || low.HasValue ? Display.Rate(displayedScale) : "n/a";
        graph.SetHistory(timestamp, first, second, topScale, bottomScale);
        return Display.UnitScale(displayedScale);
    }

    private static double ChartScale(double peak)
    {
        if (peak <= 1)
            return 1;
        var step = Math.Pow(10, Math.Floor(Math.Log10(peak)));
        return Math.Ceiling(peak * 1.1 / step) * step;
    }

    private void ShowLimits(bool batteryUnavailable)
    {
        var lines = batteryUnavailable ? _platform.Limits.Add(_platform.BatteryLimit) : _platform.Limits;
        var limits = string.Join(Environment.NewLine, lines);
        LimitsNote.IsVisible = !lines.IsEmpty;
        ToolTip.SetTip(LimitsNote, $"{limits}{Environment.NewLine}{Environment.NewLine}Click for how to see everything.");
        AutomationProperties.SetName(LimitsNote, limits);
    }

    private void ShowBattery(BatteryReadResult result)
    {
        var (visible, reading, unavailable) = result switch
        {
            NoBattery => (false, (BatteryReading?)null, false),
            BatteryReading battery => (true, battery, false),
            Unavailable => (true, null, true)
        };

        BatteryItem.IsVisible = visible;
        ShowLimits(unavailable);
        BatteryPercent.Text = Display.Percent(reading?.Percent);
        BatteryCharging.IsVisible = reading?.State == BatteryState.Charging;
        BatteryFill.Width = reading is null ? 0 : 13 * reading.Percent / 100;
        BatteryFill.Background = reading is { State: BatteryState.Discharging } ? reading.Percent switch
        {
            < 10 => SwapCritical,
            < 20 => SwapWarning,
            _ => BatteryNormal
        } : BatteryNormal;
        BatteryTime.IsVisible = reading?.Remaining is not null;
        BatteryTime.Text = reading?.Remaining is { } time
            ? $"{Display.BatteryTime(time)} {(BatteryCharging.IsVisible ? "to full" : "left")}" : null;
        ToolTip.SetTip(BatteryItem, reading is null ? (unavailable ? _platform.BatteryLimit : null) : BatteryTip(reading));
    }

    private static string BatteryTip(BatteryReading reading)
    {
        var state = reading.State switch
        {
            BatteryState.Charging => "Charging",
            BatteryState.Discharging => "Discharging",
            BatteryState.Full => "Full",
            BatteryState.NotCharging => "Plugged in, not charging",
            _ => throw new ArgumentOutOfRangeException(nameof(reading))
        };
        var power = reading.OnAc switch { true => "AC power", false => "Battery power", null => "AC status unknown" };
        var time = reading.Remaining is { } remaining ? $"{Environment.NewLine}{remaining:c}" : "";
        return $"{state} · {power}{time}";
    }

    private void ArrangeDashboard(Size size)
    {
        var (width, height) = size;
        var wide = width >= 1280;
        var narrow = width < 900;
        var slim = width < 560;
        var big = width >= 1700;
        var profileChanged = (wide, narrow) != (_wide, _narrow);
        (_wide, _narrow) = (wide, narrow);

        DashboardLayout.Height = narrow ? double.NaN : Math.Max(height, wide ? 760 : 640);
        Stage.Padding = wide ? new Thickness(28, 20, 28, 14) : narrow ? new Thickness(18, 16, 18, 12) : new Thickness(20, 14, 20, 10);
        StageContent.Spacing = wide ? 21 : 12;
        OsName.FontSize = big ? 30 : wide ? 27 : 23;
        MachineFacts.Spacing = slim ? 18 : wide ? 36 : 24;
        var factsBelow = width < 760;
        Place(MachineFacts, factsBelow ? 1 : 0, factsBelow ? 0 : 1, factsBelow ? 3 : 1);
        MachineFacts.Margin = factsBelow ? new Thickness(0, 8, 0, 0) : default;
        var legendBelow = width < 700;
        Place(CpuLegend, legendBelow ? 1 : 0, legendBelow ? 0 : 1, legendBelow ? 2 : 1);
        CpuLegend.Margin = legendBelow ? new Thickness(0, 5, 0, 0) : default;
        CpuShape.IsVisible = wide;
        CpuShape.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        CpuModel.MaxWidth = width - (legendBelow ? 196 : 532) - (wide ? CpuShape.DesiredSize.Width + 8 : 0);
        ToolTip.SetTip(CpuModel, wide ? _platform.CpuModel : $"{CpuModel.Text}{Environment.NewLine}{CpuShape.Text}");

        var nowWidth = big ? 312 : wide ? 248 : narrow ? 116 : 202;
        var totalHeight = big ? 104 : wide ? 84 : narrow ? 56 : 54;
        var budget = narrow ? 220 : wide ? Math.Max(120, Math.Round(height * .456 - 164)) :
            Math.Clamp(Math.Round(height * .4 - 180), 112, 240);
        CpuTotal.FontSize = big ? 104 : wide ? 82 : narrow ? 37 : 60;
        CpuTotal.LineHeight = totalHeight;
        CpuGraph.Height = totalHeight;
        foreach (var grid in new[] { CpuTotalRow, CpuCaption })
            grid.ColumnDefinitions[2].Width = new GridLength(nowWidth - CoreHistoryGraph.Gap);
        Cores.Configure((int)budget, narrow, nowWidth);
        CoreMode.Text = Cores.FoldText;

        Bench.Margin = wide ? new Thickness(28, 18, 28, 4) : narrow ? new Thickness(18, 14, 18, 4) : new Thickness(20, 12, 20, 2);
        Footer.Margin = wide ? new Thickness(28, 8, 28, 12) : narrow ? new Thickness(18, 6, 18, 12) : new Thickness(20, 4, 20, 8);
        Bench.ColumnSpacing = wide && width >= 1320 ? 32 : 24;
        Bench.RowSpacing = wide ? 18 : narrow ? 16 : 12;
        var side = Math.Round(Math.Clamp(width * .215, width < 1320 ? 268 : 288, 430));
        Bench.ColumnDefinitions = new ColumnDefinitions(wide ? $"*,{side:F0},{side:F0}" : slim ? "*" : narrow ? "*,*" : "*,320");
        Bench.RowDefinitions = new RowDefinitions(wide ? "*,*" : slim ? "Auto,Auto,Auto,Auto" : narrow ? "Auto,Auto,Auto" : "164,*,*");
        Place(ProcessPanel, narrow ? slim ? 3 : 2 : 0, 0, narrow && !slim ? 2 : 1, wide ? 2 : narrow ? 1 : 3);
        Place(MemoryPanel, 0, narrow ? 0 : 1);
        Place(NetworkPanel, slim || !narrow ? 1 : 0, slim ? 0 : 1);
        Place(DiskPanel, wide ? 0 : slim || !narrow ? 2 : 1, wide ? 2 : narrow ? 0 : 1, narrow && !slim ? 2 : 1, wide ? 2 : 1);

        ProcessPanel.Height = narrow ? 310 : double.NaN;
        MemoryPanel.Height = narrow ? 178 : double.NaN;
        NetworkPanel.Height = narrow ? 160 : double.NaN;
        DiskPanel.Height = narrow ? 195 : double.NaN;
        MemoryGraph.MinHeight = narrow || wide && height >= 880 ? 42 : 32;
        NetworkGraph.MinHeight = wide && height >= 880 || narrow ? 56 : 32;
        DiskGraph.Height = big ? 120 : wide ? height >= 880 ? 95 : 65 : narrow ? 56 : 32;

        ProcessPanel.SetWidth(width);
        if (profileChanged && _previous is { } frame)
            ApplyVolumes(frame.Volumes);
    }

    private static void Place(Control control, int row, int column, int columns = 1, int rows = 1)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, columns);
        Grid.SetRowSpan(control, rows);
    }
}

internal sealed record InterfaceRow(string Name, string In, string Out, string Errors, string Drops);

internal sealed record VolumeRow(string Name, string Space, double? Fraction, string Read, string Write, double? BusyFraction, bool Tall)
{
    public string Description => $"{Name} · {Space}";
    public bool Compact => !Tall;
    public string Percent => Display.Percent(Fraction * 100);
    public string Busy => Display.Percent(BusyFraction * 100);
}

internal sealed class SpaceBar : Control
{
    public static readonly StyledProperty<double?> ValueProperty = AvaloniaProperty.Register<SpaceBar, double?>(nameof(Value));
    private static readonly IBrush Track = HistoryGraph.Brush("#21404a");
    public static readonly IBrush DefaultFill = HistoryGraph.Brush("#a9bec5");
    public static readonly StyledProperty<IBrush> FillProperty = AvaloniaProperty.Register<SpaceBar, IBrush>(nameof(Fill), DefaultFill);

    static SpaceBar() => AffectsRender<SpaceBar>(ValueProperty, FillProperty);

    public double? Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var track = new Rect(Bounds.Size);
        context.DrawRectangle(Track, null, track, 3, 3);
        if (Value is { } value)
            context.DrawRectangle(Fill, null, track.WithWidth(track.Width * Math.Clamp(value, 0, 1)), 3, 3);
    }
}
