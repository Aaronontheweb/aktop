using System.Diagnostics;
using Avalonia;

namespace Aktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var startedAt = Stopwatch.GetTimestamp();
        App? app = null;

        try
        {
            return AppBuilder.Configure(() => app = new App(startedAt)).UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            app?.StopHostAsync().GetAwaiter().GetResult();
        }
    }
}
