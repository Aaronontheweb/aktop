using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal sealed unsafe partial class MacOSVolumeReader : IVolumeReader
{
    private const int MountNoWait = 2; // MNT_NOWAIT
    // Intel exports both statfs ABIs. The SDK selects the INODE64 symbol for this struct.
    // Rosetta uses the Intel symbols as well.
    private static bool UsesInode64Symbol => RuntimeInformation.ProcessArchitecture == Architecture.X64;

    public ImmutableArray<string> ListVolumes()
    {
        var count = GetMounts(null, 0);
        if (count < 0)
            return EmptyMountList(Marshal.GetLastPInvokeError());

        var capacity = checked(count + 8);
        while (true)
        {
            var mounts = new MacOSFileSystem[capacity];
            fixed (MacOSFileSystem* buffer = mounts)
            {
                count = GetMounts(buffer, checked(capacity * sizeof(MacOSFileSystem)));
                if (count < 0)
                    return EmptyMountList(Marshal.GetLastPInvokeError());
            }
            if (count < capacity)
            {
                var volumes = ImmutableArray.CreateBuilder<string>(count);
                foreach (ref readonly var mount in mounts.AsSpan(0, count))
                {
                    var path = mount.ReadMountPoint();
                    if (MacOSMount.ShouldInclude(path, mount.Flags, mount.ReadSource()))
                        volumes.Add(path);
                }
                return volumes.ToImmutable();
            }
            capacity = checked(capacity * 2);
        }
    }

    private static ImmutableArray<string> EmptyMountList(int error) =>
        MacOSNative.IsMissing(error) || MacOSNative.IsDenied(error)
            ? []
            : throw MacOSNative.Failure(nameof(GetMounts), error);

    private static int GetMounts(MacOSFileSystem* buffer, int size) =>
        UsesInode64Symbol ? GetFsStatInode64(buffer, size, MountNoWait) : GetFsStat(buffer, size, MountNoWait);

    public VolumeReadResult ReadVolume(string id)
    {
        var result = UsesInode64Symbol ? StatFsInode64(id, out var mount) : StatFs(id, out mount);
        if (result != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (MacOSNative.IsMissing(error) || error is 6 or 19 or 20 or 70) // ENXIO, ENODEV, ENOTDIR, ESTALE
                return Gone.Instance;
            if (MacOSNative.IsDenied(error))
                return new VolumeCounters(Stopwatch.GetElapsedTime(0), null, id, null, null, null, null, null);
            throw MacOSNative.Failure($"statfs {id}", error);
        }

        // When a volume unmounts, statfs can succeed on the filesystem containing its mount directory.
        var source = mount.ReadSource();
        if (mount.ReadMountPoint() != id || !MacOSMount.ShouldInclude(id, mount.Flags, source))
            return Gone.Instance;

        var total = mount.Blocks * mount.BlockSize;
        var used = (mount.Blocks - Math.Min(mount.Blocks, mount.FreeBlocks)) * mount.BlockSize;
        var wholeDisk = MacOSMount.WholeDiskName(source);
        var (read, written) = wholeDisk is not null ? MacOSDiskIo.Read(wholeDisk) : default;
        return new VolumeCounters(Stopwatch.GetElapsedTime(0), mount.FileSystemId.ToString("X16", CultureInfo.InvariantCulture),
            id, used, total, read, written, null);
    }

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "getfsstat", SetLastError = true)]
    private static partial int GetFsStat(MacOSFileSystem* buffer, int size, int flags);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "getfsstat$INODE64", SetLastError = true)]
    private static partial int GetFsStatInode64(MacOSFileSystem* buffer, int size, int flags);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "statfs", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StatFs(string path, out MacOSFileSystem info);

    [LibraryImport(MacOSNative.LibSystem, EntryPoint = "statfs$INODE64", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StatFsInode64(string path, out MacOSFileSystem info);
}

internal static class MacOSMount
{
    private const uint ReadOnly = 0x00000001; // MNT_RDONLY
    private const uint Local = 0x00001000; // MNT_LOCAL
    private const uint DontBrowse = 0x00100000; // MNT_DONTBROWSE
    private const uint Snapshot = 0x40000000; // MNT_SNAPSHOT
    private const string UpdateSnapshot = "com.apple.os.update-";

    public static bool ShouldInclude(string path, uint flags, string source)
    {
        if ((flags & Local) == 0)
            return false;
        if (path == "/")
            return true;

        var systemSnapshot = (flags & ReadOnly) != 0 &&
            (source.StartsWith(UpdateSnapshot, StringComparison.Ordinal) ||
             ((flags & Snapshot) != 0 && path.StartsWith("/System/Volumes/Update/", StringComparison.Ordinal)));
        return (flags & DontBrowse) == 0 && !systemSnapshot;
    }

    public static string? WholeDiskName(string source)
    {
        // Some macOS releases prefix the root snapshot device with its APFS snapshot name.
        var device = source.AsSpan((source.LastIndexOf('@') + 1)..);
        if (!device.StartsWith("/dev/disk", StringComparison.Ordinal))
            return null;

        var suffix = device[9..];
        var diskDigits = suffix.IndexOfAnyExceptInRange('0', '9');
        if (diskDigits == 0 || suffix.IsEmpty)
            return null;
        if (diskDigits < 0)
            return device[5..].ToString();

        // A snapshot node can have two s<number> suffixes, e.g. disk3s1s1.
        var slices = suffix[(diskDigits + 1)..];
        if (suffix[diskDigits] != 's')
            return null;
        foreach (var range in slices.Split('s'))
        {
            var slice = slices[range];
            if (slice.IsEmpty || slice.ContainsAnyExceptInRange('0', '9'))
                return null;
        }
        return device.Slice(5, 4 + diskDigits).ToString();
    }
}

// 64-bit inode statfs in sys/mount.h, with the two f_fsid words read together.
[StructLayout(LayoutKind.Explicit, Size = 2168)]
internal unsafe struct MacOSFileSystem
{
    public const int MountNameSize = 1024;

    [FieldOffset(0)] public uint BlockSize;
    [FieldOffset(8)] public ulong Blocks;
    [FieldOffset(16)] public ulong FreeBlocks;
    [FieldOffset(48)] public ulong FileSystemId;
    [FieldOffset(64)] public uint Flags;
    [FieldOffset(88)] public fixed byte MountPoint[MountNameSize];
    [FieldOffset(1112)] public fixed byte Source[MountNameSize];

    public readonly string ReadMountPoint()
    {
        fixed (byte* bytes = MountPoint)
            return MacOSUtf8.ReadString(new ReadOnlySpan<byte>(bytes, MountNameSize));
    }

    public readonly string ReadSource()
    {
        fixed (byte* bytes = Source)
            return MacOSUtf8.ReadString(new ReadOnlySpan<byte>(bytes, MountNameSize));
    }
}
