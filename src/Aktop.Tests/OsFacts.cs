using System.Runtime.CompilerServices;
using Xunit;

namespace Aktop.Tests;

// Live tests that read the real OS run only on that OS and show as skipped elsewhere.
public sealed class LinuxFactAttribute : FactAttribute
{
    // xunit v3 reads the test's file and line from these, for its reports.
    public LinuxFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!OperatingSystem.IsLinux())
            Skip = "Reads the real Linux /proc and /sys.";
    }
}

public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Calls Windows APIs.";
    }
}

public sealed class MacOSFactAttribute : FactAttribute
{
    public MacOSFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
        : base(sourceFilePath, sourceLineNumber)
    {
        if (!OperatingSystem.IsMacOS())
            Skip = "Calls macOS APIs.";
    }
}
