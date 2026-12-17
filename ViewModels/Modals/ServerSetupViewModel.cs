#nullable enable
using CapeLandLauncher.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class ServerSetupViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly InstanceConfig _instance;

    [ObservableProperty] private bool _includeVisualMods;
    [ObservableProperty] private bool _includeShaders;
    [ObservableProperty] private bool _includeResourcePacks;
    [ObservableProperty] private bool _includeEmotes;

    public ServerSetupViewModel(MainViewModel main, InstanceConfig instance)
    {
        _main = main;
        _instance = instance;

        _includeVisualMods = instance.IncludeVisualMods;
        _includeShaders = instance.IncludeShaders;
        _includeResourcePacks = instance.IncludeResourcePacks;
        _includeEmotes = instance.IncludeEmotes;
    }

    [RelayCommand]
    private void ConfirmAndPlay()
    {
        _instance.IncludeVisualMods = IncludeVisualMods;
        _instance.IncludeShaders = IncludeShaders;
        _instance.IncludeResourcePacks = IncludeResourcePacks;
        _instance.IncludeEmotes = IncludeEmotes;
        _instance.IsSetupCompleted = true;

        _main.InstanceService.SaveInstance(_instance);
        _main.RefreshActiveInstanceUi();
        _main.CloseActiveModal();

        _ = _main.PlayInstanceAsync(_instance);
    }

    [RelayCommand]
    private void Cancel()
    {
        _main.CloseActiveModal();
    }
}