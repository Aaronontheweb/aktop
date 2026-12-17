using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Aktop.Readers.Linux;

internal sealed partial class LinuxVolumeReader : IVolumeReader
{
    private const string MountTable = "/proc/self/mountinfo";
    private const string BlockDevices = "/sys/dev/block";

    public ImmutableArray<string> ListVolumes() =>
        [.. MountInfo.Parse(LinuxFiles.ReadOptional(MountTable) ?? "").Select(mount => mount.Point)];

    public VolumeReadResult ReadVolume(string id)
    {
        var text = LinuxFiles.ReadOptional(MountTable);
        if (text is null)
            return new VolumeCounters(Stopwatch.GetElapsedTime(0), null, id, null, null, null, null, null);

        var mount = MountInfo.Parse(text).FirstOrDefault(mount => mount.Point == id);
        if (mount is null)
            return Gone.Instance;

        ulong? total = null, used = null;
        if (IntPtr.Size == 8)
        {
            if (StatVfs(id, out var space) == 0)
            {
                total = space.Blocks * space.FragmentSize;
                used = (space.Blocks - space.FreeBlocks) * space.FragmentSize;
            }
            else
            {
                var error = Marshal.GetLastPInvokeError();
                switch (error)
                {
                    case 2: // ENOENT
                    case 6: // ENXIO
                    case 19: // ENODEV
                    case 20: // ENOTDIR
                    case 116: // ESTALE
                    case 123: // ENOMEDIUM
                        return Gone.Instance;
                    case 1: // EPERM
                    case 13: // EACCES
                        break;
                    default:
                        throw new Win32Exception(error, $"statvfs failed for '{id}' (errno {error}).");
                }
            }
        }

        string? stats;
        try
        {
            stats = LinuxFiles.ReadUnlessDenied($"{BlockDevices}/{mount.Device}/stat");
        }
        catch (IOException error) when (error.HResult is 6 or 19) // ENXIO or ENODEV
        {
            return Gone.Instance;
        }
        catch (IOException error) when (LinuxFiles.IsMissing(error))
        {
            if (Directory.Exists(BlockDevices) && !Directory.Exists($"{BlockDevices}/{mount.Device}"))
                return Gone.Instance;

            stats = null;
        }

        var (read, written, busy) = BlockStat.Parse(stats);
        return new VolumeCounters(Stopwatch.GetElapsedTime(0), mount.Device, id, used, total, read, written, busy);
    }

    [LibraryImport("libc", EntryPoint = "statvfs", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int StatVfs(string path, out FileSystemStats stats);

    // statvfs layout for 64-bit Linux. Reserve the full native struct for the write by libc.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct FileSystemStats
    {
        public ulong BlockSize;
        public ulong FragmentSize;
        public ulong Blocks;
        public ulong FreeBlocks;
        public ulong AvailableBlocks;
        public ulong Files;
        public ulong FreeFiles;
        public ulong AvailableFiles;
        public ulong FileSystemId;
        public ulong Flags;
        public ulong NameMax;
        public fixed int Reserved[6];
    }
}
