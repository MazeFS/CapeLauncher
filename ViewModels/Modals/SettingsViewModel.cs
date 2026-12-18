#nullable enable
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.IO;
using System.Threading;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly IGamePathService _gamePathService;

    public int MaxSystemRamMb => _main.MaxSystemRamMb;
    public bool CanModifyFiles => !_main.IsBusy;

    [ObservableProperty] private int _allocatedRamMb;
    [ObservableProperty] private bool _closeAfterLaunch;
    [ObservableProperty] private double _userZoomScale;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _statusColor = "#A1A1AA";

    public SettingsViewModel(MainViewModel main, IGamePathService gamePathService)
    {
        _main = main;
        _gamePathService = gamePathService;
        _allocatedRamMb = main.AllocatedRamMb;
        _closeAfterLaunch = main.CloseAfterLaunch;
        _userZoomScale = main.UserZoomScale;
    }

    partial void OnAllocatedRamMbChanged(int value) => _main.AllocatedRamMb = value;
    partial void OnCloseAfterLaunchChanged(bool value) => _main.CloseAfterLaunch = value;
    partial void OnUserZoomScaleChanged(double value) => _main.UserZoomScale = value;

    [RelayCommand]
    private void OpenRootFolder() => _gamePathService.OpenFolder(_main.GamePath);

    [RelayCommand]
    private void OpenIconsFolder() => _gamePathService.OpenFolder(_main.InstanceService.IconsPath);

    [RelayCommand]
    private void ClearCoreCache()
    {
        if (_main.IsBusy) return;

        try
        {
            string shared = _main.InstanceService.SharedPath;
            SafeDeleteDirectory(Path.Combine(shared, "versions"));
            SafeDeleteDirectory(Path.Combine(shared, "libraries"));
            SafeDeleteDirectory(Path.Combine(shared, "bin"));
            SafeDeleteDirectory(Path.Combine(shared, "managed_mods"));

            StatusMessage = "Кэш ядра и библиотек очищен (сборки и миры сохранены).";
            StatusColor = "#E4E4E7";
        }
        catch
        {
            StatusMessage = "Закройте запущенный Minecraft перед очисткой.";
            StatusColor = "#F87171";
        }
    }

    [RelayCommand]
    private void ReplayTutorial()
    {
        _main.CloseActiveModal();
        _main.SwitchTab(Models.NavigationTab.Home);
        _main.HomePage.OpenTutorialCommand.Execute(null);
    }

    [RelayCommand]
    private void Close()
    {
        _main.CloseActiveModal();
    }

    private static void SafeDeleteDirectory(string targetDir)
    {
        if (!Directory.Exists(targetDir)) return;

        // Use EnumerateFiles to avoid loading all paths into memory at once
        // Limit to 10000 files as safety measure
        int fileCount = 0;
        const int MaxFiles = 10000;
        foreach (string file in Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories))
        {
            if (fileCount++ >= MaxFiles) break;
            try { File.SetAttributes(file, FileAttributes.Normal); }
            catch (Exception ex) { Log.Catch(ex, "SafeDeleteDirectory:SetAttributes"); }
        }

        for (int i = 0; i < 3; i++)
        {
            try
            {
                Directory.Delete(targetDir, true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(150);
            }
        }
    }
}