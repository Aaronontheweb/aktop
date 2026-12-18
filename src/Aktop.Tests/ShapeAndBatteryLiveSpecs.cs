using Aktop.Readers;
using Xunit;

namespace Aktop.Tests;

public sealed class ShapeAndBatteryLiveSpecs(ITestOutputHelper output)
{
    [LinuxFact]
    public void Linux_reports_cpu_shape_and_battery() => ReadLive();

    [WindowsFact]
    public void Windows_reports_cpu_shape_and_battery() => ReadLive();

    [MacOSFact]
    public void MacOS_reports_cpu_shape_and_battery() => ReadLive();

    private void ReadLive()
    {
        var readers = ReaderSet.Select();
        var platform = readers.Platform.Read();
        output.WriteLine($"{platform.CpuModel}: {Display.CpuShape(platform)}");
        Assert.True(platform.LogicalCores > 0);
        if (platform.CpuShape.Physical is { } physical)
            Assert.InRange(physical, 1, platform.LogicalCores);
        if (platform.CpuShape is { Performance: { } performance, Efficiency: { } efficiency })
            Assert.Equal(platform.CpuShape.Physical, performance + efficiency);

        var reading = readers.Battery.ReadBattery() switch
        {
            NoBattery => null,
            BatteryReading battery => battery,
            Unavailable => throw new InvalidOperationException(platform.BatteryLimit)
        };

        output.WriteLine(reading?.ToString() ?? nameof(NoBattery));
        if (reading is not null)
        {
            Assert.InRange(reading.Percent, 0, 100);
            if (reading.Remaining is { } time)
                Assert.True(time >= TimeSpan.Zero);
        }
    }
}
