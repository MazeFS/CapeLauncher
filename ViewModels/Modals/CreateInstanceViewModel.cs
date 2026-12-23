#nullable enable
using Avalonia.Media.Imaging;
using Avalonia.Platform;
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
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels.Modals;

public sealed partial class SavedIconOptionViewModel : ObservableObject
{
    public string FileName { get; }
    public bool IsBuiltIn { get; }
    public Uri? AssetUri { get; }
    public Bitmap? Preview { get; }

    [ObservableProperty] private bool _isSelected;

    public SavedIconOptionViewModel(string fullPath)
    {
        FileName = Path.GetFileName(fullPath);
        IsBuiltIn = false;
        try
        {
            using var fs = File.OpenRead(fullPath);
            Preview = Bitmap.DecodeToWidth(fs, 96);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "SavedIconOption:LoadPreview");
        }
    }

    public SavedIconOptionViewModel(Uri assetUri)
    {
        AssetUri = assetUri;
        FileName = Path.GetFileName(assetUri.AbsolutePath);
        IsBuiltIn = true;
        try
        {
            using var stream = AssetLoader.Open(assetUri);
            Preview = Bitmap.DecodeToWidth(stream, 96);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "SavedIconOption:LoadAssetPreview");
        }
    }

    public void Dispose() => Preview?.Dispose();
}

public sealed partial class ModpackHitViewModel : ObservableObject
{
    private readonly CreateInstanceViewModel _owner;
    public ModrinthSearchResult Hit { get; }

    public string Title => Hit.Title;
    public string Author => Hit.Author;
    public string Description => Hit.Description;
    public string DownloadsText { get; }

    [ObservableProperty] private Bitmap? _thumbnail;

    public ModpackHitViewModel(ModrinthSearchResult hit, CreateInstanceViewModel owner)
    {
        Hit = hit;
        _owner = owner;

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
    private void Install() => _ = _owner.InstallModrinthModpackAsync(this);
}

public sealed partial class CreateInstanceViewModel : ViewModelBase
{
    private const int ModpackPageSize = 20;

    private readonly MainViewModel _main;
    private readonly List<McVersionEntry> _allMcVersions = new();
    private CancellationTokenSource? _loaderCts;
    private CancellationTokenSource? _modpackSearchCts;
    private CancellationTokenSource? _modpackInstallCts;
    private int _modpackOffset;
    private bool _hasMoreModpacks = true;
    private byte[]? _customIconBytes;
    private string? _selectedSavedIconFileName;
    private string? _selectedBuiltInIconName;

    public ObservableCollection<McVersionEntry> FilteredVersions { get; } = new();
    public ObservableCollection<LoaderVersionEntry> LoaderVersions { get; } = new();
    public ObservableCollection<string> ExistingGroups { get; } = new();
    public ObservableCollection<SavedIconOptionViewModel> SavedIcons { get; } = new();
    public ObservableCollection<ModpackHitViewModel> ModpackResults { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomMode))]
    private bool _isModpackMode;
    [ObservableProperty] private bool _enableCapeLandSkins = true;
    [ObservableProperty] private string _modpackSearchQuery = string.Empty;
    [ObservableProperty] private bool _isSearchingModpacks;
    [ObservableProperty] private bool _isLoadingMoreModpacks;
    [ObservableProperty] private bool _isInstallingModpack;
    [ObservableProperty] private double _modpackProgress;
    [ObservableProperty] private string _modpackStatusText = string.Empty;

    [ObservableProperty] private string _instanceName = string.Empty;
    [ObservableProperty] private string _groupName = "Мои сборки";
    [ObservableProperty] private string _versionSearchQuery = string.Empty;
    [ObservableProperty] private bool _showSnapshots;
    [ObservableProperty] private McVersionEntry? _selectedMcVersion;
    [ObservableProperty] private ModLoaderType _selectedLoaderType = ModLoaderType.Fabric;
    [ObservableProperty] private LoaderVersionEntry? _selectedLoaderVersion;
    [ObservableProperty] private bool _openModsAfterCreate;

    [ObservableProperty] private bool _canUseFabric = true;
    [ObservableProperty] private bool _canUseQuilt = true;
    [ObservableProperty] private bool _canUseNeoForge = true;
    [ObservableProperty] private bool _canUseForge = true;

    [ObservableProperty] private Bitmap? _customIconPreview;
    [ObservableProperty] private bool _hasCustomIcon;
    [ObservableProperty] private bool _hasSavedIcons;
    [ObservableProperty] private bool _isLoadingVersions;
    [ObservableProperty] private bool _isLoadingLoaders;
    [ObservableProperty] private string _errorText = string.Empty;

    public bool IsCustomMode => !IsModpackMode;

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
        if (value == null) return;

        CanUseFabric = VersionManifestService.IsLoaderSupported(ModLoaderType.Fabric, value.Id);
        CanUseQuilt = VersionManifestService.IsLoaderSupported(ModLoaderType.Quilt, value.Id);
        CanUseNeoForge = VersionManifestService.IsLoaderSupported(ModLoaderType.NeoForge, value.Id);
        CanUseForge = VersionManifestService.IsLoaderSupported(ModLoaderType.Forge, value.Id);

        if (!VersionManifestService.IsLoaderSupported(SelectedLoaderType, value.Id))
        {
            SelectedLoaderType = ModLoaderType.Vanilla;
            return;
        }

        if (HasModLoader)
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

    [RelayCommand]
    private void SetCustomMode() => IsModpackMode = false;

    [RelayCommand]
    private void SetModpackMode()
    {
        IsModpackMode = true;
        if (ModpackResults.Count == 0 && !IsSearchingModpacks)
        {
            _ = SearchModpacksAsync();
        }
    }

    [RelayCommand]
    private async Task SearchModpacksAsync()
    {
        string rawQuery = ModpackSearchQuery.Trim();
        if (await TryInstallFromPastedLinkAsync(rawQuery))
            return;

        _modpackSearchCts?.Cancel();
        _modpackSearchCts?.Dispose();
        _modpackSearchCts = new CancellationTokenSource();
        CancellationToken ct = _modpackSearchCts.Token;

        _modpackOffset = 0;
        _hasMoreModpacks = true;
        IsSearchingModpacks = true;
        ErrorText = string.Empty;
        ClearModpackResults();

        try
        {
            var vms = await FetchModpackPageAsync(rawQuery, 0, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var vm in vms) ModpackResults.Add(vm);
            });

            _modpackOffset = vms.Count;
            _hasMoreModpacks = vms.Count >= ModpackPageSize;
            _ = LoadModpackThumbnailsAsync(vms, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:SearchModpacks");
            await Dispatcher.UIThread.InvokeAsync(() => ErrorText = ex.Message);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() => IsSearchingModpacks = false);
            }
        }
    }

    public async Task LoadMoreModpacksAsync()
    {
        if (IsSearchingModpacks || IsLoadingMoreModpacks || !_hasMoreModpacks || _modpackSearchCts == null) return;
        CancellationToken ct = _modpackSearchCts.Token;
        if (ct.IsCancellationRequested) return;

        IsLoadingMoreModpacks = true;
        try
        {
            var vms = await FetchModpackPageAsync(ModpackSearchQuery.Trim(), _modpackOffset, ct);
            if (ct.IsCancellationRequested) return;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                foreach (var vm in vms) ModpackResults.Add(vm);
            });

            _modpackOffset += vms.Count;
            _hasMoreModpacks = vms.Count >= ModpackPageSize;
            _ = LoadModpackThumbnailsAsync(vms, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:LoadMoreModpacks");
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                await Dispatcher.UIThread.InvokeAsync(() => IsLoadingMoreModpacks = false);
            }
        }
    }

    private async Task<List<ModpackHitViewModel>> FetchModpackPageAsync(string query, int offset, CancellationToken ct)
    {
        var hits = await _main.ModrinthService.SearchAsync(
            query: query,
            projectType: ModrinthProjectType.Modpack,
            sortBy: string.IsNullOrWhiteSpace(query) ? "downloads" : "relevance",
            limit: ModpackPageSize,
            offset: offset,
            cancellationToken: ct);

        return hits.Select(h => new ModpackHitViewModel(h, this)).ToList();
    }

    private async Task<bool> TryInstallFromPastedLinkAsync(string input)
    {
        if (!input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Match modrinthMatch = Regex.Match(input, @"modrinth\.com/modpack/([a-zA-Z0-9_-]+)", RegexOptions.IgnoreCase);
        if (modrinthMatch.Success)
        {
            string slugOrId = modrinthMatch.Groups[1].Value;
            await InstallModrinthProjectByIdAsync(slugOrId, customName: null, iconUrl: null);
            return true;
        }

        if (input.Contains(".mrpack", StringComparison.OrdinalIgnoreCase))
        {
            await ImportMrpackUrlAsync(input);
            return true;
        }

        return false;
    }

    private async Task LoadModpackThumbnailsAsync(List<ModpackHitViewModel> items, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(6);
        var tasks = items.Select(async item =>
        {
            if (string.IsNullOrWhiteSpace(item.Hit.IconUrl)) return;
            try { await gate.WaitAsync(ct); }
            catch (OperationCanceledException) { return; }

            try
            {
                using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                reqCts.CancelAfter(TimeSpan.FromSeconds(8));
                byte[] bytes = await HttpClientPool.Shared.GetByteArrayAsync(item.Hit.IconUrl, reqCts.Token);
                using var ms = new MemoryStream(bytes);
                var bmp = new Bitmap(ms);
                if (!ct.IsCancellationRequested)
                    await Dispatcher.UIThread.InvokeAsync(() => item.Thumbnail = bmp);
                else
                    bmp.Dispose();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "CreateInstanceViewModel:LoadModpackThumbnails");
            }
            finally
            {
                gate.Release();
            }
        });

        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) { }
    }

    public Task InstallModrinthModpackAsync(ModpackHitViewModel hitVm) =>
        InstallModrinthProjectByIdAsync(hitVm.Hit.ProjectId, hitVm.Title, hitVm.Hit.IconUrl);

    private async Task InstallModrinthProjectByIdAsync(string projectIdOrSlug, string? customName, string? iconUrl)
    {
        if (IsInstallingModpack) return;

        _modpackInstallCts?.Cancel();
        _modpackInstallCts?.Dispose();
        _modpackInstallCts = new CancellationTokenSource();
        CancellationToken ct = _modpackInstallCts.Token;

        IsInstallingModpack = true;
        ModpackProgress = 0;
        ModpackStatusText = string.IsNullOrWhiteSpace(customName)
            ? $"Загрузка {projectIdOrSlug}..."
            : $"Подготовка {customName}...";
        ErrorText = string.Empty;

        try
        {
            string? resolvedIconUrl = iconUrl;
            if (string.IsNullOrWhiteSpace(resolvedIconUrl))
            {
                resolvedIconUrl = await TryFetchModrinthProjectIconUrlAsync(projectIdOrSlug, ct);
            }

            string group = string.IsNullOrWhiteSpace(GroupName) ? "Мои сборки" : GroupName.Trim();
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ModpackProgress = p.Percent;
                    ModpackStatusText = p.Status;
                });
            });

            InstanceConfig created = await _main.ModpackService.ImportFromModrinthAsync(
                projectIdOrSlug,
                customName: customName,
                group: group,
                progress: progress,
                cancellationToken: ct);

            await TryApplyRemoteIconAsync(created, resolvedIconUrl, ct);

            _main.SelectInstance(created);
            _main.RefreshProfiles();
            Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:InstallModrinthModpack");
            ErrorText = ex.Message;
            ModpackStatusText = string.Empty;
        }
        finally
        {
            IsInstallingModpack = false;
        }
    }

    private async Task<string?> TryFetchModrinthProjectIconUrlAsync(string projectIdOrSlug, CancellationToken ct)
    {
        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(TimeSpan.FromSeconds(8));
            string json = await HttpClientPool.Shared.GetStringAsync(
                $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(projectIdOrSlug)}",
                reqCts.Token);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("icon_url", out var iconProp) && iconProp.ValueKind == JsonValueKind.String)
                return iconProp.GetString();
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:FetchProjectIconUrl");
        }
        return null;
    }

    private async Task TryApplyRemoteIconAsync(InstanceConfig instance, string? iconUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(iconUrl)) return;
        try
        {
            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(TimeSpan.FromSeconds(8));
            byte[] iconBytes = await HttpClientPool.Shared.GetByteArrayAsync(iconUrl, reqCts.Token);
            if (iconBytes.Length > 0)
            {
                _main.InstanceService.SetCustomIcon(instance, iconBytes);
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:ApplyRemoteIcon");
        }
    }

    public async Task ImportMrpackUrlAsync(string mrpackUrl)
    {
        if (IsInstallingModpack) return;

        _modpackInstallCts?.Cancel();
        _modpackInstallCts?.Dispose();
        _modpackInstallCts = new CancellationTokenSource();
        CancellationToken ct = _modpackInstallCts.Token;

        IsInstallingModpack = true;
        ModpackProgress = 0;
        ModpackStatusText = "Скачивание файла .mrpack...";
        ErrorText = string.Empty;

        string tempMrpack = Path.Combine(Path.GetTempPath(), $"capeland_url_{Guid.NewGuid():N}.mrpack");
        try
        {
            var dlProgress = new Progress<(double Percent, string Status)>(p =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ModpackProgress = p.Percent * 0.25;
                    ModpackStatusText = p.Status;
                });
            });

            await _main.ModManagerService.DownloadFileAsync(mrpackUrl, tempMrpack, dlProgress, ct);

            string group = string.IsNullOrWhiteSpace(GroupName) ? "Мои сборки" : GroupName.Trim();
            var installProgress = new Progress<(double Percent, string Status)>(p =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ModpackProgress = 25 + p.Percent * 0.75;
                    ModpackStatusText = p.Status;
                });
            });

            InstanceConfig created = await _main.ModpackService.ImportFromMrpackAsync(
                tempMrpack,
                customName: null,
                group: group,
                progress: installProgress,
                cancellationToken: ct);

            _main.SelectInstance(created);
            _main.RefreshProfiles();
            Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:ImportMrpackUrl");
            ErrorText = ex.Message;
            ModpackStatusText = string.Empty;
        }
        finally
        {
            try { if (File.Exists(tempMrpack)) File.Delete(tempMrpack); } catch { }
            IsInstallingModpack = false;
        }
    }

    public async Task ImportMrpackFileAsync(string mrpackPath)
    {
        if (IsInstallingModpack) return;

        _modpackInstallCts?.Cancel();
        _modpackInstallCts?.Dispose();
        _modpackInstallCts = new CancellationTokenSource();
        CancellationToken ct = _modpackInstallCts.Token;

        IsModpackMode = true;
        IsInstallingModpack = true;
        ModpackProgress = 0;
        ModpackStatusText = "Импорт .mrpack...";
        ErrorText = string.Empty;

        try
        {
            string group = string.IsNullOrWhiteSpace(GroupName) ? "Мои сборки" : GroupName.Trim();
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ModpackProgress = p.Percent;
                    ModpackStatusText = p.Status;
                });
            });

            InstanceConfig created = await _main.ModpackService.ImportFromMrpackAsync(
                mrpackPath,
                customName: null,
                group: group,
                progress: progress,
                cancellationToken: ct);

            _main.SelectInstance(created);
            _main.RefreshProfiles();
            Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CreateInstanceViewModel:ImportMrpackFile");
            ErrorText = ex.Message;
            ModpackStatusText = string.Empty;
        }
        finally
        {
            IsInstallingModpack = false;
        }
    }

    private void ClearModpackResults()
    {
        foreach (var item in ModpackResults) item.DisposeThumbnail();
        ModpackResults.Clear();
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

        foreach (Uri assetUri in _main.InstanceService.GetBuiltInIconAssets())
        {
            var item = new SavedIconOptionViewModel(assetUri);
            if (item.Preview != null)
                SavedIcons.Add(item);
            else
                item.Dispose();
        }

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

        _customIconBytes = null;

        if (option.IsBuiltIn && option.AssetUri != null)
        {
            _selectedBuiltInIconName = option.FileName;
            _selectedSavedIconFileName = null;

            if (AssetLoader.Exists(option.AssetUri))
            {
                using var stream = AssetLoader.Open(option.AssetUri);
                var bmp = new Bitmap(stream);
                var old = CustomIconPreview;
                CustomIconPreview = bmp;
                old?.Dispose();
                HasCustomIcon = true;
            }
            return;
        }

        _selectedBuiltInIconName = null;
        _selectedSavedIconFileName = option.FileName;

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
            _selectedBuiltInIconName = null;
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
        _selectedBuiltInIconName = null;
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

        string iconKey = (_customIconBytes == null && !string.IsNullOrWhiteSpace(_selectedBuiltInIconName))
            ? $"preset:{_selectedBuiltInIconName}"
            : SelectedLoaderType.ToString().ToLowerInvariant();

        InstanceConfig created = _main.InstanceService.CreateInstance(
            name: name,
            minecraftVersion: SelectedMcVersion.Id,
            loaderType: SelectedLoaderType,
            loaderVersion: loaderVer,
            group: group,
            enableCapeLandSkins: EnableCapeLandSkins,
            iconKey: iconKey,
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

        _modpackSearchCts?.Cancel();
        _modpackSearchCts?.Dispose();
        _modpackSearchCts = null;

        _modpackInstallCts?.Cancel();
        _modpackInstallCts?.Dispose();
        _modpackInstallCts = null;

        ClearCustomIcon();
        ClearSavedIcons();
        ClearModpackResults();
    }
}