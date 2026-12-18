using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.Windows;

internal sealed partial class WindowsBatteryReader : IBatteryReader
{
    [SupportedOSPlatform("windows")]
    public BatteryReadResult ReadBattery() =>
        GetSystemPowerStatus(out var status) != 0 ? Parse(status) : Unavailable.Instance;

    public static BatteryReadResult Parse(SystemPowerStatus status)
    {
        if (status.BatteryFlag == 255)
            return Unavailable.Instance;
        if ((status.BatteryFlag & 128) != 0)
            return NoBattery.Instance;
        if (status.BatteryLifePercent > 100)
            return Unavailable.Instance;

        bool? onAc = status.AcLineStatus switch { 0 => false, 1 => true, _ => null };
        var charging = (status.BatteryFlag & 8) != 0;
        var hasLifetime = status.BatteryLifeTime != uint.MaxValue;
        if (onAc is null && !charging && !hasLifetime)
            return Unavailable.Instance;

        var state = charging ? BatteryState.Charging :
            onAc != true ? BatteryState.Discharging :
            status.BatteryLifePercent == 100 ? BatteryState.Full : BatteryState.NotCharging;
        var remaining = state == BatteryState.Discharging && hasLifetime
            ? TimeSpan.FromSeconds(status.BatteryLifeTime) : (TimeSpan?)null;
        return new BatteryReading(status.BatteryLifePercent, state, onAc, remaining);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [SupportedOSPlatform("windows")]
    [LibraryImport("kernel32.dll")]
    private static partial int GetSystemPowerStatus(out SystemPowerStatus status);
}
