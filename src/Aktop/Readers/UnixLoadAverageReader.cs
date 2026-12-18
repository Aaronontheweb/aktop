using System.Runtime.InteropServices;

namespace Aktop.Readers;

internal sealed partial class UnixLoadAverageReader : ILoadAverageReader
{
    public unsafe LoadAverage? ReadLoadAverage()
    {
        var values = stackalloc double[3];
        var count = OperatingSystem.IsMacOS() ? GetMacOSLoad(values, 3) : GetLinuxLoad(values, 3);
        return count == 3 ? new LoadAverage(values[0], values[1], values[2]) : null;
    }

    [LibraryImport("libc", EntryPoint = "getloadavg")]
    private static unsafe partial int GetLinuxLoad(double* values, int count);

    [LibraryImport(MacOS.MacOSNative.LibSystem, EntryPoint = "getloadavg")]
    private static unsafe partial int GetMacOSLoad(double* values, int count);
}
