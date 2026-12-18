using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal sealed partial class WindowsVolumeReader : IVolumeReader
{
    private const uint DriveFixed = 3;
    private const uint FileShareRead = 1;
    private const uint FileShareWrite = 2;
    private const uint OpenExisting = 3;
    private const uint IoctlDiskPerformance = 0x00070020;
    private const int MaxPath = 260;

    private const int InvalidFunction = 1;
    private const int FileNotFound = 2;
    private const int PathNotFound = 3;
    private const int InvalidHandle = 6;
    private const int InvalidDrive = 15;
    private const int NotReady = 21;
    private const int SharingViolation = 32;
    private const int DeviceDoesNotExist = 55;
    private const int NoSuchDevice = 433;
    private const int UnrecognizedVolume = 1005;
    private const int NoMediaInDrive = 1112;
    private const int DeviceNotConnected = 1167;

    public ImmutableArray<string> ListVolumes()
    {
        var drives = GetLogicalDrives();
        if (drives == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (WindowsError.IsUnavailable(error))
                return [];
            throw WindowsError.Failure(nameof(GetLogicalDrives), error);
        }

        var volumes = ImmutableArray.CreateBuilder<string>();
        for (var index = 0; index < 26; index++)
        {
            if ((drives & (1u << index)) == 0)
                continue;

            var root = $@"{(char)('A' + index)}:\";
            if (GetDriveType(root) == DriveFixed)
                volumes.Add(root);
        }
        return volumes.ToImmutable();
    }

    public unsafe VolumeReadResult ReadVolume(string id)
    {
        if (GetDriveType(id) != DriveFixed)
            return Gone.Instance;

        // Both APIs return NUL-terminated names.
        var buffer = stackalloc char[MaxPath + 1];
        string? instanceId = null, label = null;
        ulong? total = null, used = null;

        if (GetVolumeNameForVolumeMountPoint(id, buffer, MaxPath + 1) != 0)
            instanceId = new string(buffer);
        else if (VolumeWentAway(nameof(GetVolumeNameForVolumeMountPoint)))
            return Gone.Instance;

        if (GetVolumeInformation(id, buffer, MaxPath + 1, null, null, null, null, 0) != 0)
            label = *buffer == '\0' ? null : new string(buffer);
        else if (VolumeWentAway(nameof(GetVolumeInformation)))
            return Gone.Instance;

        if (GetDiskFreeSpaceEx(id, out var availableBytes, out var totalBytes, null) != 0)
        {
            // Both values use the caller's view of the volume, including any quota.
            total = totalBytes;
            used = totalBytes - availableBytes;
        }
        else if (VolumeWentAway(nameof(GetDiskFreeSpaceEx)))
            return Gone.Instance;

        var (read, written, idle) = ReadIo(id);
        var timestamp = Stopwatch.GetElapsedTime(0);
        if (GetDriveType(id) != DriveFixed)
            return Gone.Instance;

        // Keep the monotonic sample time. The sampler subtracts the idle delta from the elapsed interval.
        return new VolumeCounters(timestamp, instanceId, label, used, total, read, written, null, idle);
    }

    private static bool VolumeWentAway(string operation)
    {
        var error = Marshal.GetLastPInvokeError();
        if (IsMissing(error))
            return true;
        if (WindowsError.IsUnavailable(error) || error is SharingViolation or UnrecognizedVolume)
            return false;
        throw WindowsError.Failure(operation, error);
    }

    private static bool IsMissing(int error) =>
        error is FileNotFound or PathNotFound or InvalidDrive or NotReady or DeviceDoesNotExist
            or NoSuchDevice or NoMediaInDrive or DeviceNotConnected;

    private static unsafe (ulong? Read, ulong? Written, TimeSpan? Idle) ReadIo(string root)
    {
        using var volume = CreateFile($@"\\.\{root.TrimEnd('\\')}", 0, FileShareRead | FileShareWrite,
            0, OpenExisting, 0, 0);
        if (volume.IsInvalid)
        {
            CheckIoFailure(nameof(CreateFile));
            return (null, null, null);
        }

        if (DeviceIoControl(volume, IoctlDiskPerformance, 0, 0, out var performance,
                (uint)sizeof(DiskPerformance), out var bytes, 0) == 0)
        {
            CheckIoFailure(nameof(DeviceIoControl));
            return (null, null, null);
        }
        if (bytes < sizeof(DiskPerformance))
            throw new InvalidOperationException($"Unexpected disk performance information length: {bytes}.");

        return ((ulong)performance.BytesRead, (ulong)performance.BytesWritten,
            performance.IdleTime >= 0 ? TimeSpan.FromTicks(performance.IdleTime) : null);
    }

    private static void CheckIoFailure(string operation)
    {
        var error = Marshal.GetLastPInvokeError();
        if (!WindowsError.IsUnavailable(error) && !IsMissing(error) &&
            error is not (InvalidFunction or InvalidHandle or WindowsError.InvalidParameter or SharingViolation or UnrecognizedVolume))
            throw WindowsError.Failure(operation, error);
    }

    // DISK_PERFORMANCE
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct DiskPerformance
    {
        public long BytesRead;
        public long BytesWritten;
        public long ReadTime;
        public long WriteTime;
        public long IdleTime;
        public uint ReadCount;
        public uint WriteCount;
        public uint QueueDepth;
        public uint SplitCount;
        public long QueryTime;
        public uint StorageDeviceNumber;
        public fixed ushort StorageManagerName[8];
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint GetLogicalDrives();

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveType(string root);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW",
        StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial int GetVolumeNameForVolumeMountPoint(string root, char* name, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeInformationW",
        StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial int GetVolumeInformation(string root, char* label, uint size,
        uint* serial, uint* maxComponentLength, uint* flags, char* fileSystem, uint fileSystemSize);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW",
        StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static unsafe partial int GetDiskFreeSpaceEx(string root, out ulong freeBytesAvailable,
        out ulong totalBytes, ulong* totalFreeBytes);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
        uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial int DeviceIoControl(SafeFileHandle device, uint code, nint input, uint inputSize,
        out DiskPerformance output, uint outputSize, out uint bytesReturned, nint overlapped);
}
