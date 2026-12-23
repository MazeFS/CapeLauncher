#nullable enable
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.VisualTree;
using CapeLandLauncher.ViewModels;
using CapeLandLauncher.ViewModels.Modals;
using CapeLandLauncher.ViewModels.Pages;
using CapeLandLauncher.Views.Modals;
using CapeLandLauncher.Views.Pages;

namespace CapeLandLauncher;

public sealed class ViewLocator : IDataTemplate
{
    private readonly ConditionalWeakTable<ViewModelBase, Control> _pageCache = new();

    public Control? Build(object? param)
    {
        if (param is null) return null;

        if (param is HomeViewModel or ProfilesViewModel or WardrobeViewModel)
        {
            var vm = (ViewModelBase)param;
            if (_pageCache.TryGetValue(vm, out var cached) &&
                cached.GetVisualParent() is null &&
                cached.Parent is null)
            {
                return cached;
            }

            Control page = param switch
            {
                HomeViewModel => new HomeView(),
                ProfilesViewModel => new ProfilesView(),
                _ => new WardrobeView()
            };
            _pageCache.AddOrUpdate(vm, page);
            return page;
        }

        return param switch
        {
            CreateInstanceViewModel => new CreateInstanceModal(),
            InstanceManageViewModel => new InstanceManageModal(),
            ServerSetupViewModel => new ServerSetupModal(),
            ServerInfoModalViewModel => new ServerInfoModal(),
            NewsDetailModalViewModel => new NewsDetailModal(),
            AccountModalViewModel => new AccountModal(),
            SettingsViewModel => new SettingsModal(),
            _ => new TextBlock { Text = "Not Found: " + param.GetType().Name }
        };
    }

    public bool Match(object? data) => data is ViewModelBase;
}