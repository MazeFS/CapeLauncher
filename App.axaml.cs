#nullable enable
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CapeLandLauncher.Services;
using CapeLandLauncher.Views;

namespace CapeLandLauncher;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            GamePathService.EnsureLinuxDesktopIntegration();

            var mainWin = new MainWindow();
            desktop.MainWindow = mainWin;
            mainWin.Show();
        }
    }
}