using Aktop.Actors;
using Aktop.Readers;
using Xunit;

namespace Aktop.Tests;

public sealed class PanelLiveSpecs(ITestOutputHelper output)
{
    [LinuxFact]
    public async Task Linux_reports_the_available_panel_metrics()
    {
        var readers = ReaderSet.Select();
        Assert.NotNull(ReportCpu(readers));
        Assert.True(ReportMemory(readers).FreeBytes.HasValue);
        await ReportDiskBusy(readers, TestContext.Current.CancellationToken);
    }

    [WindowsFact]
    public async Task Windows_reports_the_available_panel_metrics()
    {
        var readers = ReaderSet.Select();
        Assert.Null(ReportCpu(readers));
        Assert.Null(ReportMemory(readers).SwapUsedBytes);
        await ReportDiskBusy(readers, TestContext.Current.CancellationToken);
    }

    [MacOSFact]
    public async Task MacOS_reports_the_available_panel_metrics()
    {
        var readers = ReaderSet.Select();
        Assert.NotNull(ReportCpu(readers));
        Assert.True(ReportMemory(readers).FreeBytes.HasValue);
        await ReportDiskBusy(readers, TestContext.Current.CancellationToken);
    }

    private LoadAverage? ReportCpu(ReaderSet readers)
    {
        var clock = readers.CpuClock.ReadMegahertz();
        var load = readers.LoadAverage.ReadLoadAverage();
        var temperatures = readers.CpuTemperature.ReadTemperatures();
        output.WriteLine($"CPU clock = {Display.Gigahertz(clock)}, load = " +
            (load is { } value ? $"{value.OneMinute:F2} / {value.FiveMinutes:F2} / {value.FifteenMinutes:F2}" : "n/a"));
        output.WriteLine($"Peak CPU temperature = {Display.Celsius(temperatures.Hottest)}, " +
            $"package = {Display.Celsius(temperatures.Package)}, logical CPUs with temperatures = {temperatures.Cores.Count}");

        if (clock is { } megahertz)
            Assert.True(double.IsFinite(megahertz) && megahertz > 0);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            Assert.Null(temperatures.Hottest);
        if (OperatingSystem.IsMacOS() && readers.Platform.Read().Architecture == "Arm64")
            Assert.Null(clock);
        return load;
    }

    private MemoryReading ReportMemory(ReaderSet readers)
    {
        var memory = readers.Memory.Read();
        output.WriteLine($"RAM used = {Display.Bytes(memory.UsedBytes)}, available = {Display.Bytes(memory.AvailableBytes)}, " +
            $"cached = {Display.Bytes(memory.CachedBytes)}, free = {Display.Bytes(memory.FreeBytes)}. " +
            $"Swap used = {Display.Bytes(memory.SwapUsedBytes)}, total = {Display.Bytes(memory.SwapTotalBytes)}");
        if (memory.FreeBytes.HasValue)
            Assert.True(memory.FreeBytes <= memory.TotalBytes);
        return memory;
    }

    private async Task ReportDiskBusy(ReaderSet readers, CancellationToken cancellationToken)
    {
        var volumes = readers.Volumes;
        var before = volumes.ListVolumes().ToDictionary(id => id, id => ReadVolume(volumes, id));
        await Task.Delay(500, cancellationToken);
        foreach (var (id, previous) in before)
        {
            var reading = ReadVolume(volumes, id);
            var busy = reading is not null && previous is not null && reading.InstanceId == previous.InstanceId
                ? Rates.BusyPercent(reading, previous, reading.Timestamp - previous.Timestamp) : null;
            output.WriteLine($"{id} disk busy = {Display.Percent(busy, "F1")}");
            if (OperatingSystem.IsMacOS())
                Assert.Null(busy);
        }
    }

    private static VolumeCounters? ReadVolume(IVolumeReader reader, string id) => reader.ReadVolume(id) switch
    {
        VolumeCounters volume => volume,
        Gone => null
    };
}
