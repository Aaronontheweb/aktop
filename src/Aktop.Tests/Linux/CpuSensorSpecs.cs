using Aktop.Readers.Linux;
using Xunit;

namespace Aktop.Tests.Linux;

public sealed class CpuSensorSpecs
{
    [Fact]
    public void Clock_averages_valid_sysfs_frequencies_in_megahertz()
    {
        Assert.Equal(3000, LinuxCpuClockReader.AverageMegahertz(["2200000\n", null, "0\n", "n/a", "3800000\n"]));
        Assert.Null(LinuxCpuClockReader.AverageMegahertz([null, "-1000", "0"]));
    }

    [Fact]
    public void Cpuinfo_clock_reads_the_cpu_megahertz_fields_with_decimal_points()
    {
        const string text = """
            processor : 0
            model name : Test CPU @ 2.20GHz
            cpu MHz     : 2200.500
            processor : 1
            cpu MHz     : 3800.500
            processor : 2
            cpu MHz     : unknown
            """;
        Assert.Equal(3000.5, CpuInfo.ParseMegahertz(text));
        Assert.Null(CpuInfo.ParseMegahertz("model name : Test CPU @ 2.20GHz\ncpu MHz : NaN"));
    }

    [Theory]
    [InlineData("coretemp", "Core 12", "60750", 60.75, 12)]
    [InlineData("coretemp", "Package id 1", "71000", 71d, null)]
    [InlineData("k10temp", "Tctl", "57500", 57.5, null)]
    [InlineData("k10temp", "Tccd8", "61500", 61.5, null)]
    [InlineData("zenpower", "Tccd1", "55500", 55.5, null)]
    [InlineData("zenpower", "Tdie", "56000", 56d, null)]
    [InlineData("coretemp", "Core 0", "unavailable", null, null)]
    [InlineData("nvme", "Composite", "64000", null, null)]
    public void Hwmon_labels_distinguish_physical_core_readings_and_package_readings(
        string driver, string label, string input, double? expected, int? core)
    {
        var reading = LinuxCpuTemperatureReader.Parse(driver, label, input);
        if (expected is not { } celsius)
        {
            Assert.Null(reading);
            return;
        }

        Assert.NotNull(reading);
        var actual = reading.Value switch
        {
            CoreTemperature value => (value.Celsius, (int?)value.CoreId),
            PackageTemperature value => (value.Celsius, null)
        };
        Assert.Equal((celsius, core), actual);
    }

    [Fact]
    public void Per_core_readings_map_to_smt_siblings_and_ambiguous_ids_only_contribute_to_the_peak()
    {
        var readings = LinuxCpuTemperatureReader.MapCores([new(0, 56), new(4, 65), new(4, 70), new(7, 62)],
            [new("1", "0", "1,9"), new("9", "0", "1,9"),
                new("3", "4", "3,11"), new("5", "4", "5,13"),
                new("6", "7", "6,14"), new("8", "7", "8,16")], 59);

        Assert.Equal(56, readings.Cores["1"]);
        Assert.Equal(56, readings.Cores["9"]);
        Assert.Equal(2, readings.Cores.Count);
        Assert.Equal(70, readings.Package);
    }
}
