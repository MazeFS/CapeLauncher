#nullable enable
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly IGamePathService _gamePathService;
    private readonly IThemeService _themeService;
    private bool _isInitializing = true;

    public int MaxSystemRamMb => _main.MaxSystemRamMb;
    public bool CanModifyFiles => !_main.IsBusy;

    public string CurrentThemeId => _themeService.CurrentThemeId;
    public IReadOnlyList<ThemeInfo> AvailableThemes => _themeService.AvailableThemes;

    [ObservableProperty] private int _allocatedRamMb;
    [ObservableProperty] private bool _closeAfterLaunch;
    [ObservableProperty] private double _userZoomScale;
    [ObservableProperty] private ThemeInfo? _selectedTheme;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _statusColor = "#A1A1AA";

    public SettingsViewModel(MainViewModel main, IGamePathService gamePathService, IThemeService themeService)
    {
        _main = main;
        _gamePathService = gamePathService;
        _themeService = themeService;

        _allocatedRamMb = main.AllocatedRamMb;
        _closeAfterLaunch = main.CloseAfterLaunch;
        _userZoomScale = main.UserZoomScale;

        _selectedTheme = themeService.AvailableThemes.FirstOrDefault(t =>
                            string.Equals(t.Id, themeService.CurrentThemeId, StringComparison.Ordinal))
                         ?? themeService.AvailableThemes.FirstOrDefault();

        themeService.ThemeChanged += OnThemeChanged;
        _isInitializing = false;
    }

    partial void OnAllocatedRamMbChanged(int value)
    {
        if (_isInitializing) return;
        _main.AllocatedRamMb = Math.Clamp(value, 1024, MaxSystemRamMb);
    }

    partial void OnCloseAfterLaunchChanged(bool value)
    {
        if (_isInitializing) return;
        _main.CloseAfterLaunch = value;
    }

    partial void OnUserZoomScaleChanged(double value)
    {
        if (_isInitializing) return;
        _main.UserZoomScale = Math.Clamp(value, 0.75, 1.45);
    }

    partial void OnSelectedThemeChanged(ThemeInfo? value)
    {
        if (_isInitializing || value == null) return;
        if (!string.Equals(value.Id, _themeService.CurrentThemeId, StringComparison.Ordinal))
            _themeService.SetTheme(value.Id);
    }

    private void OnThemeChanged(object? sender, ThemeChangedEventArgs e)
        => OnPropertyChanged(nameof(CurrentThemeId));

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
        catch (Exception ex)
        {
            Log.Catch(ex, "SettingsViewModel:ClearCache");
            StatusMessage = "Закройте запущенный Minecraft перед очисткой.";
            StatusColor = "#F87171";
        }
    }

    [RelayCommand]
    private void ReplayTutorial()
    {
        _main.CloseActiveModal();
        _main.SwitchTab(NavigationTab.Home);
        _main.HomePage.OpenTutorialCommand.Execute(null);
    }

    [RelayCommand]
    private void Close()
    {
        _main.CloseActiveModal();
    }

    protected override void OnDisposing()
    {
        _themeService.ThemeChanged -= OnThemeChanged;
        base.OnDisposing();
    }

    private static void SafeDeleteDirectory(string targetDir)
    {
        if (!Directory.Exists(targetDir)) return;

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