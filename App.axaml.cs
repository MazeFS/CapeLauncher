using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CapeLandLauncher.Services;
using CapeLandLauncher.ViewModels;
using CapeLandLauncher.Views;
using Microsoft.Extensions.DependencyInjection;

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
            var gamePathService = Program.Services.GetRequiredService<IGamePathService>();
            gamePathService.EnsureLinuxDesktopIntegration();

            var themeService = Program.Services.GetRequiredService<IThemeService>();
            themeService.Initialize();

            var mainWin = new MainWindow();
            desktop.MainWindow = mainWin;
            mainWin.Show();

            if (mainWin.DataContext is MainViewModel mainVm)
            {
                _ = mainVm.InitializeAsync();
            }

            Program.Services.GetRequiredService<IIconCacheService>().StartWarmupInBackground();
        }
    }
}