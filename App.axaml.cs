#nullable enable
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CapeLandLauncher.Views;

namespace CapeLandLauncher;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();

            var delayTask = Task.Delay(1100);
            var mainWin = new MainWindow();
            await delayTask;

            desktop.MainWindow = mainWin;
            mainWin.Show();
            splash.Close();
        }
    }
}