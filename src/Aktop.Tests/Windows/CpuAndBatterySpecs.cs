using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Aktop.Readers;
using Aktop.Readers.Windows;
using Xunit;

namespace Aktop.Tests.Windows;

public sealed class CpuAndBatterySpecs
{
    [Theory]
    [InlineData(0, 0, null, null)]
    [InlineData(1, 0, 2, 1)]
    [InlineData(2, 1, 2, 1)]
    public void Core_records_use_their_own_lengths_and_the_highest_efficiency_class(
        byte faster, byte slower, int? performance, int? efficiency)
    {
        var buffer = new byte[48 + 64 + 48];
        WriteCore(buffer, 1, faster, 0b11);
        WriteCore(buffer.AsSpan(48), 2, slower, 0b100);
        WriteCore(buffer.AsSpan(112), 1, faster, 0b11000);

        Assert.Equal(new CpuShape(3, performance, efficiency), WindowsCpuTopology.Parse(buffer));
        Assert.Equal(default, WindowsCpuTopology.Parse(buffer.AsSpan(0, buffer.Length - 1)));
    }

    private static void WriteCore(Span<byte> bytes, ushort groups, byte efficiency, ulong mask)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[4..], (uint)(32 + 16 * groups));
        bytes[9] = efficiency;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[30..], groups);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[32..], mask);
    }

    [Theory]
    [InlineData(128, 255, 255, -1, "NoBattery", null, null)]
    [InlineData(255, 82, 0, -1, "Unavailable", null, null)]
    [InlineData(1, 255, 0, -1, "Unavailable", null, null)]
    [InlineData(1, 82, 0, -1, "BatteryReading", nameof(BatteryState.Discharging), null)]
    [InlineData(2, 25, 0, 480, "BatteryReading", nameof(BatteryState.Discharging), 480)]
    [InlineData(1, 82, 255, -1, "Unavailable", null, null)]
    [InlineData(1, 82, 255, 480, "BatteryReading", nameof(BatteryState.Discharging), 480)]
    [InlineData(8, 45, 1, -1, "BatteryReading", nameof(BatteryState.Charging), null)]
    [InlineData(1, 100, 1, -1, "BatteryReading", nameof(BatteryState.Full), null)]
    [InlineData(1, 82, 1, -1, "BatteryReading", nameof(BatteryState.NotCharging), null)]
    public void Power_status_preserves_known_fields_and_handles_sentinels(
        byte flag, byte percent, byte ac, int seconds, string kind, string? state, int? expectedSeconds)
    {
        Assert.Equal(12, Marshal.SizeOf<WindowsBatteryReader.SystemPowerStatus>());
        var status = new WindowsBatteryReader.SystemPowerStatus
        {
            BatteryFlag = flag, BatteryLifePercent = percent, AcLineStatus = ac, BatteryLifeTime = unchecked((uint)seconds)
        };
        var actual = WindowsBatteryReader.Parse(status) switch
        {
            NoBattery => nameof(NoBattery),
            Unavailable => nameof(Unavailable),
            BatteryReading reading => Check(reading)
        };

        Assert.Equal(kind, actual);
        return;

        string Check(BatteryReading reading)
        {
            Assert.Equal(new BatteryReading(percent, Enum.Parse<BatteryState>(state!), ac == 255 ? null : ac == 1,
                expectedSeconds is { } value ? TimeSpan.FromSeconds(value) : null), reading);
            return nameof(BatteryReading);
        }
    }
}
