using System.Diagnostics;
using Avalonia;

namespace Aktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var startedAt = Stopwatch.GetTimestamp();
        return AppBuilder.Configure(() => new App(startedAt)).UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}
