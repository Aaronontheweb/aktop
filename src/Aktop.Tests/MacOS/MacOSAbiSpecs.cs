using System.Runtime.InteropServices;
using Aktop.Readers.MacOS;
using Xunit;

namespace Aktop.Tests.MacOS;

public sealed class MacOSAbiSpecs
{
    // Sizes and offsets checked against the macOS 15.2 SDK with clang targeting arm64-apple-macos15
    // and x86_64-apple-macos15. Both targets use the same layouts.
    [Fact]
    public void Host_and_memory_layouts_match_the_Darwin_sdk()
    {
        Layout<MacOSTimeval>(16, (nameof(MacOSTimeval.Seconds), 0), (nameof(MacOSTimeval.Microseconds), 8));
        Layout<MacOSCoreTicks>(16, (nameof(MacOSCoreTicks.User), 0), (nameof(MacOSCoreTicks.System), 4),
            (nameof(MacOSCoreTicks.Idle), 8), (nameof(MacOSCoreTicks.Nice), 12));
        Layout<MacOSVmStatistics>(152, (nameof(MacOSVmStatistics.Free), 0), (nameof(MacOSVmStatistics.Wired), 12),
            (nameof(MacOSVmStatistics.Purgeable), 88), (nameof(MacOSVmStatistics.Speculative), 92),
            (nameof(MacOSVmStatistics.Compressor), 128), (nameof(MacOSVmStatistics.External), 136),
            (nameof(MacOSVmStatistics.Internal), 140));
        Layout<MacOSSwapUsage>(32, (nameof(MacOSSwapUsage.Total), 0), (nameof(MacOSSwapUsage.Used), 16));
    }

    [Fact]
    public void File_system_and_route_layouts_match_the_Darwin_sdk()
    {
        Layout<MacOSFileSystem>(2168, (nameof(MacOSFileSystem.BlockSize), 0), (nameof(MacOSFileSystem.Blocks), 8),
            (nameof(MacOSFileSystem.FreeBlocks), 16), (nameof(MacOSFileSystem.FileSystemId), 48),
            (nameof(MacOSFileSystem.Flags), 64), ("MountPoint", 88), ("Source", 1112));
        Assert.Equal(1024, MacOSFileSystem.MountNameSize);
        Assert.Equal(160, MacOSInterfaceList.InterfaceHeaderSize);
        Assert.Equal(32, MacOSInterfaceList.DataOffset);
    }

    [Fact]
    public void Process_and_owner_layouts_match_the_Darwin_sdk()
    {
        Assert.Equal(648, MacOSProcessIdentity.Size);
        Layout<MacOSTaskInfo>(96, (nameof(MacOSTaskInfo.ResidentBytes), 8), (nameof(MacOSTaskInfo.UserTime), 16),
            (nameof(MacOSTaskInfo.SystemTime), 24), (nameof(MacOSTaskInfo.ThreadCount), 84));
        Layout<MacOSResourceUsage>(160, (nameof(MacOSResourceUsage.ReadBytes), 144), (nameof(MacOSResourceUsage.WrittenBytes), 152));
        Layout<MacOSPasswd>(72, (nameof(MacOSPasswd.Name), 0));
        Layout<MacOSTimebase>(8, (nameof(MacOSTimebase.Numerator), 0), (nameof(MacOSTimebase.Denominator), 4));
    }

    private static void Layout<T>(int size, params (string Field, int Offset)[] fields) where T : unmanaged
    {
        Assert.Equal(size, Marshal.SizeOf<T>());
        foreach (var (field, offset) in fields)
            Assert.Equal(offset, Marshal.OffsetOf<T>(field).ToInt32());
    }
}
