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
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 1. Показываем круглую заставку при запуске
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();

            // Задержка 1.2 секунды для показа круглого окна
            await Task.Delay(1200);

            // 2. Открываем главное окно и закрываем заставку
            var mainWin = new MainWindow();
            desktop.MainWindow = mainWin;
            mainWin.Show();
            splash.Close();
        }

        base.OnFrameworkInitializationCompleted();
    }
}