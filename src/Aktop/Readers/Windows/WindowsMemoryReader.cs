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
        return new MemoryReading(used, total, null, null, available, cached, ReadFreeBytes());
    }

    private static unsafe ulong? ReadFreeBytes()
    {
        if (PdhOpenQuery(null, 0, out var query) != 0)
            return null;

        try
        {
            // AvailablePhysical includes standby cache. The local counter measures just free and zeroed pages.
            const uint formatLarge = 0x400;
            if (PdhAddEnglishCounter(query, @"\Memory\Free & Zero Page List Bytes", 0, out var counter) != 0 ||
                PdhCollectQueryData(query) != 0 ||
                PdhGetFormattedCounterValue(counter, formatLarge, null, out var value) != 0 ||
                value.Status is not (0 or 1) || value.Bytes < 0)
                return null;

            return (ulong)value.Bytes;
        }
        finally
        {
            PdhCloseQuery(query);
        }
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

    // PDH_FMT_COUNTERVALUE with its LONGLONG union member.
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct PdhCounterValue
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public long Bytes;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GlobalMemoryStatusEx(ref MemoryStatus status);

    [LibraryImport("psapi.dll", SetLastError = true)]
    private static partial int GetPerformanceInfo(out PerformanceInformation information, uint size);

    [LibraryImport("pdh.dll", EntryPoint = "PdhOpenQueryW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhOpenQuery(string? source, nuint userData, out nint query);

    [LibraryImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint PdhAddEnglishCounter(nint query, string path, nuint userData, out nint counter);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCollectQueryData(nint query);

    [LibraryImport("pdh.dll")]
    private static unsafe partial uint PdhGetFormattedCounterValue(nint counter, uint format, uint* type, out PdhCounterValue value);

    [LibraryImport("pdh.dll")]
    private static partial uint PdhCloseQuery(nint query);
}
