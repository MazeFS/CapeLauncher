#nullable enable
using System;
using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using CapeLandLauncher.Services;
using CapeLandLauncher.ViewModels;
using CapeLandLauncher.ViewModels.Pages;
using CapeLandLauncher.ViewModels.Modals;

namespace CapeLandLauncher;

internal sealed class Program
{
    public static IServiceProvider Services { get; private set; } = null!;
    
    [STAThread]
    public static void Main(string[] args)
    {
        var serviceCollection = new ServiceCollection();
        ConfigureServices(serviceCollection);
        Services = serviceCollection.BuildServiceProvider();

        Log.Init();
        Log.Info("Launcher starting...");

        // Initialize Linux desktop integration
        var gamePathService = Services.GetRequiredService<IGamePathService>();
        gamePathService.EnsureLinuxDesktopIntegration();

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Singletons
        services.AddSingleton<IGamePathService, GamePathService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IModpackService, ModpackService>();
        services.AddSingleton<IAuthService>(sp =>
        {
            var gamePath = sp.GetRequiredService<IGamePathService>().GetGameFolderPath();
            return new AuthService(gamePath);
        });
        services.AddSingleton<IInstanceService>(sp =>
        {
            var gamePath = sp.GetRequiredService<IGamePathService>().GetGameFolderPath();
            var modManager = sp.GetRequiredService<IModManagerService>();
            return new InstanceService(gamePath, modManager);
        });
        services.AddSingleton<IModManagerService, ModManagerService>();
        services.AddSingleton<IVersionManifestService>(sp =>
        {
            var instanceService = sp.GetRequiredService<IInstanceService>();
            return new VersionManifestService(instanceService.SharedPath);
        });
        services.AddSingleton<IMinecraftLauncherService>(sp =>
        {
            var instanceService = sp.GetRequiredService<IInstanceService>();
            var modManager = sp.GetRequiredService<IModManagerService>();
            return new MinecraftLauncherService(instanceService.SharedPath, modManager);
        });
        services.AddSingleton<IModrinthService>(sp =>
        {
            var modManager = sp.GetRequiredService<IModManagerService>();
            return new ModrinthService(modManager);
        });

        // ViewModels
        services.AddSingleton<MainViewModel>();
        services.AddTransient<HomeViewModel>();
        services.AddTransient<ProfilesViewModel>();
        services.AddTransient<WardrobeViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient<InstanceManageViewModel>();
        services.AddTransient<CreateInstanceViewModel>();
        services.AddTransient<AccountModalViewModel>();
        services.AddTransient<ServerInfoModalViewModel>();
        services.AddTransient<ServerSetupViewModel>();
        services.AddTransient<NewsDetailModalViewModel>();
    }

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