using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;

namespace Aktop.Readers.Windows;

internal readonly record struct WindowsProcessInfo(
    int Pid, long CreateTime, string? Name, int ThreadCount, TimeSpan CpuTime,
    ulong WorkingSetSize, ulong ReadBytes, ulong WrittenBytes, int ParentPid);

internal static class WindowsProcessSnapshot
{
    // The name addresses refer to the original native buffer, even if the bytes have been copied.
    public static ImmutableArray<WindowsProcessInfo> Parse(ReadOnlySpan<byte> buffer, ulong bufferAddress)
    {
        var processes = ImmutableArray.CreateBuilder<WindowsProcessInfo>();
        var remaining = buffer;
        while (true)
        {
            if (!MemoryMarshal.TryRead<SystemProcessInformation>(remaining, out var entry))
                throw new InvalidOperationException("Truncated SYSTEM_PROCESS_INFORMATION entry.");

            if (entry.UniqueProcessId != 0)
            {
                var name = ReadImageName(buffer, bufferAddress, entry.ImageName);
                if (entry.UniqueProcessId == 4)
                    name ??= "System";

                processes.Add(new WindowsProcessInfo(checked((int)entry.UniqueProcessId), entry.CreateTime, name,
                    checked((int)entry.NumberOfThreads), TimeSpan.FromTicks(checked(entry.KernelTime + entry.UserTime)),
                    entry.WorkingSetSize, entry.ReadTransferCount, entry.WriteTransferCount,
                    checked((int)entry.InheritedFromUniqueProcessId)));
            }

            if (entry.NextEntryOffset == 0)
                return processes.ToImmutable();
            if (entry.NextEntryOffset < SystemProcessInformation.Size || entry.NextEntryOffset > remaining.Length)
                throw new InvalidOperationException("Invalid SYSTEM_PROCESS_INFORMATION next entry offset.");

            remaining = remaining[(int)entry.NextEntryOffset..];
        }
    }

    private static string? ReadImageName(ReadOnlySpan<byte> buffer, ulong bufferAddress, UnicodeString name)
    {
        if (name.Buffer == 0 || name.Length == 0)
            return null;

        var offset = name.Buffer - bufferAddress;
        if (name.Buffer < bufferAddress || offset > (ulong)buffer.Length ||
            offset + name.Length > (ulong)buffer.Length || name.Length % sizeof(char) != 0)
            throw new InvalidOperationException("Invalid SYSTEM_PROCESS_INFORMATION image name.");

        return Encoding.Unicode.GetString(buffer.Slice((int)offset, name.Length));
    }
}

// x64 SYSTEM_PROCESS_INFORMATION header. Thread records and name data follow the header.
[StructLayout(LayoutKind.Explicit, Size = Size)]
internal struct SystemProcessInformation
{
    public const int Size = 0x100;

    [FieldOffset(0x00)] public uint NextEntryOffset;
    [FieldOffset(0x04)] public uint NumberOfThreads;
    [FieldOffset(0x20)] public long CreateTime;
    [FieldOffset(0x28)] public long UserTime;
    [FieldOffset(0x30)] public long KernelTime;
    [FieldOffset(0x38)] public UnicodeString ImageName;
    [FieldOffset(0x50)] public ulong UniqueProcessId;
    [FieldOffset(0x58)] public ulong InheritedFromUniqueProcessId;
    [FieldOffset(0x90)] public ulong WorkingSetSize;
    [FieldOffset(0xE8)] public ulong ReadTransferCount;
    [FieldOffset(0xF0)] public ulong WriteTransferCount;
}

[StructLayout(LayoutKind.Explicit, Size = 0x10)]
internal struct UnicodeString
{
    [FieldOffset(0x00)] public ushort Length;
    [FieldOffset(0x08)] public ulong Buffer;
}
