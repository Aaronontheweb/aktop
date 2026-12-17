using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aktop.Readers.Windows;

[SupportedOSPlatform("windows")]
internal static class WindowsError
{
    // WinError.h
    public const int AccessDenied = 5;
    public const int NotSupported = 50;
    public const int InvalidParameter = 87;
    public const int InsufficientBuffer = 122;
    public const int PrivilegeNotHeld = 1314;

    public static bool IsUnavailable(int error) => error is AccessDenied or PrivilegeNotHeld or NotSupported;

    public static Win32Exception Failure(string operation, int? error = null)
    {
        var code = error ?? Marshal.GetLastPInvokeError();
        return new Win32Exception(code, $"{operation} failed. {Marshal.GetPInvokeErrorMessage(code)}");
    }
}
