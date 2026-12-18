using System.Runtime.InteropServices;

namespace Aktop.Readers.MacOS;

internal sealed partial class MacOSBatteryReader : IBatteryReader
{
    private const string IOKit = "/System/Library/Frameworks/IOKit.framework/IOKit";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const uint Utf8 = 0x08000100;
    private const nint NumberInt = 9; // kCFNumberIntType

    public BatteryReadResult ReadBattery()
    {
        var info = IOPSCopyPowerSourcesInfo();
        if (info == 0)
            return Unavailable.Instance;

        nint sources = 0;
        try
        {
            sources = IOPSCopyPowerSourcesList(info);
            if (sources == 0)
                return Unavailable.Instance;

            var count = CFArrayGetCount(sources);
            var unreadable = false;
            for (nint i = 0; i < count; i++)
            {
                var source = IOPSGetPowerSourceDescription(info, CFArrayGetValueAtIndex(sources, i));
                if (source == 0)
                {
                    unreadable = true;
                    continue;
                }

                var type = Value(source, "Type");
                var internalBattery = type != 0 ? EqualsString(type, "InternalBattery") :
                    EqualsString(Value(source, "Transport Type"), "Internal");
                if (!internalBattery || Boolean(source, "Is Present") == false)
                    continue;

                var power = Value(source, "Power Source State");
                bool? onAc = EqualsString(power, "AC Power") ? true :
                    EqualsString(power, "Battery Power") ? false : null;
                return Map(Number(source, "Current Capacity"), Number(source, "Max Capacity"),
                    Boolean(source, "Is Charging"), onAc, Number(source, "Time to Empty"),
                    Number(source, "Time to Full Charge"));
            }

            return unreadable ? (BatteryReadResult)Unavailable.Instance : NoBattery.Instance;
        }
        finally
        {
            if (sources != 0)
                CFRelease(sources);
            CFRelease(info);
        }
    }

    public static BatteryReadResult Map(int? current, int? max, bool? charging, bool? onAc,
        int? minutesToEmpty, int? minutesToFull)
    {
        if (current is not >= 0 || max is not > 0 || !charging.HasValue || !onAc.HasValue)
            return Unavailable.Instance;

        var percent = Math.Min(100, current.Value * 100d / max.Value);
        var state = charging.Value ? BatteryState.Charging : !onAc.Value ? BatteryState.Discharging :
            percent == 100 ? BatteryState.Full : BatteryState.NotCharging;
        var minutes = state switch
        {
            BatteryState.Charging => minutesToFull,
            BatteryState.Discharging => minutesToEmpty,
            _ => null
        };
        return new BatteryReading(percent, state, onAc, minutes >= 0 ? TimeSpan.FromMinutes(minutes.Value) : null);
    }

    private static int? Number(nint source, string key)
    {
        var value = Value(source, key);
        return value != 0 && CFNumberGetValue(value, NumberInt, out var number) != 0 ? number : null;
    }

    private static bool? Boolean(nint source, string key)
    {
        var value = Value(source, key);
        return value != 0 ? CFBooleanGetValue(value) != 0 : null;
    }

    private static nint Value(nint source, string name)
    {
        var key = CFStringCreateWithCString(0, name, Utf8);
        if (key == 0)
            return 0;
        try { return CFDictionaryGetValue(source, key); }
        finally { CFRelease(key); }
    }

    private static bool EqualsString(nint value, string text)
    {
        if (value == 0)
            return false;
        var expected = CFStringCreateWithCString(0, text, Utf8);
        if (expected == 0)
            return false;
        try { return CFEqual(value, expected) != 0; }
        finally { CFRelease(expected); }
    }

    [LibraryImport(IOKit)] private static partial nint IOPSCopyPowerSourcesInfo();
    [LibraryImport(IOKit)] private static partial nint IOPSCopyPowerSourcesList(nint info);
    [LibraryImport(IOKit)] private static partial nint IOPSGetPowerSourceDescription(nint info, nint source);
    [LibraryImport(CoreFoundation)] private static partial nint CFArrayGetCount(nint array);
    [LibraryImport(CoreFoundation)] private static partial nint CFArrayGetValueAtIndex(nint array, nint index);
    [LibraryImport(CoreFoundation)] private static partial nint CFDictionaryGetValue(nint dictionary, nint key);
    [LibraryImport(CoreFoundation)] private static partial byte CFNumberGetValue(nint number, nint type, out int value);
    [LibraryImport(CoreFoundation)] private static partial byte CFBooleanGetValue(nint boolean);
    [LibraryImport(CoreFoundation)] private static partial byte CFEqual(nint first, nint second);
    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CFStringCreateWithCString(nint allocator, string value, uint encoding);
    [LibraryImport(CoreFoundation)] private static partial void CFRelease(nint value);
}
