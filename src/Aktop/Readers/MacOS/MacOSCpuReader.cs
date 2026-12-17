using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacOSCpuReader : ICpuReader
{
    private const int ProcessorCpuLoadInfo = 2;

    public CpuCounters Read()
    {
        var task = MacOSNative.TaskPort;
        var host = MacOSNative.MachHostSelf();
        try
        {
            var result = HostProcessorInfo(host, ProcessorCpuLoadInfo, out var cores, out var address, out var count);
            if (MacOSNative.IsMachUnavailable(result))
                return new CpuCounters(default, []);
            MacOSNative.CheckMach(nameof(HostProcessorInfo), result);
            try
            {
                if (count != (ulong)cores * (uint)(sizeof(MacOSCoreTicks) / sizeof(int)))
                    throw new InvalidOperationException($"host_processor_info returned {count} ticks for {cores} cores.");

                return MacOSCoreTicks.Aggregate(new ReadOnlySpan<MacOSCoreTicks>((void*)address, checked((int)cores)));
            }
            finally
            {
                if (address != 0)
                    VmDeallocate(task, address, (nuint)count * sizeof(int));
            }
        }
        finally
        {
            MacOSNative.MachPortDeallocate(task, host);
        }
    }

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "host_processor_info")]
    private static partial int HostProcessorInfo(uint host, int flavor, out uint cores, out nint info, out uint count);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "vm_deallocate")]
    private static partial int VmDeallocate(uint task, nint address, nuint size);
}

// processor_cpu_load_info in mach/processor_info.h, indexed by CPU_STATE_* in mach/machine.h.
[StructLayout(LayoutKind.Sequential)]
internal struct MacOSCoreTicks
{
    public uint User;
    public uint System;
    public uint Idle;
    public uint Nice;

    public static CpuCounters Aggregate(ReadOnlySpan<MacOSCoreTicks> ticks)
    {
        var cores = ImmutableArray.CreateBuilder<CoreTime>(ticks.Length);
        ulong user = 0, system = 0, idle = 0;
        foreach (var core in ticks)
        {
            var coreUser = (ulong)core.User + core.Nice;
            var busy = coreUser + core.System;
            cores.Add(new CoreTime(cores.Count.ToString(CultureInfo.InvariantCulture),
                new CpuTime(busy, busy + core.Idle, coreUser, core.System)));
            user += coreUser;
            system += core.System;
            idle += core.Idle;
        }
        return new CpuCounters(new CpuTime(user + system, user + system + idle, user, system), cores.MoveToImmutable());
    }
}
