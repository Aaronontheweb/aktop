using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacOSMemoryReader : IMemoryReader
{
    private const int HostVmInfo64 = 4;
    private const int MigArrayTooLarge = -307;
    private readonly ulong? _total = MacOSNative.ReadValue<ulong>("hw.memsize");
    private readonly ulong? _pageSize = ReadPageSize();

    public MemoryReading Read()
    {
        var vm = ReadPages();
        var swap = MacOSNative.ReadValue<MacOSSwapUsage>("vm.swapusage");
        return MacOSMemory.Calculate(vm, _pageSize, _total, swap);
    }

    private static MacOSVmStatistics? ReadPages()
    {
        var task = MacOSNative.TaskPort;
        var host = MacOSNative.MachHostSelf();
        try
        {
            MacOSVmStatistics info = default;
            uint count = (uint)(sizeof(MacOSVmStatistics) / sizeof(int));
            var result = HostStatistics64(host, HostVmInfo64, &info, ref count);
            if (result == MigArrayTooLarge && count > sizeof(MacOSVmStatistics) / sizeof(int))
            {
                // Newer kernels can return more words. The fields we use are in the original prefix.
                var words = new ulong[checked((int)(((ulong)count + 1) / 2))];
                fixed (ulong* buffer = words)
                {
                    result = HostStatistics64(host, HostVmInfo64, buffer, ref count);
                    info = *(MacOSVmStatistics*)buffer;
                }
            }

            if (MacOSNative.IsMachUnavailable(result))
                return null;

            MacOSNative.CheckMach(nameof(HostStatistics64), result);
            return count >= sizeof(MacOSVmStatistics) / sizeof(int) ? info : null;
        }
        finally
        {
            MacOSNative.MachPortDeallocate(task, host);
        }
    }

    private static ulong? ReadPageSize()
    {
        if (!MacOSNative.IsTranslated)
            return MacOSNative.ReadValue<ulong>("hw.pagesize");

        // hw.pagesize describes the calling task. Host statistics count kernel pages.
        var task = MacOSNative.TaskPort;
        var host = MacOSNative.MachHostSelf();
        try
        {
            var status = HostPageSize(host, out var bytes);
            if (MacOSNative.IsMachUnavailable(status))
                return null;
            MacOSNative.CheckMach(nameof(HostPageSize), status);
            return bytes;
        }
        finally
        {
            MacOSNative.MachPortDeallocate(task, host);
        }
    }

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "host_statistics64")]
    private static partial int HostStatistics64(uint host, int flavor, void* info, ref uint count);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "host_page_size")]
    private static partial int HostPageSize(uint host, out nuint size);
}

internal static class MacOSMemory
{
    public static MemoryReading Calculate(MacOSVmStatistics? stats, ulong? pageSize, ulong? total, MacOSSwapUsage? swap)
    {
        if (stats is not { } vm || pageSize is not > 0)
            return new MemoryReading(null, total, swap?.Used, swap?.Total);

        // Activity Monitor's Memory Used is App Memory + Wired Memory + Compressed.
        // XNU's internal pages are anonymous; move purgeable pages from App Memory to Cached Files.
        // https://support.apple.com/guide/activity-monitor/view-memory-usage-actmntr1004/mac
        // https://github.com/apple-oss-distributions/xnu/blob/main/osfmk/mach/vm_statistics.h
        var app = vm.Internal - Math.Min(vm.Internal, vm.Purgeable);
        var used = (app + (ulong)vm.Wired + vm.Compressor) * pageSize.Value;
        // Cached Files includes external (file-backed) pages and purgeable pages.
        var cached = ((ulong)vm.External + vm.Purgeable) * pageSize.Value;
        // Available is the rest of physical memory, including reclaimable cache.
        var available = total - Math.Min(total ?? used, used);
        // XNU includes speculative cache pages in its free count.
        var free = (vm.Free - Math.Min(vm.Free, vm.Speculative)) * pageSize.Value;
        return new MemoryReading(used, total, swap?.Used, swap?.Total, available, cached, free);
    }
}

// vm_statistics64 through revision 1 in mach/vm_statistics.h.
[StructLayout(LayoutKind.Explicit, Size = 152)]
internal struct MacOSVmStatistics
{
    [FieldOffset(0)] public uint Free;
    [FieldOffset(12)] public uint Wired;
    [FieldOffset(88)] public uint Purgeable;
    [FieldOffset(92)] public uint Speculative;
    [FieldOffset(128)] public uint Compressor;
    [FieldOffset(136)] public uint External;
    [FieldOffset(140)] public uint Internal;
}

// xsw_usage in sys/sysctl.h.
[StructLayout(LayoutKind.Explicit, Size = 32)]
internal struct MacOSSwapUsage
{
    [FieldOffset(0)] public ulong Total;
    [FieldOffset(16)] public ulong Used;
}
