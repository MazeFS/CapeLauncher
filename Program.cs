#nullable enable
using System;
using Avalonia;

namespace CapeLandLauncher;

internal sealed class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new X11PlatformOptions
            {
                WmClass = "capeland-launcher"
            })
            .WithInterFont()
            .LogToTrace();
}