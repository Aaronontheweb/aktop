using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacOSProcessReader : IProcessReader
{
    private const int PidTaskInfo = 4; // PROC_PIDTASKINFO
    private const int RusageInfoV2 = 2; // RUSAGE_INFO_V2

    private readonly Lazy<MacOSProcessClock> _clock = new(ReadClock);

    public ImmutableArray<int> ListProcesses()
    {
        var estimate = ListAllPids(null, 0);
        if (estimate <= 0)
            return EmptyProcessList();

        var capacity = checked(estimate + 64);
        while (true)
        {
            var buffer = new int[capacity];
            int count;
            fixed (int* pids = buffer)
            {
                count = ListAllPids(pids, checked(capacity * sizeof(int)));
                if (count <= 0)
                    return EmptyProcessList();
            }
            if (count < capacity)
            {
                var pids = ImmutableArray.CreateBuilder<int>(count);
                foreach (var pid in buffer.AsSpan(0, count))
                {
                    if (pid > 0)
                        pids.Add(pid);
                }
                return pids.ToImmutable();
            }
            capacity = checked(capacity * 2);
        }
    }

    private static ImmutableArray<int> EmptyProcessList()
    {
        var error = Marshal.GetLastPInvokeError();
        return error == 0 || MacOSNative.IsDenied(error) || MacOSNative.IsMissing(error)
            ? []
            : throw MacOSNative.Failure(nameof(ListAllPids), error);
    }

    public ProcessReadResult ReadProcess(int pid, bool includeIdentity = false)
    {
        if (pid <= 0)
            return Gone.Instance;

        Span<byte> buffer = stackalloc byte[MacOSProcessIdentity.Size];
        var identitySize = ReadIdentity(pid, buffer);
        if (identitySize == 0)
            return Gone.Instance;

        var identity = identitySize is { } length ? MacOSProcessIdentity.Parse(buffer[..length]) : (MacOSProcessIdentity?)null;

        var taskSize = ProcPidInfo(pid, PidTaskInfo, 0, out var task, sizeof(MacOSTaskInfo));
        MacOSTaskInfo? taskInfo = taskSize == sizeof(MacOSTaskInfo) ? task : null;
        if (taskInfo is null)
        {
            var error = Marshal.GetLastPInvokeError();
            if (MacOSNative.IsMissing(error))
                return Gone.Instance;
            if (!MacOSNative.IsDenied(error))
                throw MacOSNative.Failure(nameof(ProcPidInfo), error);
        }

        var usageResult = ProcPidRusage(pid, RusageInfoV2, out var usage);
        MacOSResourceUsage? io = usageResult == 0 ? usage : null;
        if (io is null)
        {
            var error = Marshal.GetLastPInvokeError();
            if (MacOSNative.IsMissing(error))
                return Gone.Instance;
            if (!MacOSNative.IsDenied(error))
                throw MacOSNative.Failure(nameof(ProcPidRusage), error);
        }

        var timestamp = Stopwatch.GetElapsedTime(0);
        var commandLine = includeIdentity && identity.HasValue ? ReadCommandLine(pid) : null;
        // A PID can be reused between sysctl and the libproc calls.
        var latestSize = ReadIdentity(pid, buffer);
        if (latestSize == 0 || (identity is { } before && latestSize is > 0 &&
            MacOSProcessIdentity.ReadStartTime(buffer[..latestSize.Value]) != before.StartTime))
            return Gone.Instance;

        var owner = includeIdentity && identity is { } process ? ReadOwner(process.Uid) : null;
        var cpuTime = taskInfo is { } times ? _clock.Value.Convert(times.UserTime, times.SystemTime) : (TimeSpan?)null;
        return new ProcessCounters(timestamp, identity?.StartTime, identity?.Name, owner,
            taskInfo?.ThreadCount, cpuTime, taskInfo?.ResidentBytes, io?.ReadBytes, io?.WrittenBytes, latestSize.HasValue ? commandLine : null,
            identity?.ParentPid);
    }

    private static string? ReadCommandLine(int pid)
    {
        int* mib = stackalloc int[] { 1, 49, pid }; // CTL_KERN, KERN_PROCARGS2
        nuint size = 0;
        if (MacOSNative.Sysctl(mib, 3, null, ref size, null, 0) != 0 || size <= sizeof(int))
            return null;

        var bytes = new byte[checked((int)size)];
        fixed (byte* data = bytes)
        {
            // Darwin can report a denied or exited process as EINVAL.
            if (MacOSNative.Sysctl(mib, 3, data, ref size, null, 0) != 0)
                return null;
        }
        return MacOSProcessArguments.Parse(bytes.AsSpan(0, checked((int)size)));
    }

    private static int? ReadIdentity(int pid, Span<byte> buffer)
    {
        int* mib = stackalloc int[] { 1, 14, 1, pid }; // CTL_KERN, KERN_PROC, KERN_PROC_PID
        var size = (nuint)buffer.Length;
        fixed (byte* data = buffer)
        {
            if (MacOSNative.Sysctl(mib, 4, data, ref size, null, 0) == 0)
                return checked((int)size);
        }

        var error = Marshal.GetLastPInvokeError();
        if (MacOSNative.IsMissing(error))
            return 0;
        if (MacOSNative.IsDenied(error))
            return null;
        throw MacOSNative.Failure("sysctl KERN_PROC_PID", error);
    }

    private static string? ReadOwner(uint uid)
    {
        Span<byte> scratch = stackalloc byte[1024];
        while (true)
        {
            fixed (byte* buffer = scratch)
            {
                MacOSPasswd pwd = default;
                var error = GetPwUid(uid, &pwd, buffer, (nuint)scratch.Length, out var result);
                if (error == 0)
                    return result == null || result->Name == 0
                        ? uid.ToString(CultureInfo.InvariantCulture)
                        : Marshal.PtrToStringUTF8(result->Name);

                if (MacOSNative.IsDenied(error) || MacOSNative.IsMissing(error))
                    return null;
                if (error != MacOSNative.Range)
                    throw MacOSNative.Failure(nameof(GetPwUid), error);
            }
            scratch = new byte[checked(scratch.Length * 2)];
        }
    }

    private static MacOSProcessClock ReadClock()
    {
        var translated = MacOSNative.IsTranslated;
        ulong? frequency = translated ? MacOSNative.ReadValue<ulong>("hw.tbfrequency") : null;
        MacOSNative.CheckMach(nameof(MachTimebaseInfo), MachTimebaseInfo(out var timebase));
        return new MacOSProcessClock(timebase, translated, frequency);
    }

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "proc_listallpids", SetLastError = true)]
    private static partial int ListAllPids(int* buffer, int size);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "proc_pidinfo", SetLastError = true)]
    private static partial int ProcPidInfo(int pid, int flavor, ulong arg, out MacOSTaskInfo info, int size);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "proc_pid_rusage", SetLastError = true)]
    private static partial int ProcPidRusage(int pid, int flavor, out MacOSResourceUsage usage);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "getpwuid_r")]
    private static partial int GetPwUid(uint uid, MacOSPasswd* pwd, byte* data, nuint size, out MacOSPasswd* result);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "mach_timebase_info")]
    private static partial int MachTimebaseInfo(out MacOSTimebase timebase);
}

internal static class MacOSProcessArguments
{
    public static string? Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length <= sizeof(int))
            return null;

        var argc = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        var arguments = bytes[sizeof(int)..];
        var pathEnd = arguments.IndexOf((byte)0);
        if (argc <= 0 || pathEnd < 0)
            return null;

        // The executable path is followed by NUL padding, argv, then the environment.
        arguments = arguments[(pathEnd + 1)..].TrimStart((byte)0);
        var command = new StringBuilder();
        for (var i = 0; i < argc; i++)
        {
            var end = arguments.IndexOf((byte)0);
            if (end < 0)
                return null;

            if (i > 0)
                command.Append(' ');
            command.Append(Encoding.UTF8.GetString(arguments[..end]));
            arguments = arguments[(end + 1)..];
        }
        return command.ToString();
    }
}

internal readonly record struct MacOSProcessIdentity(string Name, uint Uid, DateTimeOffset StartTime, int ParentPid)
{
    // kinfo_proc in sys/sysctl.h, extern_proc in sys/proc.h and timeval in sys/_types/_timeval.h.
    public const int Size = 648;

    public static MacOSProcessIdentity Parse(ReadOnlySpan<byte> bytes)
    {
        var start = ReadStartTime(bytes);
        var name = MacOSUtf8.ReadString(bytes.Slice(243, 17)); // kp_proc.p_comm
        var uid = BinaryPrimitives.ReadUInt32LittleEndian(bytes[392..]); // kp_eproc.e_pcred.p_ruid
        var parent = BinaryPrimitives.ReadInt32LittleEndian(bytes[560..]); // kp_eproc.e_ppid
        return new MacOSProcessIdentity(name, uid, start, parent);
    }

    public static DateTimeOffset ReadStartTime(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != Size)
            throw new FormatException($"Expected {Size} bytes for kinfo_proc, got {bytes.Length}.");

        var time = new MacOSTimeval
        {
            Seconds = BinaryPrimitives.ReadInt64LittleEndian(bytes), // kp_proc.p_starttime.tv_sec
            Microseconds = BinaryPrimitives.ReadInt32LittleEndian(bytes[8..])
        };
        return time.ToDateTime();
    }
}

internal readonly record struct MacOSProcessClock(MacOSTimebase Timebase, bool Translated, ulong? KernelFrequency)
{
    public TimeSpan? Convert(ulong user, ulong system)
    {
        var ticks = (UInt128)user + system;
        // libproc reports kernel Mach ticks even under Rosetta, where mach_timebase_info reports 1/1.
        // hw.tbfrequency still gives the native ticks per second in the translated process.
        // https://chromium.googlesource.com/external/github.com/giampaolo/psutil/+/437466875753ca2a91e70d593b1f863760c2d1b8/psutil/arch/osx/proc.c
        if (Translated)
            return KernelFrequency is > 0
                ? TimeSpan.FromTicks(checked((long)(ticks * TimeSpan.TicksPerSecond / KernelFrequency.Value)))
                : null;

        const int nanosecondsPerTimeSpanTick = 100;
        return TimeSpan.FromTicks(checked((long)(ticks * Timebase.Numerator /
            ((ulong)Timebase.Denominator * nanosecondsPerTimeSpanTick))));
    }
}

// mach/mach_time.h.
[StructLayout(LayoutKind.Sequential)]
internal struct MacOSTimebase
{
    public uint Numerator;
    public uint Denominator;
}

// proc_taskinfo in sys/proc_info.h.
[StructLayout(LayoutKind.Explicit, Size = 96)]
internal struct MacOSTaskInfo
{
    [FieldOffset(8)] public ulong ResidentBytes;
    [FieldOffset(16)] public ulong UserTime;
    [FieldOffset(24)] public ulong SystemTime;
    [FieldOffset(84)] public int ThreadCount;
}

// rusage_info_v2 in sys/resource.h.
[StructLayout(LayoutKind.Explicit, Size = 160)]
internal struct MacOSResourceUsage
{
    [FieldOffset(144)] public ulong ReadBytes;
    [FieldOffset(152)] public ulong WrittenBytes;
}

// struct passwd in pwd.h. getpwuid_r returns pointers into the caller's scratch buffer.
[StructLayout(LayoutKind.Explicit, Size = 72)]
internal struct MacOSPasswd
{
    [FieldOffset(0)] public nint Name;
}
