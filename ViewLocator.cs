#nullable enable
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using CapeLandLauncher.ViewModels;
using CapeLandLauncher.ViewModels.Modals;
using CapeLandLauncher.ViewModels.Pages;
using CapeLandLauncher.Views.Modals;
using CapeLandLauncher.Views.Pages;

namespace CapeLandLauncher;

public sealed class ViewLocator : IDataTemplate
{
    public Control? Build(object? param)
    {
        return param switch
        {
            HomeViewModel => new HomeView(),
            ProfilesViewModel => new ProfilesView(),
            WardrobeViewModel => new WardrobeView(),
            CreateInstanceViewModel => new CreateInstanceModal(),
            InstanceManageViewModel => new InstanceManageModal(),
            ServerSetupViewModel => new ServerSetupModal(),
            ServerInfoModalViewModel => new ServerInfoModal(),
            NewsDetailModalViewModel => new NewsDetailModal(),
            AccountModalViewModel => new AccountModal(),
            SettingsViewModel => new SettingsModal(),
            null => null,
            _ => new TextBlock { Text = "Not Found: " + param.GetType().Name }
        };
    }

    public bool Match(object? data) => data is ViewModelBase;
}