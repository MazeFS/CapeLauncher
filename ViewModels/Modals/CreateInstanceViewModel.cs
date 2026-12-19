#nullable enable
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class SavedIconOptionViewModel : ObservableObject
{
    public string FileName { get; }
    public Bitmap? Preview { get; }

    [ObservableProperty] private bool _isSelected;

    public SavedIconOptionViewModel(string fullPath)
    {
        FileName = Path.GetFileName(fullPath);
        try
        {
            using var fs = File.OpenRead(fullPath);
            Preview = new Bitmap(fs);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "SavedIconOption:LoadPreview");
        }
    }

    public void Dispose() => Preview?.Dispose();
}

public sealed partial class CreateInstanceViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly List<McVersionEntry> _allMcVersions = new();
    private CancellationTokenSource? _loaderCts;
    private byte[]? _customIconBytes;
    private string? _selectedSavedIconFileName;

    public ObservableCollection<McVersionEntry> FilteredVersions { get; } = new();
    public ObservableCollection<LoaderVersionEntry> LoaderVersions { get; } = new();
    public ObservableCollection<string> ExistingGroups { get; } = new();
    public ObservableCollection<SavedIconOptionViewModel> SavedIcons { get; } = new();

    [ObservableProperty] private string _instanceName = string.Empty;
    [ObservableProperty] private string _groupName = "Мои сборки";
    [ObservableProperty] private string _versionSearchQuery = string.Empty;
    [ObservableProperty] private bool _showSnapshots;
    [ObservableProperty] private McVersionEntry? _selectedMcVersion;
    [ObservableProperty] private ModLoaderType _selectedLoaderType = ModLoaderType.Fabric;
    [ObservableProperty] private LoaderVersionEntry? _selectedLoaderVersion;
    [ObservableProperty] private bool _enableCapeLandSkins = true;
    [ObservableProperty] private bool _openModsAfterCreate;

    [ObservableProperty] private Bitmap? _customIconPreview;
    [ObservableProperty] private bool _hasCustomIcon;
    [ObservableProperty] private bool _hasSavedIcons;
    [ObservableProperty] private bool _isLoadingVersions;
    [ObservableProperty] private bool _isLoadingLoaders;
    [ObservableProperty] private string _errorText = string.Empty;

    public bool IsVanillaSelected
    {
        get => SelectedLoaderType == ModLoaderType.Vanilla;
        set { if (value) SelectedLoaderType = ModLoaderType.Vanilla; }
    }

    public bool IsFabricSelected
    {
        get => SelectedLoaderType == ModLoaderType.Fabric;
        set { if (value) SelectedLoaderType = ModLoaderType.Fabric; }
    }

    public bool IsQuiltSelected
    {
        get => SelectedLoaderType == ModLoaderType.Quilt;
        set { if (value) SelectedLoaderType = ModLoaderType.Quilt; }
    }

    public bool IsNeoForgeSelected
    {
        get => SelectedLoaderType == ModLoaderType.NeoForge;
        set { if (value) SelectedLoaderType = ModLoaderType.NeoForge; }
    }

    public bool IsForgeSelected
    {
        get => SelectedLoaderType == ModLoaderType.Forge;
        set { if (value) SelectedLoaderType = ModLoaderType.Forge; }
    }

    public bool HasModLoader => SelectedLoaderType != ModLoaderType.Vanilla;

    public CreateInstanceViewModel(MainViewModel main)
    {
        _main = main;
        LoadExistingGroups();
        LoadSavedIcons();
        _ = LoadMinecraftVersionsAsync(forceRefresh: false);
    }

    partial void OnShowSnapshotsChanged(bool value) => _ = LoadMinecraftVersionsAsync(forceRefresh: false);
    partial void OnVersionSearchQueryChanged(string value) => ApplyVersionFilter();

    partial void OnSelectedMcVersionChanged(McVersionEntry? value)
    {
        if (value != null && HasModLoader)
        {
            _ = LoadLoaderVersionsAsync(SelectedLoaderType, value.Id);
        }
    }

    partial void OnSelectedLoaderTypeChanged(ModLoaderType value)
    {
        OnPropertyChanged(nameof(IsVanillaSelected));
        OnPropertyChanged(nameof(IsFabricSelected));
        OnPropertyChanged(nameof(IsQuiltSelected));
        OnPropertyChanged(nameof(IsNeoForgeSelected));
        OnPropertyChanged(nameof(IsForgeSelected));
        OnPropertyChanged(nameof(HasModLoader));

        if (value != ModLoaderType.Vanilla && SelectedMcVersion != null)
        {
            _ = LoadLoaderVersionsAsync(value, SelectedMcVersion.Id);
        }
        else
        {
            LoaderVersions.Clear();
            SelectedLoaderVersion = null;
        }
    }

    private void LoadExistingGroups()
    {
        ExistingGroups.Clear();
        foreach (string g in _main.InstanceService.GetAllGroups())
        {
            if (!string.Equals(g, "Официальные", StringComparison.OrdinalIgnoreCase))
            {
                ExistingGroups.Add(g);
            }
        }
        if (!ExistingGroups.Contains("Мои сборки", StringComparer.OrdinalIgnoreCase))
        {
            ExistingGroups.Insert(0, "Мои сборки");
        }
    }

    private void LoadSavedIcons()
    {
        ClearSavedIcons();
        foreach (string path in _main.InstanceService.GetSavedIconFiles())
        {
            var item = new SavedIconOptionViewModel(path);
            if (item.Preview != null)
                SavedIcons.Add(item);
            else
                item.Dispose();
        }
        HasSavedIcons = SavedIcons.Count > 0;
    }

    private void ClearSavedIcons()
    {
        foreach (var item in SavedIcons) item.Dispose();
        SavedIcons.Clear();
        HasSavedIcons = false;
    }

    [RelayCommand]
    private void RefreshVersions() => _ = LoadMinecraftVersionsAsync(forceRefresh: true);

    private async Task LoadMinecraftVersionsAsync(bool forceRefresh)
    {
        IsLoadingVersions = true;
        ErrorText = string.Empty;

        try
        {
            List<McVersionEntry> list = await _main.VersionManifestService.GetMinecraftVersionsAsync(
                releasesOnly: !ShowSnapshots,
                forceRefresh: forceRefresh);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _allMcVersions.Clear();
                _allMcVersions.AddRange(list);
                ApplyVersionFilter();
            });
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:LoadVersions");
            await Dispatcher.UIThread.InvokeAsync(() =>
                ErrorText = "Не удалось загрузить список версий Minecraft.");
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsLoadingVersions = false);
        }
    }

    private void ApplyVersionFilter()
    {
        string prevId = SelectedMcVersion?.Id ?? string.Empty;
        string q = VersionSearchQuery.Trim();

        FilteredVersions.Clear();
        IEnumerable<McVersionEntry> source = string.IsNullOrEmpty(q)
            ? _allMcVersions
            : _allMcVersions.Where(v => v.Id.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var v in source)
        {
            FilteredVersions.Add(v);
        }

        SelectedMcVersion = FilteredVersions.FirstOrDefault(v => string.Equals(v.Id, prevId, StringComparison.OrdinalIgnoreCase))
                            ?? FilteredVersions.FirstOrDefault(v => string.Equals(v.Type, "release", StringComparison.OrdinalIgnoreCase))
                            ?? FilteredVersions.FirstOrDefault();
    }

    private async Task LoadLoaderVersionsAsync(ModLoaderType loaderType, string mcVersion)
    {
        _loaderCts?.Cancel();
        _loaderCts?.Dispose();
        _loaderCts = new CancellationTokenSource();
        CancellationToken ct = _loaderCts.Token;

        IsLoadingLoaders = true;
        try
        {
            List<LoaderVersionEntry> loaders = await _main.VersionManifestService.GetLoaderVersionsAsync(loaderType, mcVersion, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                LoaderVersions.Clear();
                foreach (var l in loaders)
                {
                    LoaderVersions.Add(l);
                }
                SelectedLoaderVersion = LoaderVersions.FirstOrDefault(l => l.IsRecommended)
                                        ?? LoaderVersions.FirstOrDefault();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:LoadLoaders");
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    LoaderVersions.Clear();
                    SelectedLoaderVersion = null;
                });
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() => IsLoadingLoaders = false);
            }
        }
    }

    public void SelectSavedIcon(SavedIconOptionViewModel option)
    {
        foreach (var item in SavedIcons) item.IsSelected = false;
        option.IsSelected = true;

        _selectedSavedIconFileName = option.FileName;
        _customIconBytes = null;

        string fullPath = Path.Combine(_main.InstanceService.IconsPath, option.FileName);
        if (File.Exists(fullPath))
        {
            using var fs = File.OpenRead(fullPath);
            var bmp = new Bitmap(fs);
            var old = CustomIconPreview;
            CustomIconPreview = bmp;
            old?.Dispose();
            HasCustomIcon = true;
        }
    }

    public void SetCustomIcon(byte[] pngBytes)
    {
        try
        {
            using var ms = new MemoryStream(pngBytes);
            var bmp = new Bitmap(ms);
            var old = CustomIconPreview;
            CustomIconPreview = bmp;
            old?.Dispose();

            _customIconBytes = pngBytes;
            _selectedSavedIconFileName = null;
            foreach (var item in SavedIcons) item.IsSelected = false;
            HasCustomIcon = true;
            ErrorText = string.Empty;
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:SetCustomIcon");
            ErrorText = "Выбранный файл не является корректным изображением.";
        }
    }

    [RelayCommand]
    private void ClearCustomIcon()
    {
        var old = CustomIconPreview;
        CustomIconPreview = null;
        old?.Dispose();
        _customIconBytes = null;
        _selectedSavedIconFileName = null;
        foreach (var item in SavedIcons) item.IsSelected = false;
        HasCustomIcon = false;
    }

    [RelayCommand]
    private void Create()
    {
        ErrorText = string.Empty;
        if (SelectedMcVersion == null)
        {
            ErrorText = "Выберите версию Minecraft.";
            return;
        }

        if (HasModLoader && SelectedLoaderVersion == null)
        {
            ErrorText = $"Для Minecraft {SelectedMcVersion.Id} не найдены сборки {SelectedLoaderType}.";
            return;
        }

        string name = string.IsNullOrWhiteSpace(InstanceName)
            ? (HasModLoader ? $"{SelectedLoaderType} {SelectedMcVersion.Id}" : $"Vanilla {SelectedMcVersion.Id}")
            : InstanceName.Trim();

        string group = string.IsNullOrWhiteSpace(GroupName) ? "Без группы" : GroupName.Trim();
        string? loaderVer = HasModLoader ? SelectedLoaderVersion?.Version : null;

        InstanceConfig created = _main.InstanceService.CreateInstance(
            name: name,
            minecraftVersion: SelectedMcVersion.Id,
            loaderType: SelectedLoaderType,
            loaderVersion: loaderVer,
            group: group,
            enableCapeLandSkins: EnableCapeLandSkins,
            iconKey: SelectedLoaderType.ToString().ToLowerInvariant(),
            customIconBytes: _customIconBytes);

        if (_customIconBytes == null && !string.IsNullOrWhiteSpace(_selectedSavedIconFileName))
        {
            _main.InstanceService.SetCustomIconFileName(created, _selectedSavedIconFileName);
        }

        _main.SelectInstance(created);
        _main.RefreshProfiles();
        Close();

        if (OpenModsAfterCreate && created.LoaderType != ModLoaderType.Vanilla)
        {
            _main.OpenInstanceManageModal(created, initialTabIndex: 2);
        }
    }

    [RelayCommand]
    private void Close()
    {
        DisposeResources();
        _main.CloseActiveModal();
    }

    protected override void OnDisposing()
    {
        DisposeResources();
        base.OnDisposing();
    }

    private void DisposeResources()
    {
        _loaderCts?.Cancel();
        _loaderCts?.Dispose();
        _loaderCts = null;
        ClearCustomIcon();
        ClearSavedIcons();
    }
}