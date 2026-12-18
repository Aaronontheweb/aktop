using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsProcessReader : IProcessReader
{
    private const int SystemProcessInformationClass = 5;
    private const int ProcessCommandLineInformationClass = 60;
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);
    private const int StatusBufferOverflow = unchecked((int)0x80000005);
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int StatusAccessDenied = unchecked((int)0xC0000022);
    private const int StatusPrivilegeNotHeld = unchecked((int)0xC0000061);
    private const int StatusNotSupported = unchecked((int)0xC00000BB);
    private const int BufferHeadroom = 64 * 1024;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenUserClass = 1;

    private const int InvalidHandle = 6;
    private const int PartialCopy = 299;
    private const int NoToken = 1008;
    private const int NoneMapped = 1332;

    private static readonly TimeSpan SnapshotMaxAge = TimeSpan.FromMilliseconds(500);

    private readonly Lock _refreshLock = new();
    private byte[] _buffer = new byte[BufferHeadroom];
    private Snapshot? _snapshot;

    public ImmutableArray<int> ListProcesses() => GetSnapshot().Processes.Keys.ToImmutableArray();

    public ProcessReadResult ReadProcess(int pid, bool includeIdentity = false)
    {
        var snapshot = GetSnapshot();
        if (!snapshot.Processes.TryGetValue(pid, out var entry))
            return Gone.Instance;

        var info = entry.Info;
        return new ProcessCounters(snapshot.Timestamp, new DateTimeOffset(DateTime.FromFileTimeUtc(info.CreateTime)),
            info.Name, includeIdentity ? entry.Owner.Value : null, info.ThreadCount, info.CpuTime, info.WorkingSetSize,
            info.ReadBytes, info.WrittenBytes,
            includeIdentity ? ReadCommandLine(pid, info.CreateTime) : null, info.ParentPid);
    }

    private Snapshot GetSnapshot()
    {
        var snapshot = Volatile.Read(ref _snapshot);
        if (IsFresh(snapshot))
            return snapshot;

        lock (_refreshLock)
        {
            snapshot = _snapshot;
            if (IsFresh(snapshot))
                return snapshot;

            var processes = ReadSystemProcesses();
            var timestamp = Stopwatch.GetElapsedTime(0);
            var entries = ImmutableDictionary.CreateBuilder<int, ProcessEntry>();
            foreach (var info in processes)
            {
                // Reuse the owner lookup only while this process identity survives across snapshots.
                var owner = snapshot is not null && snapshot.Processes.TryGetValue(info.Pid, out var previous) &&
                    previous.Info.CreateTime == info.CreateTime
                    ? previous.Owner
                    : new Lazy<string?>(() => ReadOwner(info.Pid, info.CreateTime), LazyThreadSafetyMode.PublicationOnly);
                entries.Add(info.Pid, new ProcessEntry(info, owner));
            }

            var refreshed = new Snapshot(timestamp, entries.ToImmutable());
            Volatile.Write(ref _snapshot, refreshed);
            return refreshed;
        }
    }

    private static bool IsFresh([NotNullWhen(true)] Snapshot? snapshot) =>
        snapshot is not null && Stopwatch.GetElapsedTime(0) - snapshot.Timestamp < SnapshotMaxAge;

    private unsafe ImmutableArray<WindowsProcessInfo> ReadSystemProcesses()
    {
        if (IntPtr.Size != 8)
            throw new PlatformNotSupportedException("The Windows process reader requires a 64-bit process.");

        while (true)
        {
            uint bytes;
            fixed (byte* buffer = _buffer)
            {
                var status = NtQuerySystemInformation(SystemProcessInformationClass, buffer, (uint)_buffer.Length, out bytes);
                if (status is StatusAccessDenied or StatusPrivilegeNotHeld or StatusNotSupported)
                    return [];
                if (status >= 0)
                    return WindowsProcessSnapshot.Parse(_buffer.AsSpan(0, checked((int)bytes)), (ulong)buffer);
                if (status != StatusInfoLengthMismatch)
                    throw new InvalidOperationException($"NtQuerySystemInformation failed with NTSTATUS 0x{status:X8}.");
            }

            _buffer = new byte[checked((int)Math.Max(bytes, (uint)_buffer.Length) + BufferHeadroom)];
        }
    }

    private static unsafe string? ReadCommandLine(int pid, long createTime)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, 0, pid);
        if (process.IsInvalid ||
            GetProcessTimes(process, out var creation, out _, out _, out _) == 0 ||
            creation.Ticks != createTime)
            return null;

        var status = NtQueryInformationProcess(process, ProcessCommandLineInformationClass, null, 0, out var needed);
        while ((status is StatusInfoLengthMismatch or StatusBufferTooSmall or StatusBufferOverflow) &&
               needed >= sizeof(WindowsUnicodeString))
        {
            var bytes = new byte[needed];
            fixed (byte* buffer = bytes)
            {
                status = NtQueryInformationProcess(process, ProcessCommandLineInformationClass, buffer, needed, out needed);
                if (status >= 0 && needed >= sizeof(WindowsUnicodeString) && needed <= bytes.Length)
                    return ((WindowsUnicodeString*)buffer)->Read(buffer, needed);
            }

            if (needed <= bytes.Length)
                break;
        }
        return null;
    }

    private static string? ReadOwner(int pid, long createTime)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, 0, pid);
        if (process.IsInvalid)
        {
            CheckOwnerFailure(nameof(OpenProcess), Marshal.GetLastPInvokeError());
            return null;
        }

        // The PID may have been reused between the snapshot and OpenProcess.
        if (GetProcessTimes(process, out var creation, out _, out _, out _) == 0)
        {
            CheckOwnerFailure(nameof(GetProcessTimes), Marshal.GetLastPInvokeError());
            return null;
        }

        return creation.Ticks == createTime ? ReadOwner(process) : null;
    }

    private static void CheckOwnerFailure(string operation, int error)
    {
        if (!WindowsError.IsUnavailable(error) &&
            error is not (WindowsError.InvalidParameter or InvalidHandle or PartialCopy or NoToken))
            throw WindowsError.Failure(operation, error);
    }

    private static unsafe string? ReadOwner(SafeProcessHandle process)
    {
        var opened = OpenProcessToken(process, TokenQuery, out var token);
        using (token)
        {
            if (opened == 0)
            {
                CheckOwnerFailure(nameof(OpenProcessToken), Marshal.GetLastPInvokeError());
                return null;
            }

            if (GetTokenInformation(token, TokenUserClass, null, 0, out var needed) == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != WindowsError.InsufficientBuffer)
                {
                    CheckOwnerFailure(nameof(GetTokenInformation), error);
                    return null;
                }
            }

            var information = new byte[needed];
            fixed (byte* buffer = information)
            {
                if (GetTokenInformation(token, TokenUserClass, buffer, needed, out _) != 0)
                    return LookupOwner(((TokenUser*)buffer)->Sid);

                CheckOwnerFailure(nameof(GetTokenInformation), Marshal.GetLastPInvokeError());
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

    private sealed record Snapshot(TimeSpan Timestamp, ImmutableDictionary<int, ProcessEntry> Processes);
    private sealed record ProcessEntry(WindowsProcessInfo Info, Lazy<string?> Owner);

    // TOKEN_USER contains one SID_AND_ATTRIBUTES.
    [StructLayout(LayoutKind.Sequential)]
    private struct TokenUser
    {
        public nint Sid;
        public uint Attributes;
    }

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQuerySystemInformation(int informationClass, byte* buffer, uint size,
        out uint bytesReturned);

    [LibraryImport("ntdll.dll")]
    private static unsafe partial int NtQueryInformationProcess(SafeProcessHandle process, int informationClass,
        byte* buffer, uint size, out uint bytesReturned);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, int inheritHandle, int pid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int GetProcessTimes(SafeProcessHandle process, out WindowsFileTime creation,
        out WindowsFileTime exit, out WindowsFileTime kernel, out WindowsFileTime user);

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

    public long Ticks => ((long)High << 32) | Low;
}

// UNICODE_STRING contains byte lengths and a pointer into the query buffer.
[StructLayout(LayoutKind.Sequential)]
internal readonly unsafe struct WindowsUnicodeString
{
    public readonly ushort Length;
    public readonly ushort MaximumLength;
    public readonly nint Buffer;

    public string? Read(byte* start, uint size)
    {
        var offset = (byte*)Buffer - start;
        return Length > 0 && Length <= MaximumLength && Length % sizeof(char) == 0 &&
            offset >= sizeof(WindowsUnicodeString) && offset <= size && Length <= size - offset
            ? new string((char*)Buffer, 0, Length / sizeof(char))
            : null;
    }
}
