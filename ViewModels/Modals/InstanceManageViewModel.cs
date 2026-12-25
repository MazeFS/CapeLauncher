using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class LocalModItemViewModel : ObservableObject
{
    private readonly InstanceManageViewModel _owner;
    public LocalModEntry Entry { get; }

    public string FileName => Entry.FileName;
    public string Title => !string.IsNullOrWhiteSpace(Entry.DisplayName) ? Entry.DisplayName : CleanModFileName(Entry.FileName);
    public string VersionText => Entry.Version ?? string.Empty;
    public bool HasVersion => !string.IsNullOrWhiteSpace(Entry.Version);
    public bool IsManaged => Entry.IsManaged;
    public string SizeText { get; }
    public bool CanModify { get; }
    public string BadgeText => Entry.IsManaged ? "CapeLand" : string.Empty;

    public bool IsShader => _owner.InstalledContentType == ModrinthProjectType.Shader;
    public bool IsResourcePack => _owner.InstalledContentType == ModrinthProjectType.ResourcePack;
    public bool IsMod => _owner.InstalledContentType == ModrinthProjectType.Mod;

    [ObservableProperty] private Bitmap? _icon;
    [ObservableProperty] private bool _isEnabled;

    public LocalModItemViewModel(LocalModEntry entry, bool isOfficialServer, InstanceManageViewModel owner)
    {
        Entry = entry;
        _owner = owner;
        _isEnabled = entry.IsEnabled;
        CanModify = !(isOfficialServer && entry.IsManaged);
        SizeText = entry.SizeBytes >= 1024 * 1024
            ? $"{entry.SizeBytes / (1024.0 * 1024.0):0.0} МБ"
            : $"{Math.Max(1, entry.SizeBytes / 1024)} КБ";

        if (entry.IconBytes != null && entry.IconBytes.Length > 0)
        {
            try
            {
                using var ms = new MemoryStream(entry.IconBytes);
                _icon = Bitmap.DecodeToWidth(ms, 64);
            }
            catch { }
        }
    }

    public void DisposeIcon()
    {
        var old = Icon;
        Icon = null;
        old?.Dispose();
    }

    private static string CleanModFileName(string fileName)
    {
        string raw = Path.GetFileNameWithoutExtension(fileName);
        if (raw.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            raw = Path.GetFileNameWithoutExtension(raw);
        return raw;
    }

    [RelayCommand]
    private void Toggle() => _owner.ToggleMod(this);

    [RelayCommand]
    private void Delete() => _owner.DeleteMod(this);
}

public sealed partial class ModrinthHitViewModel : ObservableObject
{
    private readonly InstanceManageViewModel _owner;
    public ModrinthSearchResult Hit { get; }

    public string Title => Hit.Title;
    public string Author => Hit.Author;
    public string Description => Hit.Description;
    public string DownloadsText { get; }

    [ObservableProperty] private Bitmap? _thumbnail;
    [ObservableProperty] private bool _isInstalling;
    [ObservableProperty] private bool _isInstalled;

    public ModrinthHitViewModel(ModrinthSearchResult hit, bool isAlreadyInstalled, InstanceManageViewModel owner)
    {
        Hit = hit;
        _owner = owner;
        _isInstalled = isAlreadyInstalled;

        DownloadsText = hit.Downloads >= 1_000_000
            ? $"{hit.Downloads / 1_000_000.0:0.0}M"
            : hit.Downloads >= 1_000
                ? $"{hit.Downloads / 1_000.0:0.0}K"
                : hit.Downloads.ToString();
    }

    public void DisposeThumbnail()
    {
        var old = Thumbnail;
        Thumbnail = null;
        old?.Dispose();
    }

    [RelayCommand]
    private void Install() => _ = _owner.InstallModrinthHitAsync(this);
}

public sealed partial class WorldItemViewModel : ObservableObject
{
    private readonly InstanceManageViewModel _owner;
    private readonly IGamePathService _gamePathService;
    public LocalWorldEntry Entry { get; }

    public string FolderName => Entry.FolderName;
    public string SizeText { get; }
    public string LastModifiedText { get; }

    public WorldItemViewModel(LocalWorldEntry entry, InstanceManageViewModel owner, IGamePathService gamePathService)
    {
        Entry = entry;
        _owner = owner;
        _gamePathService = gamePathService;
        SizeText = entry.SizeBytes >= 1024 * 1024
            ? $"{entry.SizeBytes / (1024.0 * 1024.0):0.0} МБ"
            : $"{Math.Max(1, entry.SizeBytes / 1024)} КБ";
        LastModifiedText = entry.LastModified.ToString("dd.MM.yyyy HH:mm");
    }

    [RelayCommand]
    private void OpenFolder() => _gamePathService.OpenFolder(Entry.FullPath);

    [RelayCommand]
    private void Delete() => _owner.DeleteWorld(this);
}

public sealed partial class InstanceManageViewModel : ViewModelBase
{
    private static readonly Regex VersionSuffixRegex = new(
        @"[-_+](?:mc|fabric|quilt|neoforge|forge|v)?[-_+.a-z]*\d.*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _thumbHttpClient;
    private const int PageSize = 20;

    private readonly MainViewModel _main;
    private readonly IGamePathService _gamePathService;
    private CancellationTokenSource? _modalCts = new();
    private CancellationTokenSource? _modSearchCts;
    private CancellationTokenSource? _loaderCts;
    private int _currentOffset;
    private bool _hasMoreResults = true;
    private readonly ObservableCollection<LocalModItemViewModel> _allInstalledMods = new();
    private readonly HashSet<string> _iconResolveAttempted = new(StringComparer.OrdinalIgnoreCase);

    public InstanceConfig Instance { get; }
    public bool IsOfficialServer => Instance.IsOfficialServer;
    public bool IsCustomInstance => !Instance.IsOfficialServer;
    public int MaxSystemRamMb => _main.MaxSystemRamMb;

    public ObservableCollection<LocalModItemViewModel> InstalledMods { get; } = new();
    public ObservableCollection<ModrinthHitViewModel> ModrinthResults { get; } = new();
    public ObservableCollection<WorldItemViewModel> InstalledWorlds { get; } = new();
    public ObservableCollection<LoaderVersionEntry> AvailableLoaderVersions { get; } = new();
    public ObservableCollection<SavedIconOptionViewModel> SavedIcons { get; } = new();

    [ObservableProperty] private int _selectedTabIndex;
    [ObservableProperty] private string _instanceName;
    [ObservableProperty] private string _groupName;
    [ObservableProperty] private bool _isPinned;
    [ObservableProperty] private bool _isHidden;
    [ObservableProperty] private bool _enableCapeLandSkins;
    [ObservableProperty] private bool _useCustomRam;
    [ObservableProperty] private int _customRamMb;
    [ObservableProperty] private string _extraJvmArgs;

    [ObservableProperty] private bool _includeVisualMods;
    [ObservableProperty] private bool _includeShaders;
    [ObservableProperty] private bool _includeResourcePacks;
    [ObservableProperty] private bool _includeEmotes;

    [ObservableProperty] private ModLoaderType _loaderType;
    [ObservableProperty] private LoaderVersionEntry? _selectedLoaderVersion;
    [ObservableProperty] private bool _isLoadingLoaders;
    [ObservableProperty] private bool _isReinstallingCore;
    [ObservableProperty] private bool _isExporting;

    [ObservableProperty] private bool _isModrinthPanelOpen;
    [ObservableProperty] private ModrinthProjectType _modrinthType = ModrinthProjectType.Mod;
    [ObservableProperty] private ModrinthProjectType _installedContentType = ModrinthProjectType.Mod;

    public bool IsInstalledModType => InstalledContentType == ModrinthProjectType.Mod;
    public bool IsInstalledResourcePackType => InstalledContentType == ModrinthProjectType.ResourcePack;
    public bool IsInstalledShaderType => InstalledContentType == ModrinthProjectType.Shader;

    public string ContentFolderButtonTooltip => InstalledContentType switch
    {
        ModrinthProjectType.ResourcePack => "Папка resourcepacks",
        ModrinthProjectType.Shader => "Папка shaderpacks",
        _ => "Папка mods"
    };

    public string InstalledSearchWatermark => InstalledContentType switch
    {
        ModrinthProjectType.ResourcePack => "Поиск ресурс-паков...",
        ModrinthProjectType.Shader => "Поиск шейдеров...",
        _ => "Поиск установленных модов..."
    };

    partial void OnInstalledContentTypeChanged(ModrinthProjectType value)
    {
        OnPropertyChanged(nameof(IsInstalledModType));
        OnPropertyChanged(nameof(IsInstalledResourcePackType));
        OnPropertyChanged(nameof(IsInstalledShaderType));
        OnPropertyChanged(nameof(ContentFolderButtonTooltip));
        OnPropertyChanged(nameof(InstalledSearchWatermark));
        _ = RefreshModsAsync();
    }

    [RelayCommand] private void SetInstalledModType() => InstalledContentType = ModrinthProjectType.Mod;
    [RelayCommand] private void SetInstalledResourcePackType() => InstalledContentType = ModrinthProjectType.ResourcePack;
    [RelayCommand] private void SetInstalledShaderType() => InstalledContentType = ModrinthProjectType.Shader;
    [ObservableProperty] private string _modrinthQuery = string.Empty;
    [ObservableProperty] private string _installedModsSearchQuery = string.Empty;
    [ObservableProperty] private bool _isSearchingModrinth;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _isLoadingLogs;

    [ObservableProperty] private Bitmap? _iconPreview;
    [ObservableProperty] private bool _hasSavedIcons;
    [ObservableProperty] private string _logContent = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private string _statusColor = "#A1A1AA";
    [ObservableProperty] private bool _isStatusError;
    [ObservableProperty] private bool _isStatusSuccess;

    public bool IsGeneralTab => SelectedTabIndex == 0;
    public bool IsVersionTab => SelectedTabIndex == 1;
    public bool IsModsTab => SelectedTabIndex == 2;
    public bool IsWorldsTab => SelectedTabIndex == 3;
    public bool IsLogsTab => SelectedTabIndex == 4;

    public bool IsVanillaSelected
    {
        get => LoaderType == ModLoaderType.Vanilla;
        set { if (value) LoaderType = ModLoaderType.Vanilla; }
    }

    public bool IsFabricSelected
    {
        get => LoaderType == ModLoaderType.Fabric;
        set { if (value) LoaderType = ModLoaderType.Fabric; }
    }

    public bool IsQuiltSelected
    {
        get => LoaderType == ModLoaderType.Quilt;
        set { if (value) LoaderType = ModLoaderType.Quilt; }
    }

    public bool IsNeoForgeSelected
    {
        get => LoaderType == ModLoaderType.NeoForge;
        set { if (value) LoaderType = ModLoaderType.NeoForge; }
    }

    public bool IsForgeSelected
    {
        get => LoaderType == ModLoaderType.Forge;
        set { if (value) LoaderType = ModLoaderType.Forge; }
    }

    public bool HasModLoader => LoaderType != ModLoaderType.Vanilla;

    public bool CanUseFabric => VersionManifestService.IsLoaderSupported(ModLoaderType.Fabric, Instance.MinecraftVersion);
    public bool CanUseQuilt => VersionManifestService.IsLoaderSupported(ModLoaderType.Quilt, Instance.MinecraftVersion);
    public bool CanUseNeoForge => VersionManifestService.IsLoaderSupported(ModLoaderType.NeoForge, Instance.MinecraftVersion);
    public bool CanUseForge => VersionManifestService.IsLoaderSupported(ModLoaderType.Forge, Instance.MinecraftVersion);

    public bool IsModrinthModType => ModrinthType == ModrinthProjectType.Mod;
    public bool IsModrinthResourcePackType => ModrinthType == ModrinthProjectType.ResourcePack;
    public bool IsModrinthShaderType => ModrinthType == ModrinthProjectType.Shader;

    public string ModToggleText => IsModrinthPanelOpen ? "Назад к установленным" : "Добавить моды / паки";

    public InstanceManageViewModel(MainViewModel main, InstanceConfig instance, int initialTabIndex = 0, IGamePathService? gamePathService = null)
    {
        _main = main;
        _gamePathService = gamePathService ?? Program.Services.GetRequiredService<IGamePathService>();
        Instance = instance;

        _thumbHttpClient = HttpClientPool.Shared;

        _instanceName = instance.Name;
        _groupName = instance.Group;
        _isPinned = instance.IsPinned;
        _isHidden = instance.IsHidden;
        _enableCapeLandSkins = instance.EnableCapeLandSkins;
        _useCustomRam = instance.CustomRamMb.HasValue;
        _customRamMb = instance.CustomRamMb ?? main.AllocatedRamMb;
        _extraJvmArgs = instance.ExtraJvmArgs ?? string.Empty;

        _includeVisualMods = instance.IncludeVisualMods;
        _includeShaders = instance.IncludeShaders;
        _includeResourcePacks = instance.IncludeResourcePacks;
        _includeEmotes = instance.IncludeEmotes;
        _loaderType = instance.LoaderType;

        _selectedTabIndex = Math.Clamp(initialTabIndex, 0, 4);
        if (_selectedTabIndex == 2 && !instance.IsOfficialServer && instance.LoaderType != ModLoaderType.Vanilla)
        {
            _isModrinthPanelOpen = true;
        }

        LoadIconPreview();
        _ = LoadSavedIconsAsync();

        if (IsVersionTab && HasModLoader) _ = LoadLoaderVersionsAsync();
        if (IsModsTab) _ = RefreshModsAsync();
        if (IsWorldsTab) _ = RefreshWorldsAsync();
        if (IsLogsTab) _ = LoadLogsAsync();
        if (IsModrinthPanelOpen) _ = SearchModrinthAsync();
    }

    private void ApplyInstalledModsFilter()
    {
        string q = (InstalledModsSearchQuery ?? string.Empty).Trim();
        InstalledMods.Clear();

        var matches = string.IsNullOrEmpty(q)
            ? _allInstalledMods
            : _allInstalledMods.Where(m =>
                m.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.FileName.Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var m in matches)
            InstalledMods.Add(m);
    }

    partial void OnInstalledModsSearchQueryChanged(string value) => ApplyInstalledModsFilter();

    partial void OnStatusColorChanged(string value)
    {
        IsStatusError = string.Equals(value, "#F87171", StringComparison.OrdinalIgnoreCase);
        IsStatusSuccess = string.Equals(value, "#E4E4E7", StringComparison.OrdinalIgnoreCase);
    }

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsGeneralTab));
        OnPropertyChanged(nameof(IsVersionTab));
        OnPropertyChanged(nameof(IsModsTab));
        OnPropertyChanged(nameof(IsWorldsTab));
        OnPropertyChanged(nameof(IsLogsTab));

        if (IsVersionTab && HasModLoader && AvailableLoaderVersions.Count == 0)
            _ = LoadLoaderVersionsAsync();
        if (IsModsTab && InstalledMods.Count == 0)
            _ = RefreshModsAsync();
        if (IsWorldsTab && InstalledWorlds.Count == 0)
            _ = RefreshWorldsAsync();
        if (IsLogsTab)
            _ = LoadLogsAsync();
    }

    partial void OnIsModrinthPanelOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ModToggleText));
    }

    partial void OnLoaderTypeChanged(ModLoaderType value)
    {
        OnPropertyChanged(nameof(IsVanillaSelected));
        OnPropertyChanged(nameof(IsFabricSelected));
        OnPropertyChanged(nameof(IsQuiltSelected));
        OnPropertyChanged(nameof(IsNeoForgeSelected));
        OnPropertyChanged(nameof(IsForgeSelected));
        OnPropertyChanged(nameof(HasModLoader));

        if (value != ModLoaderType.Vanilla)
            _ = LoadLoaderVersionsAsync();
        else
        {
            AvailableLoaderVersions.Clear();
            SelectedLoaderVersion = null;
        }
    }
    public async Task ExportToMrpackAsync(string outputPath)
    {
        if (IsExporting) return;
        CancellationToken ct = _modalCts?.Token ?? new CancellationToken(true);
        IsExporting = true;
        StatusMessage = "Подготовка экспорта .mrpack...";
        StatusColor = "#A1A1AA";

        try
        {
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                Dispatcher.UIThread.Post(() => StatusMessage = p.Status);
            });

            await _main.ModpackService.ExportToMrpackAsync(
                Instance,
                outputPath,
                includeResourcePacks: true,
                includeShaderPacks: true,
                progress: progress,
                cancellationToken: ct);

            StatusMessage = $"Сборка сохранена: {Path.GetFileName(outputPath)}";
            StatusColor = "#E4E4E7";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InstanceManageViewModel:ExportToMrpack");
            StatusMessage = ex.Message;
            StatusColor = "#F87171";
        }
        finally
        {
            IsExporting = false;
        }
    }
    partial void OnModrinthTypeChanged(ModrinthProjectType value)
    {
        OnPropertyChanged(nameof(IsModrinthModType));
        OnPropertyChanged(nameof(IsModrinthResourcePackType));
        OnPropertyChanged(nameof(IsModrinthShaderType));
        _ = SearchModrinthAsync();
    }

    [RelayCommand]
    private void ToggleModrinthPanel()
    {
        IsModrinthPanelOpen = !IsModrinthPanelOpen;
        if (IsModrinthPanelOpen && ModrinthResults.Count == 0)
        {
            _ = SearchModrinthAsync();
        }
    }

    [RelayCommand]
    private void SetModrinthModType() => ModrinthType = ModrinthProjectType.Mod;

    [RelayCommand]
    private void SetModrinthResourcePackType() => ModrinthType = ModrinthProjectType.ResourcePack;

    [RelayCommand]
    private void SetModrinthShaderType() => ModrinthType = ModrinthProjectType.Shader;

    private void LoadIconPreview()
    {
        Bitmap? next = null;
        try
        {
            using var stream = _main.InstanceService.OpenInstanceIconStream(Instance);
            if (stream != null)
                next = Bitmap.DecodeToWidth(stream, 128);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InstanceManageViewModel:LoadIcon");
            next?.Dispose();
            next = null;
        }

        var old = IconPreview;
        IconPreview = next;
        old?.Dispose();
    }

    private async Task LoadSavedIconsAsync()
    {
        CancellationToken ct = _modalCts?.Token ?? new CancellationToken(true);
        if (ct.IsCancellationRequested) return;

        var built = await Task.Run(() =>
        {
            var list = new List<SavedIconOptionViewModel>();

            foreach (Uri assetUri in _main.InstanceService.GetBuiltInIconAssets())
            {
                if (ct.IsCancellationRequested) break;
                var item = new SavedIconOptionViewModel(assetUri);
                if (item.Preview != null)
                {
                    item.IsSelected = string.IsNullOrEmpty(Instance.CustomIconPath) &&
                                      string.Equals(Instance.IconKey, $"preset:{item.FileName}", StringComparison.OrdinalIgnoreCase);
                    list.Add(item);
                }
                else
                {
                    item.Dispose();
                }
            }

            foreach (string path in _main.InstanceService.GetSavedIconFiles())
            {
                if (ct.IsCancellationRequested) break;
                var item = new SavedIconOptionViewModel(path);
                if (item.Preview != null)
                {
                    item.IsSelected = string.Equals(item.FileName, Instance.CustomIconPath, StringComparison.OrdinalIgnoreCase);
                    list.Add(item);
                }
                else
                {
                    item.Dispose();
                }
            }

            return list;
        }, ct).ConfigureAwait(false);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested || _modalCts == null)
            {
                foreach (var item in built) item.Dispose();
                return;
            }

            ClearSavedIcons();
            foreach (var item in built) SavedIcons.Add(item);
            HasSavedIcons = SavedIcons.Count > 0;
        });
    }

    private void ClearSavedIcons()
    {
        foreach (var item in SavedIcons) item.Dispose();
        SavedIcons.Clear();
        HasSavedIcons = false;
    }

    public void SelectSavedIcon(SavedIconOptionViewModel option)
    {
        if (option.IsBuiltIn)
        {
            Instance.CustomIconPath = null;
            Instance.IconKey = $"preset:{option.FileName}";
            _main.InstanceService.SaveInstance(Instance);
        }
        else
        {
            _main.InstanceService.SetCustomIconFileName(Instance, option.FileName);
        }

        foreach (var item in SavedIcons) item.IsSelected = item == option;
        LoadIconPreview();
        _main.RefreshProfiles();
        _main.RefreshActiveInstanceUi();
        StatusMessage = "Иконка сборки обновлена.";
        StatusColor = "#E4E4E7";
        IsStatusError = false;
    }
    public void SetCustomIcon(byte[] imageBytes)
    {
        try
        {
            _main.InstanceService.SetCustomIcon(Instance, imageBytes);
            LoadIconPreview();
            _ = LoadSavedIconsAsync();
            _main.RefreshProfiles();
            _main.RefreshActiveInstanceUi();
            StatusMessage = "Иконка сохранена в общую папку icons.";
            StatusColor = "#E4E4E7";
            IsStatusError = false;
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InstanceManageViewModel:SetCustomIcon");
            StatusMessage = "Не удалось установить выбранную иконку.";
            StatusColor = "#F87171";
            IsStatusError = true;
        }
    }

    [RelayCommand]
    private void ClearCustomIcon()
    {
        Instance.IconKey = Instance.IsOfficialServer ? "capeland" : "default";
        _main.InstanceService.SetCustomIcon(Instance, null);
        foreach (var item in SavedIcons) item.IsSelected = false;
        LoadIconPreview();
        _main.RefreshProfiles();
        _main.RefreshActiveInstanceUi();
        StatusMessage = "Установлена стандартная иконка.";
        StatusColor = "#A1A1AA";
        IsStatusError = false;
    }

    [RelayCommand]
    private void SaveGeneral()
    {
        if (!Instance.IsOfficialServer)
        {
            string cleanName = InstanceName.Trim();
            if (!string.IsNullOrEmpty(cleanName)) Instance.Name = cleanName;
            Instance.EnableCapeLandSkins = EnableCapeLandSkins;
        }
        else
        {
            Instance.IncludeVisualMods = IncludeVisualMods;
            Instance.IncludeShaders = IncludeShaders;
            Instance.IncludeResourcePacks = IncludeResourcePacks;
            Instance.IncludeEmotes = IncludeEmotes;
        }

        Instance.Group = string.IsNullOrWhiteSpace(GroupName) ? "Без группы" : GroupName.Trim();
        Instance.IsPinned = IsPinned;
        Instance.IsHidden = IsHidden;
        Instance.CustomRamMb = UseCustomRam ? CustomRamMb : null;
        Instance.ExtraJvmArgs = string.IsNullOrWhiteSpace(ExtraJvmArgs) ? null : ExtraJvmArgs.Trim();

        _main.InstanceService.SaveInstance(Instance);
        _main.RefreshProfiles();
        _main.RefreshActiveInstanceUi();

        StatusMessage = "Настройки сборки сохранены.";
        StatusColor = "#E4E4E7";
        IsStatusError = false;
    }

    [RelayCommand]
    private void DeleteInstance()
    {
        if (Instance.IsOfficialServer) return;

        bool wasActive = string.Equals(_main.ActiveInstance?.Id, Instance.Id, StringComparison.OrdinalIgnoreCase);
        _main.InstanceService.DeleteInstance(Instance);

        if (wasActive)
        {
            var remaining = _main.InstanceService.LoadAllInstances(includeHidden: false);
            _main.SelectInstance(remaining.FirstOrDefault());
        }

        _main.RefreshProfiles();
        Close();
    }

    private async Task LoadLoaderVersionsAsync()
    {
        _loaderCts?.Cancel();
        _loaderCts?.Dispose();
        _loaderCts = new CancellationTokenSource();
        CancellationToken ct = _loaderCts.Token;

        IsLoadingLoaders = true;
        try
        {
            var loaders = await _main.VersionManifestService.GetLoaderVersionsAsync(LoaderType, Instance.MinecraftVersion, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                AvailableLoaderVersions.Clear();
                foreach (var l in loaders) AvailableLoaderVersions.Add(l);

                SelectedLoaderVersion = AvailableLoaderVersions.FirstOrDefault(l =>
                    string.Equals(l.Version, Instance.LoaderVersion, StringComparison.OrdinalIgnoreCase))
                    ?? AvailableLoaderVersions.FirstOrDefault(l => l.IsRecommended)
                    ?? AvailableLoaderVersions.FirstOrDefault();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InstanceManageViewModel:LoadLoaderVersions");
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() => IsLoadingLoaders = false);
            }
        }
    }

    [RelayCommand]
    private void SaveVersionSettings()
    {
        if (Instance.IsOfficialServer) return;

        Instance.LoaderType = LoaderType;
        Instance.LoaderVersion = HasModLoader ? SelectedLoaderVersion?.Version : null;
        if (LoaderType == ModLoaderType.Vanilla)
        {
            Instance.EnableCapeLandSkins = false;
            EnableCapeLandSkins = false;
        }

        _main.InstanceService.SaveInstance(Instance);
        _main.RefreshProfiles();
        _main.RefreshActiveInstanceUi();

        StatusMessage = "Параметры версии обновлены.";
        StatusColor = "#E4E4E7";
        IsStatusError = false;
    }

    [RelayCommand]
    private async Task ReinstallCoreAsync()
    {
        if (IsReinstallingCore || _main.IsBusy) return;
        CancellationToken ct = _modalCts?.Token ?? new CancellationToken(true);
        IsReinstallingCore = true;
        StatusMessage = "Проверка и починка ядра (SHA1/JAR)...";
        StatusColor = "#A1A1AA";

        try
        {
            await _main.EnsureInstanceCoreInstalledAsync(
                Instance,
                new Progress<(double Percent, string Status)>(p =>
                {
                    Dispatcher.UIThread.Post(() => StatusMessage = p.Status);
                }),
                ct,
                verifyChecksums: true);

            StatusMessage = "Проверка целостности модов...";
            List<string> brokenMods = await Task.Run(() =>
            {
                var broken = new List<string>();
                string modsDir = _main.InstanceService.GetModsDirectory(Instance.Id);
                if (!Directory.Exists(modsDir)) return broken;

                foreach (string jar in Directory.EnumerateFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly))
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        using var archive = System.IO.Compression.ZipFile.OpenRead(jar);
                        if (archive.Entries.Count == 0)
                            broken.Add(Path.GetFileName(jar));
                    }
                    catch
                    {
                        broken.Add(Path.GetFileName(jar));
                    }
                }
                return broken;
            }, ct);

            if (brokenMods.Count > 0)
            {
                StatusMessage = $"Ядро починено, но найдены битые моды: {string.Join(", ", brokenMods)}";
                StatusColor = "#F87171";
            }
            else
            {
                StatusMessage = "Ядро, библиотеки, ассеты и моды проверены и готовы к запуску.";
                StatusColor = "#E4E4E7";
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            StatusColor = "#F87171";
        }
        finally
        {
            IsReinstallingCore = false;
        }
    }

    private void RefreshMods() => _ = RefreshModsAsync();

    [RelayCommand]
    private async Task RefreshModsAsync()
    {
        CancellationToken ct = _modalCts?.Token ?? new CancellationToken(true);
        if (ct.IsCancellationRequested) return;

        var entries = await Task.Run(() =>
        {
            return InstalledContentType switch
            {
                ModrinthProjectType.ResourcePack => _main.InstanceService.GetInstalledResourcePacks(Instance),
                ModrinthProjectType.Shader => _main.InstanceService.GetInstalledShaderPacks(Instance),
                _ => _main.InstanceService.GetInstalledMods(Instance)
            };
        }, ct).ConfigureAwait(false);

        var missingIcons = new List<LocalModItemViewModel>();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested || _modalCts == null) return;
            foreach (var m in _allInstalledMods) m.DisposeIcon();
            _allInstalledMods.Clear();

            foreach (var entry in entries)
                _allInstalledMods.Add(new LocalModItemViewModel(entry, Instance.IsOfficialServer, this));

            ApplyInstalledModsFilter();
            UpdateModrinthInstalledStates();

            missingIcons.AddRange(_allInstalledMods.Where(m => m.Icon == null));
        });

        if (missingIcons.Count > 0 && !ct.IsCancellationRequested)
            await ResolveMissingIconsAsync(missingIcons, ct);
    }

    private async Task ResolveMissingIconsAsync(List<LocalModItemViewModel> items, CancellationToken ct)
    {
        string instanceDir = _main.InstanceService.GetInstanceDirectory(Instance.Id);
        var installedMap = InstalledModrinthMap.Load(instanceDir);
        if (installedMap.Count == 0) return;

        var projectByFileName = new Dictionary<string, (string ProjectId, string? IconUrl)>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in installedMap)
        {
            if (!string.IsNullOrWhiteSpace(kv.Value.FileName))
                projectByFileName[kv.Value.FileName] = (kv.Key, kv.Value.IconUrl);
        }

        string iconsDir = Path.Combine(instanceDir, ".cache", "icons");

        using var gate = new SemaphoreSlim(6);
        var tasks = new List<Task>();

        foreach (var item in items)
        {
            string fileName = item.FileName;
            if (fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                fileName = fileName[..^".disabled".Length];

            if (!projectByFileName.TryGetValue(fileName, out var installed)) continue;
            if (!_iconResolveAttempted.Add(fileName)) continue;

            tasks.Add(ResolveOneIconAsync(item, installed.ProjectId, installed.IconUrl, fileName, iconsDir, gate, ct));
        }

        if (tasks.Count == 0) return;

        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) { }
    }

    private async Task ResolveOneIconAsync(LocalModItemViewModel item, string projectId, string? iconUrl, string fileName, string iconsDir, SemaphoreSlim gate, CancellationToken ct)
    {
        try { await gate.WaitAsync(ct); } catch (OperationCanceledException) { return; }
        try
        {
            string cachePath = Path.Combine(iconsDir, $"{fileName}.png");
            byte[]? bytes = null;

            if (File.Exists(cachePath))
            {
                try { bytes = await File.ReadAllBytesAsync(cachePath, ct); } catch { }
            }

            if (bytes == null || bytes.Length == 0)
            {
                if (string.IsNullOrWhiteSpace(iconUrl))
                    iconUrl = await _main.ModrinthService.GetProjectIconUrlAsync(projectId, ct);
                if (string.IsNullOrWhiteSpace(iconUrl)) return;

                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromSeconds(8));
                bytes = await _thumbHttpClient.GetByteArrayAsync(iconUrl, reqCts.Token);

                try
                {
                    Directory.CreateDirectory(iconsDir);
                    await File.WriteAllBytesAsync(cachePath, bytes, ct);
                }
                catch { }
            }

            using var ms = new MemoryStream(bytes);
            var bmp = Bitmap.DecodeToWidth(ms, 64);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (item.Icon == null && _allInstalledMods.Contains(item)) item.Icon = bmp;
                else bmp.Dispose();
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InstanceManageViewModel:ResolveOneIcon");
        }
        finally
        {
            gate.Release();
        }
    }

    private void UpdateModrinthInstalledStates()
    {
        var (installedIds, normalizedNames) = GetInstalledProjectSnapshot(ModrinthType);
        foreach (var hit in ModrinthResults)
        {
            hit.IsInstalled = IsContentAlreadyInstalled(hit.Hit, installedIds, normalizedNames);
        }
    }

    private (HashSet<string> ProjectIds, List<string> NormalizedNames) GetInstalledProjectSnapshot(ModrinthProjectType type)
    {
        string instanceDir = _main.InstanceService.GetInstanceDirectory(Instance.Id);
        string folderName = type switch
        {
            ModrinthProjectType.ResourcePack => "resourcepacks",
            ModrinthProjectType.Shader => "shaderpacks",
            _ => "mods"
        };

        string targetDir = Path.Combine(instanceDir, folderName);
        var normalizedNames = new List<string>();
        if (Directory.Exists(targetDir))
        {
            foreach (string entry in Directory.GetFileSystemEntries(targetDir))
            {
                string raw = Path.GetFileNameWithoutExtension(entry);
                if (raw.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                    raw = Path.GetFileNameWithoutExtension(raw);

                string stripped = VersionSuffixRegex.Replace(raw, string.Empty);
                normalizedNames.Add(NormalizeToken(string.IsNullOrWhiteSpace(stripped) ? raw : stripped));
            }
        }

        var installedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var map = InstalledModrinthMap.Load(instanceDir);
        foreach (var kvp in map)
        {
            string filePath = Path.Combine(targetDir, kvp.Value.FileName);
            string disabledPath = filePath + ".disabled";
            if (File.Exists(filePath) || File.Exists(disabledPath) || Directory.Exists(filePath))
            {
                installedIds.Add(kvp.Key);
            }
        }

        return (installedIds, normalizedNames);
    }

    private static bool IsContentAlreadyInstalled(
        ModrinthSearchResult hit,
        HashSet<string> installedIds,
        List<string> normalizedNames)
    {
        if (installedIds.Contains(hit.ProjectId)) return true;

        string normSlug = NormalizeToken(hit.Slug);
        string normTitle = NormalizeToken(hit.Title);

        foreach (string fileToken in normalizedNames)
        {
            if (string.IsNullOrEmpty(fileToken)) continue;
            if ((!string.IsNullOrEmpty(normSlug) && string.Equals(fileToken, normSlug, StringComparison.Ordinal)) ||
                (!string.IsNullOrEmpty(normTitle) && string.Equals(fileToken, normTitle, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static string NormalizeToken(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) sb.Append(c);
        }
        return sb.ToString();
    }

    public void ToggleMod(LocalModItemViewModel item)
    {
        bool success = InstalledContentType switch
        {
            ModrinthProjectType.ResourcePack => _main.InstanceService.ToggleResourcePackEnabled(Instance, item.FileName),
            ModrinthProjectType.Shader => _main.InstanceService.ToggleShaderPackEnabled(Instance, item.FileName),
            _ => _main.InstanceService.ToggleModEnabled(Instance, item.FileName)
        };
        if (success) _ = RefreshModsAsync();
    }

    public void DeleteMod(LocalModItemViewModel item)
    {
        bool success = InstalledContentType switch
        {
            ModrinthProjectType.ResourcePack => _main.InstanceService.DeleteResourcePack(Instance, item.FileName),
            ModrinthProjectType.Shader => _main.InstanceService.DeleteShaderPack(Instance, item.FileName),
            _ => _main.InstanceService.DeleteMod(Instance, item.FileName)
        };
        if (success) _ = RefreshModsAsync();
    }

    [RelayCommand]
    private async Task SearchModrinthAsync()
    {
        _modSearchCts?.Cancel();
        _modSearchCts?.Dispose();
        _modSearchCts = new CancellationTokenSource();
        CancellationToken ct = _modSearchCts.Token;

        _currentOffset = 0;
        _hasMoreResults = true;
        IsSearchingModrinth = true;
        StatusMessage = string.Empty;
        IsStatusError = false;
        ClearModrinthResults();

        try
        {
            var vms = await FetchModPageAsync(0, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var vm in vms) ModrinthResults.Add(vm);
            });

            _currentOffset = vms.Count;
            _hasMoreResults = vms.Count >= PageSize;
            _ = LoadModrinthThumbnailsAsync(vms, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            StatusColor = "#F87171";
            IsStatusError = true;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() => IsSearchingModrinth = false);
            }
        }
    }

    public async Task LoadMoreResultsAsync()
    {
        if (IsSearchingModrinth || IsLoadingMore || !_hasMoreResults || _modSearchCts == null) return;
        CancellationToken ct = _modSearchCts.Token;
        if (ct.IsCancellationRequested) return;

        IsLoadingMore = true;
        try
        {
            var vms = await FetchModPageAsync(_currentOffset, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var vm in vms) ModrinthResults.Add(vm);
            });

            _currentOffset += vms.Count;
            _hasMoreResults = vms.Count >= PageSize;
            _ = LoadModrinthThumbnailsAsync(vms, ct);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InstanceManageViewModel:LoadMoreModrinth");
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() => IsLoadingMore = false);
            }
        }
    }

    private async Task<List<ModrinthHitViewModel>> FetchModPageAsync(int offset, CancellationToken ct)
    {
        string? loaderFilter = ModrinthType == ModrinthProjectType.Mod
            ? (Instance.LoaderType == ModLoaderType.Vanilla ? null : Instance.LoaderType.ToString().ToLowerInvariant())
            : null;

        var hits = await _main.ModrinthService.SearchAsync(
            query: ModrinthQuery,
            projectType: ModrinthType,
            mcVersion: Instance.MinecraftVersion,
            loader: loaderFilter,
            sortBy: string.IsNullOrWhiteSpace(ModrinthQuery) ? "downloads" : "relevance",
            limit: PageSize,
            offset: offset,
            cancellationToken: ct);

        var (installedIds, normalizedNames) = GetInstalledProjectSnapshot(ModrinthType);
        return hits.Select(h => new ModrinthHitViewModel(h, IsContentAlreadyInstalled(h, installedIds, normalizedNames), this)).ToList();
    }

    private async Task LoadModrinthThumbnailsAsync(List<ModrinthHitViewModel> items, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(6);
        var tasks = items.Select(async item =>
        {
            if (string.IsNullOrWhiteSpace(item.Hit.IconUrl)) return;
            try
            {
                await gate.WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromSeconds(8));

                byte[] bytes = await _thumbHttpClient.GetByteArrayAsync(item.Hit.IconUrl, reqCts.Token);
                using var ms = new MemoryStream(bytes);
                var bmp = new Bitmap(ms);
                if (!ct.IsCancellationRequested)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => item.Thumbnail = bmp);
                }
                else
                {
                    bmp.Dispose();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "InstanceManageViewModel:LoadModrinthThumbnails");
            }
            finally
            {
                gate.Release();
            }
        });

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task InstallModrinthHitAsync(ModrinthHitViewModel hitVm)
    {
        if (hitVm.IsInstalling || hitVm.IsInstalled) return;
        CancellationToken ct = _modalCts?.Token ?? new CancellationToken(true);
        hitVm.IsInstalling = true;
        StatusMessage = $"Установка {hitVm.Title}...";
        StatusColor = "#A1A1AA";

        try
        {
            string? loaderFilter = ModrinthType == ModrinthProjectType.Mod
                ? (Instance.LoaderType == ModLoaderType.Vanilla ? null : Instance.LoaderType.ToString().ToLowerInvariant())
                : null;

            string instanceDir = _main.InstanceService.GetInstanceDirectory(Instance.Id);
            var files = await _main.ModrinthService.InstallProjectWithDependenciesAsync(
                hitVm.Hit.ProjectId,
                instanceDir,
                Instance.MinecraftVersion,
                loaderFilter,
                ModrinthType,
                new Progress<(double Percent, string Status)>(p =>
                {
                    Dispatcher.UIThread.Post(() => StatusMessage = p.Status);
                }),
                ct);

            if (files.Count > 0)
            {
                InstalledModrinthMap.Save(instanceDir, hitVm.Hit.ProjectId, files[0], hitVm.Hit.IconUrl);
            }

            if (files.Count > 0 && hitVm.Thumbnail != null)
            {
                try
                {
                    string iconsDir = Path.Combine(instanceDir, ".cache", "icons");
                    Directory.CreateDirectory(iconsDir);
                    string targetPng = Path.Combine(iconsDir, $"{files[0]}.png");
                    hitVm.Thumbnail.Save(targetPng);
                }
                catch { }
            }

            hitVm.IsInstalled = true;
            RefreshMods();
            StatusMessage = files.Count > 1
                ? $"Установлен {hitVm.Title} (+{files.Count - 1} завис.)"
                : $"Установлен {hitVm.Title}";
            StatusColor = "#E4E4E7";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            StatusColor = "#F87171";
        }
        finally
        {
            hitVm.IsInstalling = false;
        }
    }

    private void ClearModrinthResults()
    {
        foreach (var item in ModrinthResults) item.DisposeThumbnail();
        ModrinthResults.Clear();
    }

    private void RefreshWorlds() => _ = RefreshWorldsAsync();

    [RelayCommand]
    private async Task RefreshWorldsAsync()
    {
        CancellationToken ct = _modalCts?.Token ?? new CancellationToken(true);
        if (ct.IsCancellationRequested) return;

        var worlds = await Task.Run(() => _main.InstanceService.GetInstalledWorlds(Instance), ct).ConfigureAwait(false);

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ct.IsCancellationRequested || _modalCts == null) return;
            InstalledWorlds.Clear();
            foreach (var w in worlds)
                InstalledWorlds.Add(new WorldItemViewModel(w, this, _gamePathService));
        });
    }
    public void DeleteWorld(WorldItemViewModel item)
    {
        _main.InstanceService.DeleteWorld(Instance, item.FolderName);
        RefreshWorlds();
    }

    public async Task LoadLogsAsync()
    {
        IsLoadingLogs = true;
        LogContent = "Загрузка логов...";
        try
        {
            string content = await _main.InstanceService.ReadLatestLogAsync(Instance, maxLines: 300);
            await Dispatcher.UIThread.InvokeAsync(() => LogContent = content);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InstanceManageViewModel:LoadLogs");
            LogContent = "Не удалось прочитать файл лога.";
        }
        finally
        {
            IsLoadingLogs = false;
        }
    }

    [RelayCommand]
    private void RefreshLogs() => _ = LoadLogsAsync();

    [RelayCommand]
    private void OpenInstanceFolder() =>
        _gamePathService.OpenFolder(_main.InstanceService.GetInstanceDirectory(Instance.Id));

    [RelayCommand]
    private void OpenModsFolder()
    {
        string instanceDir = _main.InstanceService.GetInstanceDirectory(Instance.Id);
        string folder = InstalledContentType switch
        {
            ModrinthProjectType.ResourcePack => Path.Combine(instanceDir, "resourcepacks"),
            ModrinthProjectType.Shader => Path.Combine(instanceDir, "shaderpacks"),
            _ => _main.InstanceService.GetModsDirectory(Instance.Id)
        };
        _gamePathService.OpenFolder(folder);
    }

    [RelayCommand]
    private void OpenLogsFolder() =>
        _gamePathService.OpenFolder(Path.Combine(_main.InstanceService.GetInstanceDirectory(Instance.Id), "logs"));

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
        _modalCts?.Cancel();
        _modalCts?.Dispose();
        _modalCts = null;
        _modSearchCts?.Cancel();
        _modSearchCts?.Dispose();
        _modSearchCts = null;
        _loaderCts?.Cancel();
        _loaderCts?.Dispose();
        _loaderCts = null;
        ClearModrinthResults();
        ClearSavedIcons();
        var oldIcon = IconPreview;
        IconPreview = null;
        oldIcon?.Dispose();
        foreach (var m in _allInstalledMods) m.DisposeIcon();
        _allInstalledMods.Clear();
        InstalledMods.Clear();
    }
}