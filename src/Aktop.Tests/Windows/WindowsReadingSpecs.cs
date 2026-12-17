using Aktop.Readers;
using Aktop.Readers.Windows;
using Xunit;

namespace Aktop.Tests.Windows;

public sealed class WindowsReadingSpecs
{
    [Theory]
    [InlineData(0u, 0u, 0L)]
    [InlineData(10_000_000u, 0u, TimeSpan.TicksPerSecond)]
    [InlineData(17u, 1u, (1L << 32) + 17)]
    [InlineData(uint.MaxValue, 0u, 4_294_967_295L)]
    public void File_time_combines_both_words_into_100_nanosecond_ticks(uint low, uint high, long ticks)
    {
        Assert.Equal(TimeSpan.FromTicks(ticks), new WindowsFileTime(low, high).ToDuration());
    }

    [Fact]
    public void File_time_uses_the_utc_epoch_for_process_start()
    {
        Assert.Equal(new DateTimeOffset(1601, 1, 1, 0, 0, 1, TimeSpan.Zero),
            new WindowsFileTime(10_000_000, 0).ToUtcDateTime());
    }

    [Theory]
    [InlineData(80, 100, 30, 50, 130, 20)]
    [InlineData(100, 100, 0, 0, 100, 0)]
    [InlineData(0, 100, 30, 130, 130, 100)]
    public void Cpu_removes_idle_time_from_kernel_time(int idle, int kernel, int user, int busy, int total, int system)
    {
        var time = WindowsCpuTime.FromCounters((ulong)idle, (ulong)kernel, (ulong)user);
        Assert.Equal(new CpuTime((ulong)busy, (ulong)total, (ulong)user, (ulong)system), time);
    }

    [Fact]
    public void Core_ids_are_unique_across_processor_groups()
    {
        var first = Enumerable.Range(0, 64).Select(index => WindowsCpuTime.ForCore(0, index, 1, 2, 3));
        var second = Enumerable.Range(0, 4).Select(index => WindowsCpuTime.ForCore(1, index, 1, 2, 3));
        var ids = first.Concat(second).Select(core => core.Id).ToArray();

        Assert.Equal(68, ids.Distinct().Count());
        Assert.Equal("0:0", ids[0]);
        Assert.Equal("0:63", ids[63]);
        Assert.Equal("1:0", ids[64]);
    }

    [Theory]
    [InlineData(1, 24, 0, 0, 0, true, true)]
    [InlineData(2, 24, 0, 10, 0, false, true)]
    [InlineData(1, 6, 2, 0, 0, false, false)]
    [InlineData(1, 6, 0, 0, 1, true, false)]
    [InlineData(1, 6, 0, 1, 0, true, false)]
    [InlineData(1, 6, 1, 0, 0, true, false)]
    [InlineData(2, 6, 1, 10, 10, false, false)]
    public void Network_keeps_up_interfaces_with_hardware_traffic_or_loopback(
        int status, int type, int flags, int received, int sent, bool included, bool loopback)
    {
        Assert.Equal(included, WindowsInterface.ShouldInclude(status, (uint)type, (byte)flags, (ulong)received, (ulong)sent));
        Assert.Equal(loopback, WindowsInterface.IsLoopback((uint)type));
    }

    [Theory]
    [InlineData(21999, true, "Windows 10 Pro", "22H2", "Windows 10 Pro 22H2")]
    [InlineData(22000, true, "Windows 10 Pro", "21H2", "Windows 11 Pro 21H2")]
    [InlineData(26100, true, "Windows 11 Enterprise", null, "Windows 11 Enterprise")]
    [InlineData(19045, true, null, null, "Windows 10")]
    [InlineData(22000, true, null, null, "Windows 11")]
    [InlineData(26100, false, "Windows Server 2025 Standard", null, "Windows Server 2025 Standard")]
    public void Windows_name_uses_the_workstation_build_and_keeps_the_edition(
        int build, bool workstation, string? productName, string? displayVersion, string expected)
    {
        Assert.Equal(expected, WindowsVersionName.Format(10, (uint)build, workstation, productName, displayVersion));
    }
}
