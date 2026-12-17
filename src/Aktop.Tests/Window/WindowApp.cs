using System.Diagnostics;
using Avalonia;
using Avalonia.Headless;
using Aktop.Tests.Window;

[assembly: AvaloniaTestApplication(typeof(WindowApp))]

namespace Aktop.Tests.Window;

public static class WindowApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure(() => new App(Stopwatch.GetTimestamp()))
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
