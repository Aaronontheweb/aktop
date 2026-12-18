using Aktop.Readers;
using Aktop.Readers.Linux;
using Xunit;

namespace Aktop.Tests.Linux;

public sealed class BatterySpecs : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    [Theory]
    [InlineData("Discharging", "energy", "power_now", "0", nameof(BatteryState.Discharging), 40, 240)]
    [InlineData("Discharging", "charge", "current_now", "0", nameof(BatteryState.Discharging), 40, 240)]
    [InlineData("Charging", "charge", "current_now", "1", nameof(BatteryState.Charging), 40, 360)]
    [InlineData("Full", "energy", "power_now", "1", nameof(BatteryState.Full), 100, null)]
    [InlineData("Not charging", "charge", "current_now", "1", nameof(BatteryState.NotCharging), 40, null)]
    public void Reads_capacity_rate_state_and_mains(string status, string unit, string rate, string online,
        string state, int percent, int? minutes)
    {
        Supply("ADP0", ("type", "Mains"), ("online", online));
        Supply("BAT0", ("type", "Battery"), ("status", status),
            (unit + "_now", status == "Full" ? "1000" : "400"), (unit + "_full", "1000"), (rate, status == "Discharging" && unit == "charge" ? "-100" : "100"));

        var reading = Assert.IsType<BatteryReading>(ReadCase());
        Assert.Equal(new BatteryReading(percent, Enum.Parse<BatteryState>(state), online == "1",
            minutes is { } value ? TimeSpan.FromMinutes(value) : null), reading);
    }

    [Fact]
    public void Sums_the_capacity_and_rate_of_system_packs_and_ignores_device_batteries()
    {
        Supply("BAT0", ("type", "Battery"), ("status", "Discharging"),
            ("energy_now", "200"), ("energy_full", "1000"), ("power_now", "100"));
        Supply("BAT1", ("type", "Battery"), ("status", "Discharging"),
            ("energy_now", "100"), ("energy_full", "200"), ("power_now", "50"));
        Supply("keyboard", ("type", "Battery"), ("scope", "Device"), ("capacity", "1"));

        Assert.Equal(new BatteryReading(25, BatteryState.Discharging, false, TimeSpan.FromHours(2)),
            Assert.IsType<BatteryReading>(ReadCase()));
    }

    [Fact]
    public void Mixed_capacity_units_yield_a_percent_without_a_time_estimate()
    {
        Supply("BAT0", ("type", "Battery"), ("status", "Discharging"),
            ("energy_now", "200"), ("energy_full", "1000"), ("power_now", "100"));
        Supply("BAT1", ("type", "Battery"), ("status", "Discharging"),
            ("charge_now", "6000"), ("charge_full", "10000"), ("current_now", "-2000"));

        Assert.Equal(new BatteryReading(40, BatteryState.Discharging, false), Assert.IsType<BatteryReading>(ReadCase()));
    }

    [Fact]
    public void Falls_back_to_capacity_and_distinguishes_absence_from_unreadable_data()
    {
        Supply("mouse", ("type", "Battery"), ("scope", "Device"));
        Supply("BAT0", ("type", "Battery"), ("present", "0"));
        Assert.IsType<NoBattery>(ReadCase());

        Supply("BAT0", ("present", "1"), ("status", "Discharging"));
        Assert.IsType<Unavailable>(ReadCase());

        Supply("BAT0", ("capacity", "82"));
        Assert.Equal(new BatteryReading(82, BatteryState.Discharging, false), Assert.IsType<BatteryReading>(ReadCase()));
    }

    private object ReadCase() => new LinuxBatteryReader(_root.FullName).ReadBattery() switch
    {
        NoBattery none => none,
        BatteryReading reading => reading,
        Unavailable unavailable => unavailable
    };

    private void Supply(string name, params (string Key, string Value)[] fields)
    {
        var supply = _root.CreateSubdirectory(name);
        foreach (var (key, value) in fields)
            File.WriteAllText(Path.Combine(supply.FullName, key), value + "\n");
    }

    public void Dispose() => _root.Delete(recursive: true);
}
