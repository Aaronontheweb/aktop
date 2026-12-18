using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Aktop.Readers.Windows;
using Xunit;

namespace Aktop.Tests.Windows;

public sealed class WindowsProcessSnapshotSpecs
{
    [Fact]
    public void Command_line_unicode_string_matches_the_x64_layout()
    {
        Assert.Equal(16, Marshal.SizeOf<WindowsUnicodeString>());
        Assert.Equal(0, Marshal.OffsetOf<WindowsUnicodeString>(nameof(WindowsUnicodeString.Length)).ToInt32());
        Assert.Equal(2, Marshal.OffsetOf<WindowsUnicodeString>(nameof(WindowsUnicodeString.MaximumLength)).ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<WindowsUnicodeString>(nameof(WindowsUnicodeString.Buffer)).ToInt32());
    }

    [Fact]
    public void Header_matches_the_x64_system_process_information_abi()
    {
        Assert.Equal(0x100, Marshal.SizeOf<SystemProcessInformation>());
        Assert.Equal(0x00, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.NextEntryOffset)).ToInt32());
        Assert.Equal(0x04, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.NumberOfThreads)).ToInt32());
        Assert.Equal(0x20, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.CreateTime)).ToInt32());
        Assert.Equal(0x28, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.UserTime)).ToInt32());
        Assert.Equal(0x30, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.KernelTime)).ToInt32());
        Assert.Equal(0x38, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.ImageName)).ToInt32());
        Assert.Equal(0x50, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.UniqueProcessId)).ToInt32());
        Assert.Equal(0x58, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.InheritedFromUniqueProcessId)).ToInt32());
        Assert.Equal(0x90, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.WorkingSetSize)).ToInt32());
        Assert.Equal(0xE8, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.ReadTransferCount)).ToInt32());
        Assert.Equal(0xF0, Marshal.OffsetOf<SystemProcessInformation>(nameof(SystemProcessInformation.WriteTransferCount)).ToInt32());
        Assert.Equal(0x10, Marshal.SizeOf<UnicodeString>());
        Assert.Equal(0x00, Marshal.OffsetOf<UnicodeString>(nameof(UnicodeString.Length)).ToInt32());
        Assert.Equal(0x08, Marshal.OffsetOf<UnicodeString>(nameof(UnicodeString.Buffer)).ToInt32());
    }

    [Fact]
    public void Snapshot_walks_variable_length_entries_and_copies_names_and_counters()
    {
        const ulong bufferAddress = 0x1_1234_0000;
        const int namedEntry = 0x150;
        const int systemEntry = namedEntry + 0x180;
        const int nameOffset = namedEntry + 0x150;
        const string name = "svc-é.exe";

        var buffer = new byte[systemEntry + 0x100];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, namedEntry);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(namedEntry), systemEntry - namedEntry);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(namedEntry + 0x04), 6);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(namedEntry + 0x20), 133_000_000_000_000_000);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(namedEntry + 0x28), 25);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(namedEntry + 0x30), 75);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(namedEntry + 0x38), (ushort)(name.Length * sizeof(char)));
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(namedEntry + 0x40), bufferAddress + nameOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(namedEntry + 0x50), 42);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(namedEntry + 0x58), 4);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(namedEntry + 0x90), 0x1_0000_1234);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(namedEntry + 0xE8), 0x2_0000_5678);
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(namedEntry + 0xF0), 0x3_0000_9ABC);
        Encoding.Unicode.GetBytes(name + "!", buffer.AsSpan(nameOffset));
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(systemEntry + 0x50), 4);

        var processes = WindowsProcessSnapshot.Parse(buffer, bufferAddress);
        Array.Clear(buffer);

        Assert.Collection(processes,
            process => Assert.Equal(new WindowsProcessInfo(42, 133_000_000_000_000_000, name, 6,
                TimeSpan.FromTicks(100), 0x1_0000_1234, 0x2_0000_5678, 0x3_0000_9ABC, 4), process),
            process => Assert.Equal(new WindowsProcessInfo(4, 0, "System", 0, TimeSpan.Zero, 0, 0, 0, 0), process));
    }
}
