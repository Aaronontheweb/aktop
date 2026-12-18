using Aktop.Readers;
using Aktop.Readers.MacOS;
using Xunit;

namespace Aktop.Tests.MacOS;

public sealed class BatterySpecs
{
    [Theory]
    [InlineData(82, 100, false, false, 134, -1, 82, nameof(BatteryState.Discharging), 134)]
    [InlineData(41, 50, true, true, 0, 40, 82, nameof(BatteryState.Charging), 40)]
    [InlineData(82, 100, false, true, -1, -1, 82, nameof(BatteryState.NotCharging), null)]
    [InlineData(100, 100, false, true, 0, 0, 100, nameof(BatteryState.Full), null)]
    [InlineData(82, 100, false, false, -1, 40, 82, nameof(BatteryState.Discharging), null)]
    [InlineData(null, 100, false, true, -1, -1, null, null, null)]
    [InlineData(82, 0, false, true, -1, -1, null, null, null)]
    [InlineData(82, 100, null, true, -1, -1, null, null, null)]
    public void Maps_iokit_values_to_a_reading(int? current, int? max, bool? charging, bool? ac,
        int empty, int full, int? percent, string? state, int? minutes)
    {
        var result = MacOSBatteryReader.Map(current, max, charging, ac, empty, full);
        var reading = result switch
        {
            NoBattery => throw new InvalidOperationException("Mapping expects an internal battery."),
            Unavailable => null,
            BatteryReading battery => battery
        };
        var expected = percent is { } value && state is { } batteryState
            ? new BatteryReading(value, Enum.Parse<BatteryState>(batteryState), ac, minutes is { } m ? TimeSpan.FromMinutes(m) : null)
            : null;
        Assert.Equal(expected, reading);
    }
}
