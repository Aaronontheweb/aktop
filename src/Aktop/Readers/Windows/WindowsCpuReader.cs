using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsCpuReader : ICpuReader
{
    private const int SystemProcessorPerformanceInformation = 8;
    private const int MaxProcessorsPerGroup = 64;
    private const int StatusAccessDenied = unchecked((int)0xC0000022);
    private const int StatusPrivilegeNotHeld = unchecked((int)0xC0000061);
    private const int StatusNotSupported = unchecked((int)0xC00000BB);

    public unsafe CpuCounters Read()
    {
        var cores = ImmutableArray.CreateBuilder<CoreTime>();
        ulong idle = 0, kernel = 0, user = 0;
        var groupCount = GetActiveProcessorGroupCount();
        var buffer = stackalloc ProcessorPerformance[MaxProcessorsPerGroup];
        var rowSize = (uint)sizeof(ProcessorPerformance);
        var bufferSize = MaxProcessorsPerGroup * rowSize;

        for (ushort group = 0; group < groupCount; group++)
        {
            var status = NtQuerySystemInformationEx(SystemProcessorPerformanceInformation,
                &group, sizeof(ushort), buffer, bufferSize, out var bytes);
            if (status is StatusAccessDenied or StatusPrivilegeNotHeld or StatusNotSupported)
                return new CpuCounters(default, []);
            if (status < 0)
                throw new InvalidOperationException($"NtQuerySystemInformationEx failed for group {group} with NTSTATUS 0x{status:X8}.");
            if (bytes == 0 || bytes > bufferSize || bytes % rowSize != 0)
                throw new InvalidOperationException($"Unexpected processor information length for group {group}: {bytes}.");

            var processors = new ReadOnlySpan<ProcessorPerformance>(buffer, (int)(bytes / rowSize));
            for (var index = 0; index < processors.Length; index++)
            {
                ref readonly var processor = ref processors[index];
                cores.Add(WindowsCpuTime.ForCore(group, index, processor.IdleTime, processor.KernelTime, processor.UserTime));
                idle += processor.IdleTime;
                kernel += processor.KernelTime;
                user += processor.UserTime;
            }
        }

        return new CpuCounters(WindowsCpuTime.FromCounters(idle, kernel, user), cores.ToImmutable());
    }

    // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessorPerformance
    {
        public ulong IdleTime;
        public ulong KernelTime;
        public ulong UserTime;
        public ulong DpcTime;
        public ulong InterruptTime;
        public uint InterruptCount;
    }

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetActiveProcessorGroupCount();

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQuerySystemInformationEx(int informationClass, ushort* group,
        uint groupSize, ProcessorPerformance* buffer, uint bufferSize, out uint bytesReturned);
}

internal static class WindowsCpuTime
{
    public static CpuTime FromCounters(ulong idle, ulong kernel, ulong user)
    {
        // Windows includes idle in kernel time.
        var system = kernel - idle;
        return new CpuTime(system + user, kernel + user, user, system);
    }

    public static CoreTime ForCore(ushort group, int index, ulong idle, ulong kernel, ulong user) =>
        new(string.Create(CultureInfo.InvariantCulture, $"{group}:{index}"), FromCounters(idle, kernel, user));
}
