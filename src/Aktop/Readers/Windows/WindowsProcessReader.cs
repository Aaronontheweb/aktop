using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsProcessReader : IProcessReader
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint SnapshotProcesses = 0x00000002;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;
    private const uint StillActive = 259;
    private const int MaxPath = 260;

    private const int InvalidHandle = 6;
    private const int NoMoreFiles = 18;
    private const int PartialCopy = 299;
    private const int NoToken = 1008;
    private const int NoneMapped = 1332;

    private ThreadSnapshot? _threads;

    public unsafe ImmutableArray<int> ListProcesses()
    {
        var pids = new int[256];
        while (true)
        {
            var capacity = (uint)(pids.Length * sizeof(int));
            uint bytes;
            fixed (int* buffer = pids)
            {
                if (EnumProcesses(buffer, capacity, out bytes) == 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (WindowsError.IsUnavailable(error))
                    {
                        Volatile.Write(ref _threads, null);
                        return [];
                    }
                    throw WindowsError.Failure(nameof(EnumProcesses), error);
                }
            }

            if (bytes < capacity)
            {
                Volatile.Write(ref _threads, ReadThreadSnapshot());
                var processes = ImmutableArray.CreateBuilder<int>();
                foreach (var pid in pids.AsSpan(0, (int)(bytes / sizeof(int))))
                {
                    if (pid != 0)
                        processes.Add(pid);
                }
                return processes.ToImmutable();
            }

            pids = new int[checked(pids.Length * 2)];
        }
    }

    public unsafe ProcessReadResult ReadProcess(int pid)
    {
        var timestamp = Stopwatch.GetElapsedTime(0);
        using var process = OpenProcess(ProcessQueryLimitedInformation, 0, pid);
        if (process.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == WindowsError.InvalidParameter)
                return Gone.Instance;
            if (WindowsError.IsUnavailable(error))
                return new ProcessCounters(timestamp, null, null, null, null, null, null, null, null);
            throw WindowsError.Failure(nameof(OpenProcess), error);
        }

        if (HasExited(process))
            return Gone.Instance;

        DateTimeOffset? start = null;
        TimeSpan? cpu = null;
        if (GetProcessTimes(process, out var creation, out _, out var kernel, out var user) != 0)
        {
            start = creation.ToUtcDateTime();
            cpu = kernel.ToDuration() + user.ToDuration();
        }
        else
            CheckProcessFieldFailure(process, nameof(GetProcessTimes), Marshal.GetLastPInvokeError());

        ulong? workingSet = null;
        var memory = new ProcessMemoryCounters { Size = (uint)sizeof(ProcessMemoryCounters) };
        if (GetProcessMemoryInfo(process, ref memory, memory.Size) != 0)
            workingSet = memory.WorkingSetSize;
        else
            CheckProcessFieldFailure(process, nameof(GetProcessMemoryInfo), Marshal.GetLastPInvokeError());

        ulong? read = null, written = null;
        if (GetProcessIoCounters(process, out var io) != 0)
        {
            read = io.ReadTransferCount;
            written = io.WriteTransferCount;
        }
        else
            CheckProcessFieldFailure(process, nameof(GetProcessIoCounters), Marshal.GetLastPInvokeError());

        var name = ReadProcessName(process);
        var owner = ReadOwner(process);
        var snapshot = Volatile.Read(ref _threads);
        // A PID reused after the snapshot may still have an entry for the previous process.
        int? threadCount = start is { } started && snapshot is not null && started <= snapshot.StartedAt &&
            snapshot.Counts.TryGetValue(pid, out var count) ? count : null;

        return HasExited(process)
            ? Gone.Instance
            : new ProcessCounters(timestamp, start, name, owner, threadCount, cpu, workingSet, read, written);
    }

    private static bool HasExited(SafeProcessHandle process)
    {
        if (GetExitCodeProcess(process, out var exitCode) != 0)
            return exitCode != StillActive;

        var error = Marshal.GetLastPInvokeError();
        if (WindowsError.IsUnavailable(error))
            return false;
        throw WindowsError.Failure(nameof(GetExitCodeProcess), error);
    }

    private static void CheckProcessFieldFailure(SafeProcessHandle process, string operation, int error)
    {
        if (!WindowsError.IsUnavailable(error) &&
            error is not (WindowsError.InvalidParameter or InvalidHandle or PartialCopy or NoToken) &&
            !HasExited(process))
            throw WindowsError.Failure(operation, error);
    }

    private static unsafe ThreadSnapshot? ReadThreadSnapshot()
    {
        var beforeSnapshot = DateTimeOffset.UtcNow;
        using var snapshot = CreateToolhelp32Snapshot(SnapshotProcesses, 0);
        if (snapshot.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            if (WindowsError.IsUnavailable(error))
                return null;
            throw WindowsError.Failure(nameof(CreateToolhelp32Snapshot), error);
        }

        var counts = new Dictionary<int, int>();
        var entry = new ProcessEntry { Size = (uint)sizeof(ProcessEntry) };
        var operation = nameof(Process32First);
        var found = Process32First(snapshot, ref entry);
        while (found != 0)
        {
            counts[entry.ProcessId] = entry.ThreadCount;
            operation = nameof(Process32Next);
            found = Process32Next(snapshot, ref entry);
        }

        var end = Marshal.GetLastPInvokeError();
        if (WindowsError.IsUnavailable(end))
            return null;
        if (end != NoMoreFiles)
            throw WindowsError.Failure(operation, end);
        return new ThreadSnapshot(beforeSnapshot, counts);
    }

    private static unsafe string? ReadProcessName(SafeProcessHandle process)
    {
        Span<char> path = stackalloc char[MaxPath];
        while (true)
        {
            var length = (uint)path.Length;
            fixed (char* buffer = path)
            {
                if (QueryFullProcessImageName(process, 0, buffer, ref length) != 0)
                    return Path.GetFileName(path[..(int)length]).ToString();
            }

            var error = Marshal.GetLastPInvokeError();
            if (error != WindowsError.InsufficientBuffer)
            {
                CheckProcessFieldFailure(process, nameof(QueryFullProcessImageName), error);
                return null;
            }
            path = new char[checked(path.Length * 2)];
        }
    }

    private static unsafe string? ReadOwner(SafeProcessHandle process)
    {
        var opened = OpenProcessToken(process, TokenQuery, out var token);
        using (token)
        {
            if (opened == 0)
            {
                CheckProcessFieldFailure(process, nameof(OpenProcessToken), Marshal.GetLastPInvokeError());
                return null;
            }

            if (GetTokenInformation(token, TokenUserClass, null, 0, out var needed) == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != WindowsError.InsufficientBuffer)
                {
                    CheckProcessFieldFailure(process, nameof(GetTokenInformation), error);
                    return null;
                }
            }

            var information = new byte[needed];
            fixed (byte* buffer = information)
            {
                if (GetTokenInformation(token, TokenUserClass, buffer, needed, out _) != 0)
                    return LookupOwner(((TokenUser*)buffer)->Sid);

                CheckProcessFieldFailure(process, nameof(GetTokenInformation), Marshal.GetLastPInvokeError());
                return null;
            }
        }
    }

    private static unsafe string? LookupOwner(nint sid)
    {
        Span<char> name = stackalloc char[256];
        Span<char> domain = stackalloc char[256];
        while (true)
        {
            var nameLength = (uint)name.Length;
            var domainLength = (uint)domain.Length;
            fixed (char* nameBuffer = name, domainBuffer = domain)
            {
                if (LookupAccountSid(null, sid, nameBuffer, ref nameLength,
                        domainBuffer, ref domainLength, out _) != 0)
                {
                    var account = new string(nameBuffer);
                    return *domainBuffer == '\0' ? account : $@"{new string(domainBuffer)}\{account}";
                }
            }

            var error = Marshal.GetLastPInvokeError();
            if (WindowsError.IsUnavailable(error) || error == NoneMapped)
                return null;
            if (error != WindowsError.InsufficientBuffer || (nameLength <= name.Length && domainLength <= domain.Length))
                throw WindowsError.Failure(nameof(LookupAccountSid), error);
            if (nameLength > name.Length)
                name = new char[nameLength];
            if (domainLength > domain.Length)
                domain = new char[domainLength];
        }
    }

    private sealed record ThreadSnapshot(DateTimeOffset StartedAt, Dictionary<int, int> Counts);

    // PROCESSENTRY32W
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public int ProcessId;
        public nuint DefaultHeapId;
        public uint ModuleId;
        public int ThreadCount;
        public uint ParentProcessId;
        public int BasePriority;
        public uint Flags;
        public fixed ushort Executable[MaxPath];
    }

    // PROCESS_MEMORY_COUNTERS
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
    }

    // IO_COUNTERS
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    // TOKEN_USER contains one SID_AND_ATTRIBUTES.
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenUser
    {
        public nint Sid;
        public uint Attributes;
    }

    [LibraryImport("psapi.dll", SetLastError = true)]
    private static unsafe partial int EnumProcesses(int* processIds, uint size, out uint bytesReturned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, int inheritHandle, int pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetProcessTimes(SafeProcessHandle process, out WindowsFileTime creation,
        out WindowsFileTime exit, out WindowsFileTime kernel, out WindowsFileTime user);

    [LibraryImport("psapi.dll", SetLastError = true)]
    private static partial int GetProcessMemoryInfo(SafeProcessHandle process, ref ProcessMemoryCounters counters, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetProcessIoCounters(SafeProcessHandle process, out IoCounters counters);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    private static unsafe partial int QueryFullProcessImageName(SafeProcessHandle process, uint flags,
        char* name, ref uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    private static partial int Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [LibraryImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    private static partial int Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static unsafe partial int GetTokenInformation(SafeAccessTokenHandle token, int informationClass,
        byte* buffer, uint size, out uint needed);

    [LibraryImport("advapi32.dll", EntryPoint = "LookupAccountSidW", SetLastError = true)]
    private static unsafe partial int LookupAccountSid(char* system, nint sid, char* name, ref uint nameSize,
        char* domain, ref uint domainSize, out int use);
}

// FILETIME stores 100-nanosecond ticks as two DWORDs.
[StructLayout(LayoutKind.Sequential)]
internal readonly struct WindowsFileTime(uint low, uint high)
{
    public readonly uint Low = low;
    public readonly uint High = high;

    private long Ticks => ((long)High << 32) | Low;
    public TimeSpan ToDuration() => TimeSpan.FromTicks(Ticks);
    public DateTimeOffset ToUtcDateTime() => new(DateTime.FromFileTimeUtc(Ticks));
}
