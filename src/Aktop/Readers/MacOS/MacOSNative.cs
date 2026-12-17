using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Aktop.Readers.MacOS;

[SupportedOSPlatform("macos")]
internal static unsafe partial class MacOSNative
{
    public const string LibSystem = "/usr/lib/libSystem.dylib";

    public const int NoMemory = 12; // ENOMEM
    public const int Range = 34; // ERANGE

    public static bool IsDenied(int error) => error is 1 or 13; // EPERM, EACCES
    public static bool IsMissing(int error) => error is 2 or 3; // ENOENT, ESRCH

    public static Win32Exception Failure(string operation, int error) =>
        new(error, $"{operation} failed (errno {error}).");

    public static bool IsTranslated => Translated.Value;
    public static uint TaskPort => SelfTask.Value;

    private static readonly Lazy<bool> Translated = new(() => ReadValue<int>("sysctl.proc_translated") == 1);
    private static readonly Lazy<uint> SelfTask = new(ReadTaskPort);

    private static uint ReadTaskPort()
    {
        // The SDK's mach_task_self() macro reads this cached port. The legacy
        // function of the same name returns a new send right on every call.
        var library = NativeLibrary.Load(LibSystem);
        try
        {
            return *(uint*)NativeLibrary.GetExport(library, "mach_task_self_");
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    public static T? ReadValue<T>(string name) where T : unmanaged
    {
        T value = default;
        nuint size = (nuint)sizeof(T);
        if (SysctlByName(name, &value, ref size, null, 0) != 0)
        {
            CheckOptionalSysctl(name);
            return null;
        }

        return size == (nuint)sizeof(T)
            ? value
            : throw new InvalidOperationException($"Unexpected size for sysctl {name}: {size} bytes.");
    }

    public static string? ReadString(string name)
    {
        nuint size = 0;
        if (SysctlByName(name, null, ref size, null, 0) != 0)
        {
            CheckOptionalSysctl(name);
            return null;
        }

        var bytes = new byte[checked((int)size)];
        fixed (byte* buffer = bytes)
        {
            if (SysctlByName(name, buffer, ref size, null, 0) != 0)
            {
                CheckOptionalSysctl(name);
                return null;
            }
        }
        return MacOSUtf8.ReadString(bytes.AsSpan(0, checked((int)size)));
    }

    private static void CheckOptionalSysctl(string name)
    {
        var error = Marshal.GetLastPInvokeError();
        if (!IsMissing(error) && !IsDenied(error))
            throw Failure($"sysctl {name}", error);
    }

    public static void CheckMach(string operation, int status)
    {
        if (status != 0)
            throw new InvalidOperationException($"{operation} failed (Mach status {status}).");
    }

    // KERN_PROTECTION_FAILURE, KERN_NO_ACCESS, KERN_NOT_SUPPORTED.
    public static bool IsMachUnavailable(int status) => status is 2 or 8 or 46;

    [LibraryImport(LibSystem, EntryPoint = "sysctlbyname", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int SysctlByName(string name, void* value, ref nuint size, void* newValue, nuint newSize);

    [LibraryImport(LibSystem, EntryPoint = "sysctl", SetLastError = true)]
    public static partial int Sysctl(int* mib, uint mibLength, void* value, ref nuint size, void* newValue, nuint newSize);

    [LibraryImport(LibSystem, EntryPoint = "mach_host_self")]
    public static partial uint MachHostSelf();

    [LibraryImport(LibSystem, EntryPoint = "mach_port_deallocate")]
    public static partial int MachPortDeallocate(uint task, uint port);
}

internal static class MacOSUtf8
{
    public static string ReadString(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? bytes : bytes[..end]);
    }
}
