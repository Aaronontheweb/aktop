using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.Windows;

internal static partial class WindowsCpuTopology
{
    private const int RelationProcessorCore = 0;

    [SupportedOSPlatform("windows")]
    public static unsafe CpuShape Read()
    {
        uint size = 0;
        GetLogicalProcessorInformationEx(RelationProcessorCore, null, ref size);
        if (size == 0)
            return default;

        var buffer = new byte[checked((int)size)];
        fixed (byte* pointer = buffer)
        {
            return GetLogicalProcessorInformationEx(RelationProcessorCore, pointer, ref size) != 0
                ? Parse(buffer.AsSpan(0, checked((int)size))) : default;
        }
    }

    public static CpuShape Parse(ReadOnlySpan<byte> buffer)
    {
        Span<int> classes = stackalloc int[256];
        classes.Clear();
        var cores = 0;
        var highest = 0;
        while (!buffer.IsEmpty)
        {
            if (!MemoryMarshal.TryRead<CoreRecord>(buffer, out var record) ||
                record.Relationship != RelationProcessorCore || record.GroupCount == 0 ||
                record.Size < 32 + 16 * record.GroupCount || record.Size > buffer.Length)
                return default;

            classes[record.EfficiencyClass]++;
            highest = Math.Max(highest, record.EfficiencyClass);
            cores++;
            buffer = buffer[(int)record.Size..];
        }

        if (cores == 0)
            return default;
        var performance = classes[highest];
        return performance == cores ? new(cores) : new(cores, performance, cores - performance);
    }

    // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX with the fixed part of PROCESSOR_RELATIONSHIP.
    // On x64 the GroupCount at offset 30 is followed by 16 bytes per GROUP_AFFINITY.
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct CoreRecord
    {
        [FieldOffset(0)] public int Relationship;
        [FieldOffset(4)] public uint Size;
        [FieldOffset(9)] public byte EfficiencyClass;
        [FieldOffset(30)] public ushort GroupCount;
    }

    [LibraryImport("kernel32.dll")]
    private static unsafe partial int GetLogicalProcessorInformationEx(int relationship, byte* buffer, ref uint size);
}
