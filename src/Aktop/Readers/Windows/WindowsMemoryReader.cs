using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsMemoryReader : IMemoryReader
{
    public unsafe MemoryReading Read()
    {
        ulong? total = null, available = null, used = null, cached = null;
        var memory = new MemoryStatus { Length = (uint)sizeof(MemoryStatus) };
        if (GlobalMemoryStatusEx(ref memory) != 0)
        {
            total = memory.TotalPhysical;
            available = memory.AvailablePhysical;
            used = memory.TotalPhysical - memory.AvailablePhysical;
        }
        else
        {
            var error = Marshal.GetLastPInvokeError();
            if (!WindowsError.IsUnavailable(error))
                throw WindowsError.Failure(nameof(GlobalMemoryStatusEx), error);
        }

        if (GetPerformanceInfo(out var performance, (uint)sizeof(PerformanceInformation)) != 0)
            cached = (ulong)performance.SystemCache * performance.PageSize;
        else
        {
            var error = Marshal.GetLastPInvokeError();
            if (!WindowsError.IsUnavailable(error))
                throw WindowsError.Failure(nameof(GetPerformanceInfo), error);
        }

        // Commit counters include allocations that have never been paged out.
        return new MemoryReading(used, total, null, null, available, cached);
    }

    // MEMORYSTATUSEX
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    // PERFORMANCE_INFORMATION
    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GlobalMemoryStatusEx(ref MemoryStatus status);

    [LibraryImport("psapi.dll", SetLastError = true)]
    private static partial int GetPerformanceInfo(out PerformanceInformation information, uint size);
}
