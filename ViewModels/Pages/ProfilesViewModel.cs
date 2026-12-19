#nullable enable
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace CapeLandLauncher.ViewModels.Pages;

public sealed partial class ProfileTileViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly ProfilesViewModel _owner;

    public InstanceConfig Config { get; }

    public string Id => Config.Id;
    public string Name => Config.Name;
    public string Group => Config.Group;
    public bool IsPinned => Config.IsPinned;
    public bool IsHidden => Config.IsHidden;
    public bool IsOfficialServer => Config.IsOfficialServer;

    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private Bitmap? _iconBitmap;

    public string Subtitle { get; }
    public string PlayTimeText { get; }

    public ProfileTileViewModel(InstanceConfig config, MainViewModel main, ProfilesViewModel owner)
    {
        Config = config;
        _main = main;
        _owner = owner;
        _isActive = string.Equals(main.ActiveInstance?.Id, config.Id, StringComparison.OrdinalIgnoreCase);

        string loaderLabel = config.LoaderType == ModLoaderType.Vanilla
            ? "Vanilla"
            : config.LoaderType.ToString();
        Subtitle = $"{config.MinecraftVersion} • {loaderLabel}";

        if (config.TotalPlayTimeSeconds >= 3600)
        {
            double hours = Math.Round(config.TotalPlayTimeSeconds / 3600.0, 1);
            PlayTimeText = $"{hours} ч";
        }
        else if (config.TotalPlayTimeSeconds >= 60)
        {
            long mins = config.TotalPlayTimeSeconds / 60;
            PlayTimeText = $"{mins} мин";
        }
        else
        {
            PlayTimeText = config.IsOfficialServer ? "Сервер" : "Новый";
        }

        _iconBitmap = LoadBitmap(config, main.InstanceService);
    }

    private static Bitmap? LoadBitmap(InstanceConfig config, IInstanceService service)
    {
        try
        {
            string? customPath = service.ResolveCustomIconFullPath(config);
            if (!string.IsNullOrEmpty(customPath))
            {
                using var fs = File.OpenRead(customPath);
                return new Bitmap(fs);
            }

            var uri = new Uri("avares://CapeLandLauncher/Assets/logo.png");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                return new Bitmap(stream);
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ProfilesViewModel:LoadIcon");
        }

        return null;
    }

    public void DisposeIcon()
    {
        var old = IconBitmap;
        IconBitmap = null;
        old?.Dispose();
    }

    [RelayCommand]
    private void Select()
    {
        _main.SelectInstance(Config);
        _owner.UpdateActiveHighlights();
    }

    [RelayCommand]
    private void Play()
    {
        _main.SelectInstance(Config);
        _owner.UpdateActiveHighlights();
        _ = _main.PlayInstanceAsync(Config);
    }

    [RelayCommand]
    private void Manage()
    {
        _main.OpenInstanceManageModal(Config);
    }
}

public sealed class ProfileGroupViewModel
{
    public string GroupName { get; }
    public ObservableCollection<ProfileTileViewModel> Items { get; }

    public ProfileGroupViewModel(string groupName, IEnumerable<ProfileTileViewModel> items)
    {
        GroupName = groupName;
        Items = new ObservableCollection<ProfileTileViewModel>(items);
    }
}

public sealed partial class ProfilesViewModel : ViewModelBase
{
    private readonly List<ProfileTileViewModel> _allTiles = new();

    public IInstanceService InstanceService { get; }
    public MainViewModel Main { get; }
    public ObservableCollection<ProfileGroupViewModel> Groups { get; } = new();

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _isSearchExpanded;
    [ObservableProperty] private bool _showHidden;
    [ObservableProperty] private bool _isEmpty;

    public ProfilesViewModel(IInstanceService instanceService, MainViewModel main)
    {
        InstanceService = instanceService;
        Main = main;
        ReloadProfiles();
    }

    partial void OnSearchQueryChanged(string value) => RebuildGroups();
    partial void OnShowHiddenChanged(bool value) => ReloadProfiles();

    [RelayCommand]
    private void ToggleSearch()
    {
        IsSearchExpanded = !IsSearchExpanded;
        if (!IsSearchExpanded)
        {
            SearchQuery = string.Empty;
        }
    }

    [RelayCommand]
    private void ToggleShowHidden()
    {
        ShowHidden = !ShowHidden;
    }

    [RelayCommand]
    private void OpenCreateInstance()
    {
        Main.OpenCreateInstanceModal();
    }

    public void ReloadProfiles()
    {
        foreach (var oldTile in _allTiles)
        {
            oldTile.DisposeIcon();
        }
        _allTiles.Clear();

        List<InstanceConfig> configs = InstanceService.LoadAllInstances(includeHidden: ShowHidden);
        foreach (var cfg in configs)
        {
            _allTiles.Add(new ProfileTileViewModel(cfg, Main, this));
        }

        RebuildGroups();
    }

    public void UpdateActiveHighlights()
    {
        string? activeId = Main.ActiveInstance?.Id;
        foreach (var tile in _allTiles)
        {
            tile.IsActive = string.Equals(tile.Id, activeId, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void RebuildGroups()
    {
        Groups.Clear();

        string q = SearchQuery.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _allTiles
            : _allTiles.Where(t =>
                t.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Config.MinecraftVersion.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                t.Group.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        var pinned = filtered.Where(t => t.IsPinned).ToList();
        if (pinned.Count > 0)
        {
            Groups.Add(new ProfileGroupViewModel("Закреплённые", pinned));
        }

        var unpinnedGroups = filtered
            .Where(t => !t.IsPinned)
            .GroupBy(t => string.IsNullOrWhiteSpace(t.Group) ? "Без группы" : t.Group, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => string.Equals(g.Key, "Официальные", StringComparison.OrdinalIgnoreCase))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var grp in unpinnedGroups)
        {
            Groups.Add(new ProfileGroupViewModel(grp.Key, grp));
        }

        IsEmpty = Groups.Count == 0;
    }

    protected override void OnDisposing()
    {
        foreach (var tile in _allTiles)
            tile.DisposeIcon();
        _allTiles.Clear();
        base.OnDisposing();
    }
}