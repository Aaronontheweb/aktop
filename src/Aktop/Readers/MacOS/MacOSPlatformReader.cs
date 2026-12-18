using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal sealed class MacOSPlatformReader : IPlatformReader
{
    public PlatformInfo Read()
    {
        var version = MacOSNative.ReadString("kern.osproductversion");
        return new PlatformInfo(
            string.IsNullOrEmpty(version) ? null : $"macOS {version}",
            MacOSNative.ReadString("kern.osrelease"),
            MacOSNative.IsTranslated ? Architecture.Arm64.ToString() : RuntimeInformation.OSArchitecture.ToString(),
            MacOSNative.ReadString("machdep.cpu.brand_string"),
            MacOSNative.ReadValue<int>("hw.logicalcpu") ?? Environment.ProcessorCount,
            MacOSNative.ReadValue<MacOSTimeval>("kern.boottime")?.ToDateTime())
        {
            Limits =
            [
                "CPU, memory, threads and disk I/O of other users' processes show n/a without root.",
                "Command lines of other users' processes need admin rights.",
                "CPU speed shows n/a on Apple Silicon. Intel Macs report the frequency exposed by sysctl.",
                "CPU temperatures show n/a because macOS has no public API for them.",
                "macOS has no disk busy time.",
                "Disk I/O is per physical disk, so APFS volumes on one disk show the same counters.",
                "Network use per process needs extra rights, so aktop leaves it out."
            ]
        };
    }
}

// sys/_types/_timeval.h on both arm64 and x64.
[StructLayout(LayoutKind.Sequential)]
internal struct MacOSTimeval
{
    public long Seconds;
    public int Microseconds;

    public readonly DateTimeOffset ToDateTime() =>
        DateTimeOffset.FromUnixTimeSeconds(Seconds).AddTicks((long)Microseconds * TimeSpan.TicksPerMicrosecond);
}
