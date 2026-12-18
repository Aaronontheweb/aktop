using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal sealed class MacOSCpuClockReader : ICpuClockReader
{
    public double? ReadMegahertz() =>
        RuntimeInformation.OSArchitecture == Architecture.X64 && !MacOSNative.IsTranslated &&
        MacOSNative.ReadValue<ulong>("hw.cpufrequency") is > 0 and var hertz
            ? hertz / 1_000_000d
            : null;
}
