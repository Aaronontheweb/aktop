using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Aktop.Readers.Linux;

namespace Aktop;

internal sealed partial record CheckAccess(string Owner, string FullAccess, bool? SecureExecution = null)
{
    public static CheckAccess Read()
    {
        if (OperatingSystem.IsWindows())
            return ReadWindows();

        if (OperatingSystem.IsLinux())
        {
            var root = LinuxEffectiveUserId() == 0;
            const nuint atSecure = 23;
            return new CheckAccess(UnixOwner(root), root ? "yes (root)" : LinuxCapabilities(), GetAuxValue(atSecure) != 0);
        }

        if (OperatingSystem.IsMacOS())
        {
            var root = MacEffectiveUserId() == 0;
            return new CheckAccess(UnixOwner(root), root ? "yes (root)" : "no");
        }

        return new CheckAccess(Environment.UserName, "no");
    }

    // Keep the comparison against the desktop user when the same check is repeated through sudo.
    private static string UnixOwner(bool root) =>
        (root ? Environment.GetEnvironmentVariable("SUDO_USER") : null) ?? Environment.UserName;

    private static string LinuxCapabilities()
    {
        const string prefix = "CapEff:";
        const ulong capSysPtrace = 1UL << 19;
        const ulong capDacReadSearch = 1UL << 2;
        var status = LinuxFiles.ReadOptional("/proc/thread-self/status");
        if (status is null)
            return "unknown (effective capabilities unavailable)";

        foreach (var line in status.AsSpan().EnumerateLines())
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal) ||
                !ulong.TryParse(line[prefix.Length..].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var caps))
                continue;

            if ((caps & capSysPtrace) == 0)
                return "no";
            return (caps & capDacReadSearch) != 0
                ? "yes (CAP_SYS_PTRACE and CAP_DAC_READ_SEARCH)"
                : "partial (CAP_SYS_PTRACE only)";
        }

        return "unknown (effective capabilities unavailable)";
    }

    [SupportedOSPlatform("windows")]
    private static CheckAccess ReadWindows()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        return new CheckAccess(identity.Name, admin ? "yes (administrator)" : "no");
    }

    [SupportedOSPlatform("windows")]
    public static void AttachParentConsole()
    {
        const int stdOutputHandle = -11;
        const uint attachParentProcess = uint.MaxValue;
        // A pipe or file inherited for stdout already has the destination requested by the caller.
        if (GetStdHandle(stdOutputHandle) is 0 or -1)
            AttachConsole(attachParentProcess);
    }

    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint LinuxEffectiveUserId();

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "geteuid")]
    private static partial uint MacEffectiveUserId();

    [LibraryImport("libc", EntryPoint = "getauxval")]
    private static partial nuint GetAuxValue(nuint type);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int stdHandle);

    [LibraryImport("kernel32.dll")]
    private static partial int AttachConsole(uint processId);
}
