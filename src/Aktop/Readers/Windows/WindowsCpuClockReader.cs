using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsCpuClockReader : ICpuClockReader
{
    private const int ProcessorInformation = 11;
    private const ushort AllProcessorGroups = 0xffff;

    public unsafe double? ReadMegahertz()
    {
        var count = GetActiveProcessorCount(AllProcessorGroups);
        if (count == 0)
            return null;

        var rows = new ProcessorPowerInformation[checked((int)count)];
        fixed (ProcessorPowerInformation* buffer = rows)
        {
            if (CallNtPowerInformation(ProcessorInformation, null, 0, buffer, count * (uint)sizeof(ProcessorPowerInformation)) != 0)
                return null;
        }

        return rows.Where(row => row.CurrentMhz > 0).Select(row => (double?)row.CurrentMhz).Average();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPowerInformation
    {
        public uint Number;
        public uint MaxMhz;
        public uint CurrentMhz;
        public uint MhzLimit;
        public uint MaxIdleState;
        public uint CurrentIdleState;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint GetActiveProcessorCount(ushort group);

    [LibraryImport("powrprof.dll")]
    private static unsafe partial int CallNtPowerInformation(int level, void* input, uint inputLength,
        ProcessorPowerInformation* output, uint outputLength);
}
