using System.Diagnostics;
using Avalonia;

namespace Aktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--check"])
            return Check.Run();

        var startedAt = Stopwatch.GetTimestamp();
        return AppBuilder.Configure(() => new App(startedAt))
            .With(new X11PlatformOptions { UseRetainedFramebuffer = true })
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);
    }
}
