using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;
using Aktop.Actors;

namespace Aktop;

internal sealed partial class MainWindow : Window, IDashboardView
{
    private readonly long _startedAt;
    private readonly string _computer = $"{RuntimeInformation.OSDescription} · {RuntimeInformation.OSArchitecture} · CPU model n/a";
    private TimeSpan? _startupTime;

    public MainWindow(long startedAt)
    {
        _startedAt = startedAt;
        InitializeComponent();
        DataContext = new WindowReading { Computer = _computer, Footer = "Starting…" };
    }

    public void Apply(DashboardFrame frame)
    {
        Dispatcher.UIThread.VerifyAccess();
        _startupTime ??= Stopwatch.GetElapsedTime(_startedAt);
        var uptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        var build = RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "AOT";
        var processIo = OperatingSystem.IsWindows() ? "I/O" : "disk I/O";

        DataContext = new WindowReading
        {
            Computer = _computer,
            Uptime = $"Uptime {uptime:g}",
            Cpu = $"CPU {Percent(frame.Cpu?.TotalPercent)} · last 60 seconds",
            Cores = frame.Cpu?.Cores.Select(row => $"Core {row.Id}   {Percent(row.Percent)}").ToArray() ?? [],
            Memory = $"Memory {Bytes(frame.Memory?.UsedBytes)} of {Bytes(frame.Memory?.TotalBytes)} · " +
                     $"swap {Bytes(frame.Memory?.SwapUsedBytes)} of {Bytes(frame.Memory?.SwapTotalBytes)} · last 60 seconds",
            Network = $"Network   ↓ {Rate(frame.Network?.ReceivedPerSecond)}   ↑ {Rate(frame.Network?.SentPerSecond)}",
            Interfaces = frame.Network?.Interfaces.Select(row =>
                $"{row.Id}   ↓ {Rate(row.ReceivedPerSecond)}   ↑ {Rate(row.SentPerSecond)}").ToArray() ?? [],
            VolumesHeading = frame.Volumes.IsEmpty ? "Volumes n/a" : "Volumes",
            Volumes = frame.Volumes.Select(row =>
                $"{row.Name ?? row.Id}   {Bytes(row.UsedBytes)} of {Bytes(row.TotalBytes)}   " +
                $"read {Rate(row.ReadPerSecond)}   write {Rate(row.WrittenPerSecond)}   busy {Percent(row.BusyPercent)}").ToArray(),
            ProcessesHeading = frame.Processes.IsEmpty ? "Processes n/a" : "Processes",
            Processes = frame.Processes.Select(row =>
                $"{row.Pid}   {row.Name ?? "n/a"}   owner {row.Owner ?? "n/a"}   threads {row.ThreadCount?.ToString() ?? "n/a"}   " +
                $"CPU {Percent(row.CpuPercent)}   memory {Bytes(row.MemoryBytes)}   " +
                $"{processIo} read {Rate(row.ReadPerSecond)}   write {Rate(row.WrittenPerSecond)}").ToArray(),
            CpuHistory = new HistorySeries(frame.CpuHistory, 100),
            MemoryHistory = new HistorySeries(frame.MemoryHistory, frame.Memory?.TotalBytes),
            ReceivedHistory = new HistorySeries(frame.ReceivedHistory),
            SentHistory = new HistorySeries(frame.SentHistory),
            Footer = $"{build} · startup {_startupTime.Value.TotalMilliseconds:N0} ms · memory {Bytes(Environment.WorkingSet)}"
        };
    }

    public void ShowError(string message) =>
        DataContext = new WindowReading { Computer = _computer, Footer = $"Monitoring failed. {message}" };

    private static string Percent(double? value) => value is { } number ? $"{number:N1}%" : "n/a";
    private static string Bytes(double? value) => value is { } number ? $"{number:N0} B" : "n/a";
    private static string Rate(double? value) => value is { } number ? $"{number:N0} B/s" : "n/a";
}

internal sealed record WindowReading
{
    public required string Computer { get; init; }
    public string Uptime { get; init; } = "Uptime n/a";
    public string Cpu { get; init; } = "CPU n/a";
    public string[] Cores { get; init; } = [];
    public string Memory { get; init; } = "Memory n/a";
    public string Network { get; init; } = "Network n/a";
    public string[] Interfaces { get; init; } = [];
    public string VolumesHeading { get; init; } = "Volumes n/a";
    public string[] Volumes { get; init; } = [];
    public string ProcessesHeading { get; init; } = "Processes n/a";
    public string[] Processes { get; init; } = [];
    public HistorySeries? CpuHistory { get; init; }
    public HistorySeries? MemoryHistory { get; init; }
    public HistorySeries? ReceivedHistory { get; init; }
    public HistorySeries? SentHistory { get; init; }
    public required string Footer { get; init; }
}

internal sealed record HistorySeries(ImmutableArray<HistoryPoint> Points, double? Max = null);
