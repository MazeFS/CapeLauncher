#nullable enable
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using CapeLandLauncher.ViewModels.Modals;
using CapeLandLauncher.ViewModels.Pages;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.ViewModels;

public sealed partial class MainViewModel : ViewModelBase
{
    private readonly HttpClient _httpClient;
    private readonly string _settingsFilePath;
    private readonly string _versionsFilePath;
    private readonly IServiceProvider _serviceProvider;
    private readonly List<ManagedModInfo> _managedMods = new();

    private HomeViewModel? _homePage;
    private ProfilesViewModel? _profilesPage;
    private WardrobeViewModel? _wardrobePage;

    private bool _isInitializing = true;
    private bool _isManifestLoaded;
    private Task? _manifestLoadTask;
    private string? _cachedNewsMarkdown;
    private readonly CancellationTokenSource _shutdownCts = new();

    private const string BaseReleaseUrl = "https://gitlab.com/MazeFS/capelauncher/-/raw/main";
    private string _discordInviteUrl = "https://discord.gg/capeland";
    private string _officialMcVersion = "26.1.2";
    private string? _officialFabricLoaderVersion;
    private int _officialJavaMajor = 25;
    private string _launcherDownloadUrl = $"{BaseReleaseUrl}/CapeLandLauncher.exe";
    private string _selectedInstanceId = "capeland-official";

    private string[] _coreUrls =
    {
        "https://drive.usercontent.google.com/download?id=1gx2OxR0wyMvj0TuigreXBo5VbGhN9IQH&export=download&confirm=t",
        "https://drive.google.com/uc?export=download&confirm=t&id=1gx2OxR0wyMvj0TuigreXBo5VbGhN9IQH"
    };
    private string[] _modpackUrls = { $"{BaseReleaseUrl}/required_mods.zip" };
    private string[] _visualUrls = { $"{BaseReleaseUrl}/visual_mods.zip" };
    private string[] _emotesUrls = { $"{BaseReleaseUrl}/emotes.zip" };
    private string[] _shadersUrls = { $"{BaseReleaseUrl}/shaderpacks.zip" };
    private string[] _resourcesUrls = { $"{BaseReleaseUrl}/resourcepacks.zip" };

    public string GamePath { get; }
    public IAuthService AuthService { get; }
    public IInstanceService InstanceService { get; }
    public IVersionManifestService VersionManifestService { get; }
    public IModrinthService ModrinthService { get; }
    public IMinecraftLauncherService LauncherService { get; }
    public IModManagerService ModManagerService { get; }

    public UserProfile? CurrentProfile { get; private set; }
    public InstanceConfig? ActiveInstance { get; private set; }
    public bool HasCompletedTutorial { get; private set; }

    public HomeViewModel HomePage => _homePage ??= _serviceProvider.GetRequiredService<HomeViewModel>();
    public ProfilesViewModel ProfilesPage => _profilesPage ??= _serviceProvider.GetRequiredService<ProfilesViewModel>();
    public WardrobeViewModel WardrobePage => _wardrobePage ??= _serviceProvider.GetRequiredService<WardrobeViewModel>();

    [ObservableProperty] private NavigationTab _currentTab = NavigationTab.Home;
    [ObservableProperty] private bool _isTransitionReversed;
    [ObservableProperty] private ViewModelBase? _currentPageViewModel;
    [ObservableProperty] private ViewModelBase? _activeModalViewModel;

    [ObservableProperty] private bool _isAuthenticated;
    [ObservableProperty] private bool _isAuthChecking = true;
    [ObservableProperty] private bool _isLoggingIn;
    [ObservableProperty] private bool _isPasswordVisible;
    [ObservableProperty] private string _loginInput = string.Empty;
    [ObservableProperty] private string _passwordInput = string.Empty;
    [ObservableProperty] private string _authError = string.Empty;

    [ObservableProperty] private string _playerUsername = string.Empty;
    [ObservableProperty] private string _playerRank = "Игрок";
    [ObservableProperty] private byte[]? _playerSkinBytes;
    [ObservableProperty] private byte[]? _playerCapeBytes;

    [ObservableProperty] private string _onlineCountText = "0/50";
    [ObservableProperty] private string _serverStateText = "Проверка сервера...";
    [ObservableProperty] private bool _isServerOnline;
    [ObservableProperty] private bool _hasOnlineHeads;
    public ObservableCollection<Bitmap> OnlinePlayerHeads { get; } = new();

    [ObservableProperty] private string _serverNews = "Загрузка новостей...";
    [ObservableProperty] private string _newsTitle = "Обновление CapeLand";
    [ObservableProperty] private string _newsSummary = "Нажмите, чтобы прочитать подробности обновления...";
    [ObservableProperty] private Bitmap? _newsBannerBitmap;
    [ObservableProperty] private bool _hasNewsBanner;
    [ObservableProperty] private string _newsMdUrl = string.Empty;

    [ObservableProperty] private double _userZoomScale = 1.0;
    [ObservableProperty] private double _effectiveUiScale = 1.0;
    [ObservableProperty] private int _allocatedRamMb = 3072;
    [ObservableProperty] private int _maxSystemRamMb = 8192;
    [ObservableProperty] private bool _closeAfterLaunch = true;

    [ObservableProperty] private string _currentCoreVersion = "0.0.0";
    [ObservableProperty] private string _currentModpackVersion = "0.0.0";
    [ObservableProperty] private string _currentVisualVersion = "0.0.0";
    [ObservableProperty] private string _currentEmotesVersion = "0.0.0";
    [ObservableProperty] private string _currentShadersVersion = "0.0.0";
    [ObservableProperty] private string _currentResourcesVersion = "0.0.0";
    [ObservableProperty] private string _currentLauncherVersion = "1.1.2";

    [ObservableProperty] private string _latestCoreVersion = "1.0.0";
    [ObservableProperty] private string _latestModpackVersion = "1.0.0";
    [ObservableProperty] private string _latestVisualVersion = "1.0.0";
    [ObservableProperty] private string _latestEmotesVersion = "1.0.0";
    [ObservableProperty] private string _latestShadersVersion = "1.0.0";
    [ObservableProperty] private string _latestResourcesVersion = "1.0.0";
    [ObservableProperty] private string _latestLauncherVersion = "1.1.2";

    [ObservableProperty] private bool _isCoreUpdateAvailable;
    [ObservableProperty] private bool _isModpackUpdateAvailable;
    [ObservableProperty] private bool _isVisualUpdateAvailable;
    [ObservableProperty] private bool _isEmotesUpdateAvailable;
    [ObservableProperty] private bool _isShadersUpdateAvailable;
    [ObservableProperty] private bool _isResourcesUpdateAvailable;
    [ObservableProperty] private bool _isLauncherUpdateAvailable;

    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _statusText = "Готов к запуску";
    [ObservableProperty] private string _statusTextColor = "#D4D4D8";
    [ObservableProperty] private bool _isBusy;

    public bool IsHomeTab => CurrentTab == NavigationTab.Home;
    public bool IsProfilesTab => CurrentTab == NavigationTab.Profiles;
    public bool IsWardrobeTab => CurrentTab == NavigationTab.Wardrobe;
    public double ActiveTabPillOffsetX => CurrentTab switch
    {
        NavigationTab.Profiles => 104,
        NavigationTab.Wardrobe => 208,
        _ => 0
    };
    public bool IsModalOpen => ActiveModalViewModel != null;
    public bool IsHomeSkinActive => IsAuthenticated && IsHomeTab && !IsModalOpen && !HomePage.IsTutorialOpen;
    public bool IsWardrobeSkinActive => IsAuthenticated && IsWardrobeTab && !IsModalOpen;

    public MainViewModel(
        IGamePathService gamePathService,
        IAuthService authService,
        IInstanceService instanceService,
        IVersionManifestService versionManifestService,
        IModrinthService modrinthService,
        IMinecraftLauncherService launcherService,
        IModManagerService modManagerService,
        IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
        _httpClient = HttpClientPool.Shared;
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");

        GamePath = gamePathService.GetGameFolderPath();
        _settingsFilePath = Path.Combine(GamePath, "launcher_settings.json");
        _versionsFilePath = Path.Combine(GamePath, "installed_versions.json");

        AuthService = authService;
        InstanceService = instanceService;
        VersionManifestService = versionManifestService;
        ModrinthService = modrinthService;
        LauncherService = launcherService;
        ModManagerService = modManagerService;

        _managedMods.Add(new ManagedModInfo(
            "skins",
            "1.0.0",
            "capeland-skins-1.0.0.jar",
            new[] { "https://gitlab.com/MazeFS/capelauncher/-/raw/main/capeland-skins-1.0.0.jar?ref_type=heads&inline=false" },
            SupportedMcPrefix: "26."));

        InitSystemRamBounds();
        LoadSettings();

        InstanceConfig official = InstanceService.EnsureDefaultOfficialInstance(_officialMcVersion, _officialFabricLoaderVersion);
        var allInstances = InstanceService.LoadAllInstances(includeHidden: true);
        ActiveInstance = allInstances.FirstOrDefault(i => string.Equals(i.Id, _selectedInstanceId, StringComparison.OrdinalIgnoreCase))
                         ?? allInstances.FirstOrDefault(i => !i.IsHidden)
                         ?? official;

        _isInitializing = false;
        // Initialization moved to InitializeAsync() to avoid fire-and-forget in constructor
    }

    public async Task InitializeAsync()
    {
        // Initialize current page to Home (now safe after constructor, avoids circular DI dependency)
        CurrentPageViewModel = HomePage;

        // Subscribe to HomePage property changes
        HomePage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HomeViewModel.IsTutorialOpen))
                OnPropertyChanged(nameof(IsHomeSkinActive));
        };

        // Start background initialization tasks with proper cancellation support
        _manifestLoadTask = CheckForUpdatesAndNewsAsync(_shutdownCts.Token);
        _ = RestoreSessionAndStatusAsync(_shutdownCts.Token);

        // Wait for manifest load to complete (or at least start)
        if (_manifestLoadTask != null)
        {
            try
            {
                await _manifestLoadTask;
            }
            catch (OperationCanceledException)
            {
                // Expected on shutdown
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "InitializeAsync:CheckForUpdatesAndNewsAsync");
            }
        }
    }

    private void InitSystemRamBounds()
    {
        try
        {
            int totalMb = (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024));
            MaxSystemRamMb = Math.Clamp((totalMb - 1024) / 512 * 512, 2048, 16384);
            AllocatedRamMb = totalMb <= 4096 ? 2048 : totalMb <= 8192 ? 3072 : 4096;
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InitSystemRamBounds");
            MaxSystemRamMb = 8192;
            AllocatedRamMb = 3072;
        }
    }

    partial void OnCurrentTabChanged(NavigationTab value)
    {
        OnPropertyChanged(nameof(IsHomeTab));
        OnPropertyChanged(nameof(IsProfilesTab));
        OnPropertyChanged(nameof(IsWardrobeTab));
        OnPropertyChanged(nameof(ActiveTabPillOffsetX));
        OnPropertyChanged(nameof(IsHomeSkinActive));
        OnPropertyChanged(nameof(IsWardrobeSkinActive));

        CurrentPageViewModel = value switch
        {
            NavigationTab.Profiles => ProfilesPage,
            NavigationTab.Wardrobe => WardrobePage,
            _ => HomePage
        };

        if (value == NavigationTab.Wardrobe)
            WardrobePage.OnActivated();
        else if (value == NavigationTab.Profiles)
            ProfilesPage.ReloadProfiles();
        else
            HomePage.RefreshActiveInstanceInfo();
    }

    partial void OnActiveModalViewModelChanged(ViewModelBase? value)
    {
        OnPropertyChanged(nameof(IsModalOpen));
        OnPropertyChanged(nameof(IsHomeSkinActive));
        OnPropertyChanged(nameof(IsWardrobeSkinActive));
    }

    partial void OnIsAuthenticatedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsHomeSkinActive));
        OnPropertyChanged(nameof(IsWardrobeSkinActive));
    }

    partial void OnAllocatedRamMbChanged(int value) { if (!_isInitializing) SaveSettings(); }
    partial void OnCloseAfterLaunchChanged(bool value) { if (!_isInitializing) SaveSettings(); }
    partial void OnUserZoomScaleChanged(double value) { if (!_isInitializing) SaveSettings(); }

    public void SwitchTab(NavigationTab tab)
    {
        if (CurrentTab == tab) return;
        IsTransitionReversed = (int)tab < (int)CurrentTab;
        CurrentTab = tab;
    }

    [RelayCommand]
    private void SwitchToHome() => SwitchTab(NavigationTab.Home);

    [RelayCommand]
    private void SwitchToProfiles() => SwitchTab(NavigationTab.Profiles);

    [RelayCommand]
    private void SwitchToWardrobe() => SwitchTab(NavigationTab.Wardrobe);

    public void SelectInstance(InstanceConfig? instance)
    {
        ActiveInstance = instance;
        if (instance != null)
        {
            _selectedInstanceId = instance.Id;
            SaveSettings();
        }
        HomePage.RefreshActiveInstanceInfo();
        ProfilesPage.UpdateActiveHighlights();
    }

    public void RefreshProfiles() => ProfilesPage.ReloadProfiles();
    public void RefreshActiveInstanceUi() => HomePage.RefreshActiveInstanceInfo();

    public void MarkTutorialCompleted()
    {
        HasCompletedTutorial = true;
        SaveSettings();
    }

    public void OpenCreateInstanceModal() =>
        ActiveModalViewModel = new CreateInstanceViewModel(this);

    public void OpenInstanceManageModal(InstanceConfig instance, int initialTabIndex = 0) =>
        ActiveModalViewModel = new InstanceManageViewModel(this, instance, initialTabIndex);

    [RelayCommand]
    public void OpenNewsDetailModal() =>
        ActiveModalViewModel = new NewsDetailModalViewModel(this);

    [RelayCommand]
    private void OpenServerInfoModal() =>
        ActiveModalViewModel = new ServerInfoModalViewModel(this);

    [RelayCommand]
    public void OpenAccountModal()
    {
        if (!IsAuthenticated || CurrentProfile == null) return;
        ActiveModalViewModel = new AccountModalViewModel(this);
    }

    [RelayCommand]
    private void OpenSettingsModal() =>
        ActiveModalViewModel = _serviceProvider.GetRequiredService<SettingsViewModel>();

    [RelayCommand]
    public void CloseActiveModal() => ActiveModalViewModel = null;

    public async Task<string> LoadNewsMarkdownAsync()
    {
        if (!string.IsNullOrWhiteSpace(_cachedNewsMarkdown))
            return _cachedNewsMarkdown;

        string rawMd = string.Empty;
        if (!string.IsNullOrWhiteSpace(NewsMdUrl))
        {
            try
            {
                string targetUrl = NewsMdUrl.Replace("/-/blob/", "/-/raw/", StringComparison.OrdinalIgnoreCase);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                rawMd = await _httpClient.GetStringAsync(targetUrl, cts.Token);
            }
            catch (Exception ex)
            {
                rawMd = $"**Не удалось загрузить новость с сервера:** {ex.Message}\n\n---\n\n{ServerNews}";
            }
        }
        else
        {
            rawMd = ServerNews;
        }

        string cleanMd = rawMd
            .Replace("✦", "*")
            .Replace("◈", ">")
            .Replace("✨", "")
            .Replace("▲", ">")
            .Replace("▪", "-")
            .Replace("▸", ">")
            .Replace("♦", "*")
            .Replace("🚀", "")
            .Replace("🎉", "")
            .Replace("🔐", "")
            .Replace("🧍‍♂️", "")
            .Replace("🧍", "")
            .Replace("⚙️", "")
            .Replace("⚙", "")
            .Replace("🌍", "")
            .Replace("🎮", "")
            .Replace("📦", "")
            .Replace("💬", "")
            .Replace("🌐", "")
            .Replace("❤️", "")
            .Replace("❤", "")
            .Replace("\uFE0F", "");

        _cachedNewsMarkdown = cleanMd;
        return cleanMd;
    }
    private async Task LoadNewsBannerAsync(string? imageUrl, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var old = NewsBannerBitmap;
                NewsBannerBitmap = null;
                HasNewsBanner = false;
                old?.Dispose();
            });
            return;
        }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            byte[] data = await _httpClient.GetByteArrayAsync(imageUrl, cts.Token);
            using var ms = new MemoryStream(data);
            var bmp = new Bitmap(ms);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var old = NewsBannerBitmap;
                NewsBannerBitmap = bmp;
                HasNewsBanner = true;
                old?.Dispose();
            });
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "LoadNewsBannerAsync");
        }
    }

    private async Task RestoreSessionAndStatusAsync(CancellationToken cancellationToken)
    {
        // Start server polling with proper cancellation support
        _ = PollServerStatusLoopAsync(cancellationToken);

        try
        {
            var profile = await AuthService.TryRestoreSessionAsync();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (profile != null)
                {
                    ApplyAuthenticatedProfile(profile, loadCachedImmediately: true);
                }
                IsAuthChecking = false;
            });

            if (profile != null)
            {
                await RefreshTexturesInBackgroundAsync(profile);
            }
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsAuthChecking = false);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "RestoreSessionAndStatusAsync");
            await Dispatcher.UIThread.InvokeAsync(() => IsAuthChecking = false);
        }
    }

    private async Task PollServerStatusLoopAsync(CancellationToken cancellationToken)
    {
        await FetchServerStatusAsync(cancellationToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(25));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            await FetchServerStatusAsync(cancellationToken);
        }
    }

    private async Task FetchServerStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            string json = await _httpClient.GetStringAsync("https://capeland.ru/api/server/status", cts.Token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            bool online = root.TryGetProperty("online", out var o) && o.GetBoolean();
            int players = root.TryGetProperty("players", out var p) ? p.GetInt32() : 0;
            int max = root.TryGetProperty("maxPlayers", out var m) ? m.GetInt32() : 50;

            var names = new List<string>();
            if (root.TryGetProperty("onlinePlayers", out var listProp) && listProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in listProp.EnumerateArray())
                {
                    string? n = item.GetString();
                    if (!string.IsNullOrWhiteSpace(n)) names.Add(n.Trim());
                }
            }

            using var gate = new SemaphoreSlim(6);
            var headTasks = names.Take(16).Select(async name =>
            {
                await gate.WaitAsync(cts.Token);
                try { return await AuthService.FetchPlayerHeadBitmapAsync(name); }
                finally { gate.Release(); }
            });

            Bitmap?[] fetchedHeads = await Task.WhenAll(headTasks);
            var validHeads = fetchedHeads.Where(b => b != null).Cast<Bitmap>().ToList();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsServerOnline = online;
                OnlineCountText = $"{players}/{max}";
                ServerStateText = online ? "Сервер онлайн" : "Технический перерыв";

                var oldHeads = OnlinePlayerHeads.ToList();
                OnlinePlayerHeads.Clear();
                foreach (var head in validHeads) OnlinePlayerHeads.Add(head);
                HasOnlineHeads = OnlinePlayerHeads.Count > 0;

                foreach (var old in oldHeads) old.Dispose();
            });
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown, don't update UI
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "FetchServerStatusAsync");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsServerOnline = false;
                OnlineCountText = "0/50";
                ServerStateText = "Нет связи с сервером";
            });
        }
    }

    private void ApplyAuthenticatedProfile(UserProfile profile, bool loadCachedImmediately)
    {
        CurrentProfile = profile;
        PlayerUsername = profile.Username;
        PlayerRank = profile.Rank;

        if (loadCachedImmediately)
        {
            PlayerSkinBytes = AuthService.LoadCachedSkinBytes();
            PlayerCapeBytes = AuthService.LoadCachedCapeBytes();
        }

        WardrobePage.SyncFromMainTextures();
        IsAuthenticated = true;
        AuthError = string.Empty;
        PasswordInput = string.Empty;
        IsPasswordVisible = false;
    }

    private async Task RefreshTexturesInBackgroundAsync(UserProfile profile)
    {
        var (skin, cape) = await AuthService.RefreshAndCacheTexturesAsync(profile);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (skin != null) PlayerSkinBytes = skin;
            PlayerCapeBytes = cape;
            WardrobePage.SyncFromMainTextures();
        });
    }

    public void UpdateProfileSkin(string newSkinUrl, byte[] skinBytes)
    {
        PlayerSkinBytes = skinBytes;
        if (CurrentProfile != null)
        {
            CurrentProfile = CurrentProfile with { SkinUrl = newSkinUrl };
            AuthService.UpdateStoredProfile(CurrentProfile);
        }
        WardrobePage.SyncFromMainTextures();
    }

    public void UpdateProfileCape(string newCapeUrl, byte[] capeBytes)
    {
        PlayerCapeBytes = capeBytes;
        if (CurrentProfile != null)
        {
            CurrentProfile = CurrentProfile with { CapeUrl = newCapeUrl };
            AuthService.UpdateStoredProfile(CurrentProfile);
        }
        WardrobePage.SyncFromMainTextures();
    }

    public void UpdateStoredProfile(UserProfile profile)
    {
        CurrentProfile = profile;
        AuthService.UpdateStoredProfile(profile);
    }

    [RelayCommand]
    private async Task LoginAsync()
    {
        AuthError = string.Empty;
        IsLoggingIn = true;

        try
        {
            var profile = await AuthService.LoginAsync(LoginInput, PasswordInput);
            ApplyAuthenticatedProfile(profile, loadCachedImmediately: false);
            await RefreshTexturesInBackgroundAsync(profile);
        }
        catch (Exception ex)
        {
            AuthError = ex.Message;
        }
        finally
        {
            IsLoggingIn = false;
        }
    }

    public void Logout()
    {
        AuthService.Logout();
        CurrentProfile = null;
        ActiveModalViewModel = null;
        IsAuthenticated = false;
        PlayerUsername = string.Empty;
        PlayerSkinBytes = null;
        PlayerCapeBytes = null;
        PasswordInput = string.Empty;
        IsPasswordVisible = false;
        AuthError = string.Empty;

        // Dispose Bitmaps to prevent leaks
        NewsBannerBitmap?.Dispose();
        NewsBannerBitmap = null;
        HasNewsBanner = false;

        foreach (var head in OnlinePlayerHeads)
            head.Dispose();
        OnlinePlayerHeads.Clear();
        HasOnlineHeads = false;

        SwitchTab(NavigationTab.Home);
    }

    [RelayCommand]
    private void TogglePasswordVisibility() => IsPasswordVisible = !IsPasswordVisible;

    [RelayCommand]
    private void OpenWebsite() => OpenUrl("https://capeland.ru");

    [RelayCommand]
    private void OpenDiscord() => OpenUrl(_discordInviteUrl);

    private static void OpenUrl(string url)
    {
        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                Process.Start(new ProcessStartInfo { FileName = "open", ArgumentList = { url }, UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo { FileName = "xdg-open", ArgumentList = { url }, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "OpenUrl");
        }
    }

    private async Task CheckForUpdatesAndNewsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            string url = $"{BaseReleaseUrl}/version.json?nocache={DateTime.UtcNow.Ticks}";
            string json = await _httpClient.GetStringAsync(url, cts.Token);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string newsText = root.TryGetProperty("news", out var newsProp)
                ? newsProp.GetString()?.Trim() ?? ""
                : "";

            string? rawNewsTitle = ReadStringProperty(root, "news_title");
            string? rawNewsSummary = ReadStringProperty(root, "news_summary");
            string? rawNewsImage = ReadStringProperty(root, "news_image");
            string? rawNewsMd = ReadStringProperty(root, "news_md_url");

            string? discord = ReadStringProperty(root, "discord_url");
            if (!string.IsNullOrWhiteSpace(discord)) _discordInviteUrl = discord;

            string? remoteLauncher = ReadStringProperty(root, "launcher") ?? ReadStringProperty(root, "launcher_version");
            string? remoteCore = ReadStringProperty(root, "core");
            string? remoteModpack = ReadStringProperty(root, "modpack");
            string? remoteVisual = ReadStringProperty(root, "visual");
            string? remoteEmotes = ReadStringProperty(root, "emotes");
            string? remoteShaders = ReadStringProperty(root, "shaders");
            string? remoteResources = ReadStringProperty(root, "resources");

            string mcVersion = _officialMcVersion;
            int javaMajor = _officialJavaMajor;
            string? fabricLoader = _officialFabricLoaderVersion;

            if (root.TryGetProperty("minecraft", out var mcObj) && mcObj.ValueKind == JsonValueKind.Object)
            {
                string? rawVer = ReadStringProperty(mcObj, "version");
                if (!string.IsNullOrWhiteSpace(rawVer))
                    mcVersion = rawVer.Replace("-fabric", "", StringComparison.OrdinalIgnoreCase).Trim();

                if (mcObj.TryGetProperty("java_major", out var javaProp) && javaProp.TryGetInt32(out int parsedJava) && parsedJava >= 8)
                    javaMajor = parsedJava;

                fabricLoader = ReadStringProperty(mcObj, "fabric_loader") ?? fabricLoader;
            }

            _officialMcVersion = mcVersion;
            _officialJavaMajor = javaMajor;
            _officialFabricLoaderVersion = fabricLoader;
            _launcherDownloadUrl = ResolveOsLauncherUrl(root);
            _coreUrls = ReadUrlArray(root, "core", _coreUrls);
            _modpackUrls = ReadUrlArray(root, "modpack", _modpackUrls);
            _visualUrls = ReadUrlArray(root, "visual", _visualUrls);
            _emotesUrls = ReadUrlArray(root, "emotes", _emotesUrls);
            _shadersUrls = ReadUrlArray(root, "shaders", _shadersUrls);
            _resourcesUrls = ReadUrlArray(root, "resources", _resourcesUrls);

            ParseManagedMods(root);
            _isManifestLoaded = true;
            _cachedNewsMarkdown = null;

            string formattedNews = !string.IsNullOrWhiteSpace(newsText)
                ? FormatMonochromeNews(newsText)
                : "Добро пожаловать на **CapeLand**!";

            string resolvedTitle = !string.IsNullOrWhiteSpace(rawNewsTitle)
                ? rawNewsTitle
                : ExtractFallbackTitle(formattedNews);

            string resolvedSummary = !string.IsNullOrWhiteSpace(rawNewsSummary)
                ? rawNewsSummary
                : ExtractFallbackSummary(formattedNews);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ServerNews = formattedNews;
                NewsTitle = resolvedTitle;
                NewsSummary = resolvedSummary;
                NewsMdUrl = rawNewsMd ?? string.Empty;

                if (!string.IsNullOrEmpty(remoteLauncher))
                {
                    LatestLauncherVersion = remoteLauncher;
                    IsLauncherUpdateAvailable = !string.IsNullOrEmpty(_launcherDownloadUrl) &&
                                                IsRemoteNewer(CurrentLauncherVersion, remoteLauncher);
                }

                if (!string.IsNullOrEmpty(remoteCore))
                {
                    LatestCoreVersion = remoteCore;
                    IsCoreUpdateAvailable = CurrentCoreVersion != "0.0.0" && IsRemoteNewer(CurrentCoreVersion, remoteCore);
                }

                if (!string.IsNullOrEmpty(remoteModpack))
                {
                    LatestModpackVersion = remoteModpack;
                    IsModpackUpdateAvailable = CurrentModpackVersion != "0.0.0" && IsRemoteNewer(CurrentModpackVersion, remoteModpack);
                }

                if (!string.IsNullOrEmpty(remoteVisual))
                {
                    LatestVisualVersion = remoteVisual;
                    IsVisualUpdateAvailable = CurrentVisualVersion != "0.0.0" && IsRemoteNewer(CurrentVisualVersion, remoteVisual);
                }

                if (!string.IsNullOrEmpty(remoteEmotes))
                {
                    LatestEmotesVersion = remoteEmotes;
                    IsEmotesUpdateAvailable = CurrentEmotesVersion != "0.0.0" && IsRemoteNewer(CurrentEmotesVersion, remoteEmotes);
                }

                if (!string.IsNullOrEmpty(remoteShaders))
                {
                    LatestShadersVersion = remoteShaders;
                    IsShadersUpdateAvailable = CurrentShadersVersion != "0.0.0" && IsRemoteNewer(CurrentShadersVersion, remoteShaders);
                }

                if (!string.IsNullOrEmpty(remoteResources))
                {
                    LatestResourcesVersion = remoteResources;
                    IsResourcesUpdateAvailable = CurrentResourcesVersion != "0.0.0" && IsRemoteNewer(CurrentResourcesVersion, remoteResources);
                }

                var updatedOfficial = InstanceService.EnsureDefaultOfficialInstance(_officialMcVersion, _officialFabricLoaderVersion);
                if (ActiveInstance?.IsOfficialServer == true)
                {
                    ActiveInstance = updatedOfficial;
                    HomePage.RefreshActiveInstanceInfo();
                }
                ProfilesPage.ReloadProfiles();
            });

            await LoadNewsBannerAsync(rawNewsImage, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CheckForUpdatesAndNewsAsync");
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ServerNews == "Загрузка новостей...")
                {
                    ServerNews = "Не удалось загрузить новости. Проверьте подключение к интернету.";
                    NewsTitle = "Новости недоступны";
                    NewsSummary = "Проверьте подключение к интернету.";
                }
            });
        }
    }

    private static string ExtractFallbackTitle(string formatted)
    {
        string[] lines = formatted.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return "Новости CapeLand";
        string first = lines[0].Trim('#', '*', ' ', '✦', '▪', '▲', '◈', '▸');
        return string.IsNullOrWhiteSpace(first) ? "Новости CapeLand" : first;
    }

    private static string ExtractFallbackSummary(string formatted)
    {
        string[] lines = formatted.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length <= 1) return "Нажмите, чтобы прочитать подробнее...";
        string body = string.Join(" ", lines.Skip(1)).Trim();
        return body.Length > 90 ? body[..87].TrimEnd() + "..." : body;
    }

    private void ParseManagedMods(JsonElement root)
    {
        if (!root.TryGetProperty("managed_mods", out var mmProp) || mmProp.ValueKind != JsonValueKind.Array)
            return;

        foreach (var item in mmProp.EnumerateArray())
        {
            string? key = ReadStringProperty(item, "key");
            string? fileName = ReadStringProperty(item, "filename");
            string version = ReadStringProperty(item, "version") ?? "1.0.0";
            string? sha1 = ReadStringProperty(item, "sha1");
            string? mcPrefix = ReadStringProperty(item, "mc_prefix");

            var urls = new List<string>();
            if (item.TryGetProperty("urls", out var urlsProp) && urlsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var u in urlsProp.EnumerateArray())
                {
                    string? s = u.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(s)) urls.Add(s);
                }
            }
            else
            {
                string? single = ReadStringProperty(item, "url");
                if (!string.IsNullOrWhiteSpace(single)) urls.Add(single);
            }

            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(fileName) && urls.Count > 0)
            {
                _managedMods.RemoveAll(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
                _managedMods.Add(new ManagedModInfo(key, version, fileName, urls.ToArray(), sha1, mcPrefix));
            }
        }
    }

    public async Task PlayInstanceAsync(InstanceConfig instance)
    {
        if (IsBusy) return;

        if (!IsAuthenticated || string.IsNullOrWhiteSpace(PlayerUsername))
        {
            StatusText = "Ошибка: Сначала войдите в аккаунт.";
            StatusTextColor = "#F87171";
            return;
        }

        string cleanNick = PlayerUsername.Trim();
        if (!Regex.IsMatch(cleanNick, "^[a-zA-Z0-9_]{3,16}$"))
        {
            StatusText = "Некорректный никнейм аккаунта.";
            StatusTextColor = "#F87171";
            return;
        }

        if (instance.IsOfficialServer && !instance.IsSetupCompleted)
        {
            ActiveModalViewModel = new ServerSetupViewModel(this, instance);
            return;
        }

        IsBusy = true;
        ProgressValue = 0;
        StatusTextColor = "#D4D4D8";

        try
        {
            if (_manifestLoadTask != null) await _manifestLoadTask;
            if (!_isManifestLoaded)
            {
                StatusText = "Получение манифеста обновлений...";
                await CheckForUpdatesAndNewsAsync(_shutdownCts.Token);
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && IsLauncherUpdateAvailable)
            {
                await PerformLauncherUpdateAsync(_shutdownCts.Token);
                return;
            }

            string versionIdToLaunch;
            string vanillaVersionId = instance.MinecraftVersion;
            string? mainClassToUse = null;
            int requiredJava = instance.IsOfficialServer ? _officialJavaMajor : 17;

            if (instance.IsOfficialServer)
            {
                await PrepareOfficialServerInstanceAsync(instance, _shutdownCts.Token);
                versionIdToLaunch = $"{_officialMcVersion}-fabric";
                vanillaVersionId = _officialMcVersion;
            }
            else
            {
                var installProgress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = p.Percent * 0.70;
                    StatusText = p.Status;
                });

                InstalledVersionInfo installed = await EnsureInstanceCoreInstalledAsync(instance, installProgress, _shutdownCts.Token);
                versionIdToLaunch = installed.VersionId;
                vanillaVersionId = installed.VanillaVersionId;
                mainClassToUse = installed.MainClass;
                requiredJava = installed.RequiredJavaMajor;
            }

            var syncProgress = new Progress<(double Percent, string Status)>(p =>
            {
                StatusText = p.Status;
            });
            await InstanceService.SyncManagedModsAsync(instance, _managedMods, ModrinthService, syncProgress);

            await EnsureJavaRuntimeAsync(requiredJava, _shutdownCts.Token);

            SaveSettings();
            StatusText = $"Запуск {instance.Name}...";
            ProgressValue = 92;

            string instanceDir = InstanceService.GetInstanceDirectory(instance.Id);
            int ramToUse = instance.CustomRamMb ?? AllocatedRamMb;

            Process? startedProcess = null;
            var request = new LaunchRequest(
                Username: cleanNick,
                VersionId: versionIdToLaunch,
                VanillaVersionId: vanillaVersionId,
                GameDirectory: instanceDir,
                MainClass: mainClassToUse,
                AutoConnectServer: instance.AutoConnectServer,
                AllocatedRamMb: ramToUse,
                RequiredJavaMajor: requiredJava,
                ExtraJvmArgs: instance.ExtraJvmArgs);

            await LauncherService.LaunchAsync(
                request,
                (status, percent) =>
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        StatusText = status;
                        ProgressValue = 92 + (percent * 0.08);
                    });
                },
                proc => startedProcess = proc,
                _shutdownCts.Token);

            StatusText = $"{instance.Name} запущен. Приятной игры!";

            if (startedProcess != null)
            {
                _ = TrackGameSessionAsync(instance, startedProcess, _shutdownCts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "Превышено время ожидания ответа от сервера. Попробуйте ещё раз.";
            StatusTextColor = "#F87171";
        }
        catch (Exception ex)
        {
            StatusText = $"Ошибка: {ex.Message}";
            StatusTextColor = "#F87171";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task TrackGameSessionAsync(InstanceConfig instance, Process gameProcess, CancellationToken cancellationToken)
    {
        var sessionTimer = Stopwatch.StartNew();
        bool isHidden = false;

        if (CloseAfterLaunch)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop &&
                    desktop.MainWindow != null)
                {
                    desktop.MainWindow.Hide();
                    isHidden = true;
                }
            });
        }

        try
        {
            await gameProcess.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutdown requested, stop tracking
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "TrackGameSessionAsync:WaitForExitAsync");
        }
        finally
        {
            sessionTimer.Stop();
            InstanceService.RecordPlayTime(instance, sessionTimer.Elapsed);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ProfilesPage.ReloadProfiles();
                HomePage.RefreshActiveInstanceInfo();

                if (isHidden)
                {
                    if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.Shutdown();
                    }
                    else
                    {
                        Environment.Exit(0);
                    }
                }
            });
        }
    }

    public async Task<InstalledVersionInfo> EnsureInstanceCoreInstalledAsync(
        InstanceConfig instance,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var versions = await VersionManifestService.GetMinecraftVersionsAsync(releasesOnly: false, cancellationToken: cancellationToken);
        McVersionEntry? targetEntry = versions.FirstOrDefault(v =>
            string.Equals(v.Id, instance.MinecraftVersion, StringComparison.OrdinalIgnoreCase));

        if (targetEntry == null)
            throw new Exception($"Версия Minecraft {instance.MinecraftVersion} не найдена в манифесте.");

        return await VersionManifestService.InstallVersionAsync(
            targetEntry,
            instance.LoaderType,
            instance.LoaderVersion,
            EnsureJavaAndGetExeAsync,
            progress,
            cancellationToken);
    }

    private async Task<string> EnsureJavaAndGetExeAsync(
        int requiredMajor,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct)
    {
        await EnsureJavaRuntimeAsync(requiredMajor, ct);
        string runtimeDir = Path.Combine(InstanceService.SharedPath, "runtime", $"jre-{requiredMajor}");
        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "java.exe" : "java";
        string? exe = Directory.Exists(runtimeDir)
            ? Directory.GetFiles(runtimeDir, exeName, SearchOption.AllDirectories).FirstOrDefault()
            : null;
        return exe ?? exeName;
    }

    private async Task PrepareOfficialServerInstanceAsync(InstanceConfig official, CancellationToken cancellationToken)
    {
        string sharedPath = InstanceService.SharedPath;
        string instanceDir = InstanceService.GetInstanceDirectory(official.Id);
        string modsFolder = Path.Combine(instanceDir, "mods");
        string shadersFolder = Path.Combine(instanceDir, "shaderpacks");
        string resourcePacksFolder = Path.Combine(instanceDir, "resourcepacks");
        string emotesFolder = Path.Combine(instanceDir, "emotes");

        if (!HasOfficialCoreOnDisk() || IsCoreUpdateAvailable)
        {
            if (IsCoreUpdateAvailable)
            {
                StatusText = "Обновление официального ядра...";
                SafeDeleteDirectory(Path.Combine(sharedPath, "versions", _officialMcVersion));
                SafeDeleteDirectory(Path.Combine(sharedPath, "versions", $"{_officialMcVersion}-fabric"));
            }

            var coreProgress = new Progress<(double Percent, string Status)>(p =>
            {
                ProgressValue = p.Percent * 0.30;
                StatusText = $"Ядро: {p.Status}";
            });

            await ModManagerService.DownloadAndExtractPackAsync(_coreUrls, sharedPath, coreProgress, cancellationToken);
            UnwrapNestedCoreFolders(sharedPath);

            if (!HasOfficialCoreOnDisk())
                throw new Exception($"Ядро {_officialMcVersion} распаковано некорректно.");

            CurrentCoreVersion = LatestCoreVersion;
            IsCoreUpdateAvailable = false;
            SaveInstalledVersions();
        }

        bool hasRequiredMods = Directory.Exists(modsFolder) &&
                               Directory.GetFiles(modsFolder, "*.jar", SearchOption.TopDirectoryOnly).Length > 0;

        if (!hasRequiredMods || IsModpackUpdateAvailable)
        {
            var reqProgress = new Progress<(double Percent, string Status)>(p =>
            {
                ProgressValue = 30 + (p.Percent * 0.18);
                StatusText = $"Обязательные моды: {p.Status}";
            });

            await InstallModArchiveWithManifestAsync(
                _modpackUrls, modsFolder, Path.Combine(instanceDir, "required_mods_list.txt"),
                Path.Combine(instanceDir, "_temp_required"), wipeAllModsIfNoManifest: IsModpackUpdateAvailable, reqProgress, _shutdownCts.Token);

            CurrentModpackVersion = LatestModpackVersion;
            IsModpackUpdateAvailable = false;
            SaveInstalledVersions();
        }

        string visualListPath = Path.Combine(instanceDir, "visual_mods_list.txt");
        if (official.IncludeVisualMods && (!File.Exists(visualListPath) || IsVisualUpdateAvailable))
        {
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                ProgressValue = 48 + (p.Percent * 0.14);
                StatusText = $"Визуальные моды: {p.Status}";
            });

            await InstallModArchiveWithManifestAsync(
                _visualUrls, modsFolder, visualListPath, Path.Combine(instanceDir, "_temp_visual"),
                wipeAllModsIfNoManifest: false, progress, _shutdownCts.Token);

            CurrentVisualVersion = LatestVisualVersion;
            IsVisualUpdateAvailable = false;
            SaveInstalledVersions();
        }

        bool hasEmotes = Directory.Exists(emotesFolder) && Directory.GetFiles(emotesFolder, "*", SearchOption.AllDirectories).Length > 0;
        if (official.IncludeEmotes && (!hasEmotes || IsEmotesUpdateAvailable))
        {
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                ProgressValue = 62 + (p.Percent * 0.10);
                StatusText = $"Эмоции: {p.Status}";
            });

            if (IsEmotesUpdateAvailable) SafeDeleteDirectory(emotesFolder);
            await ModManagerService.DownloadAndExtractPackAsync(_emotesUrls, emotesFolder, progress, cancellationToken);

            CurrentEmotesVersion = LatestEmotesVersion;
            IsEmotesUpdateAvailable = false;
            SaveInstalledVersions();
        }

        bool hasShaders = Directory.Exists(shadersFolder) && Directory.GetFiles(shadersFolder, "*", SearchOption.AllDirectories).Length > 0;
        if (official.IncludeShaders && (!hasShaders || IsShadersUpdateAvailable))
        {
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                ProgressValue = 72 + (p.Percent * 0.09);
                StatusText = $"Шейдеры: {p.Status}";
            });

            if (IsShadersUpdateAvailable) SafeDeleteDirectory(shadersFolder);
            await ModManagerService.DownloadAndExtractPackAsync(_shadersUrls, shadersFolder, progress, cancellationToken);
            FlattenArchivesSafely(shadersFolder, "*.zip");

            CurrentShadersVersion = LatestShadersVersion;
            IsShadersUpdateAvailable = false;
            SaveInstalledVersions();
        }

        bool hasResources = Directory.Exists(resourcePacksFolder) && Directory.GetFiles(resourcePacksFolder, "*", SearchOption.AllDirectories).Length > 0;
        if (official.IncludeResourcePacks && (!hasResources || IsResourcesUpdateAvailable))
        {
            var progress = new Progress<(double Percent, string Status)>(p =>
            {
                ProgressValue = 81 + (p.Percent * 0.08);
                StatusText = $"Текстуры: {p.Status}";
            });

            if (IsResourcesUpdateAvailable) SafeDeleteDirectory(resourcePacksFolder);
            await ModManagerService.DownloadAndExtractPackAsync(_resourcesUrls, resourcePacksFolder, progress, cancellationToken);
            FlattenArchivesSafely(resourcePacksFolder, "*.zip");
            EnableAllResourcePacks(instanceDir);

            CurrentResourcesVersion = LatestResourcesVersion;
            IsResourcesUpdateAvailable = false;
            SaveInstalledVersions();
        }
    }

    private async Task EnsureJavaRuntimeAsync(int requiredMajor, CancellationToken cancellationToken)
    {
        if (LauncherService.HasRequiredJava(requiredMajor)) return;

        string runtimeDir = Path.Combine(InstanceService.SharedPath, "runtime", $"jre-{requiredMajor}");
        string os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "mac"
            : "linux";
        string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x64";

        var javaProgress = new Progress<(double Percent, string Status)>(p =>
        {
            ProgressValue = 88 + (p.Percent * 0.04);
            StatusText = $"Загрузка Java {requiredMajor} (один раз): {p.Status}";
        });

        string javaUrl = $"https://api.adoptium.net/v3/binary/latest/{requiredMajor}/ga/{os}/{arch}/jre/hotspot/normal/eclipse";
        await ModManagerService.DownloadAndExtractPackAsync(javaUrl, runtimeDir, javaProgress, cancellationToken);
        ModManagerService.EnsureRuntimeUnixPermissions(runtimeDir);
    }

    private bool HasOfficialCoreOnDisk()
    {
        string shared = InstanceService.SharedPath;
        string versionsFolder = Path.Combine(shared, "versions");
        string librariesFolder = Path.Combine(shared, "libraries");
        string assetsFolder = Path.Combine(shared, "assets");

        string officialJar = Path.Combine(versionsFolder, _officialMcVersion, $"{_officialMcVersion}.jar");
        string officialJson = Path.Combine(versionsFolder, _officialMcVersion, $"{_officialMcVersion}.json");
        bool hasOfficialClient = File.Exists(officialJar) && new FileInfo(officialJar).Length > 0 && File.Exists(officialJson);

        bool hasFabricLoader = Directory.Exists(librariesFolder) &&
                               Directory.GetFiles(librariesFolder, "fabric-loader-*.jar", SearchOption.AllDirectories).Length > 0;

        bool hasAssets = Directory.Exists(assetsFolder) && Directory.GetDirectories(assetsFolder).Length > 0;

        return hasOfficialClient && hasFabricLoader && hasAssets;
    }

    private async Task InstallModArchiveWithManifestAsync(
        string[] urls, string modsFolder, string manifestFilePath,
        string tempDir, bool wipeAllModsIfNoManifest,
        IProgress<(double Percent, string Status)> progress,
        CancellationToken cancellationToken)
    {
        SafeDeleteDirectory(tempDir);

        try
        {
            await ModManagerService.DownloadAndExtractPackAsync(urls, tempDir, progress, cancellationToken);
            string[] newJars = Directory.Exists(tempDir)
                ? Directory.GetFiles(tempDir, "*.jar", SearchOption.AllDirectories)
                : Array.Empty<string>();

            if (newJars.Length == 0)
                throw new Exception("В скачанном архиве модов не найдено ни одного .jar файла.");

            Directory.CreateDirectory(modsFolder);

            if (File.Exists(manifestFilePath))
            {
                foreach (string oldFile in File.ReadAllLines(manifestFilePath))
                {
                    if (string.IsNullOrWhiteSpace(oldFile)) continue;
                    string oldPath = Path.Combine(modsFolder, oldFile.Trim());
                    if (File.Exists(oldPath)) File.Delete(oldPath);
                }
            }
            else if (wipeAllModsIfNoManifest)
            {
                SafeDeleteDirectory(modsFolder);
                Directory.CreateDirectory(modsFolder);
            }

            var installedNames = new List<string>();
            foreach (string jar in newJars)
            {
                string fileName = Path.GetFileName(jar);
                File.Move(jar, Path.Combine(modsFolder, fileName), overwrite: true);
                installedNames.Add(fileName);
            }

            File.WriteAllLines(manifestFilePath, installedNames, new UTF8Encoding(false));
        }
        finally
        {
            SafeDeleteDirectory(tempDir);
        }
    }

    private static void UnwrapNestedCoreFolders(string targetRoot)
    {
        foreach (string nestedName in new[] { "game_core", "clean_mc" })
        {
            string nestedCore = Path.Combine(targetRoot, nestedName);
            if (!Directory.Exists(nestedCore)) continue;

            foreach (string dir in Directory.GetDirectories(nestedCore))
            {
                string destDir = Path.Combine(targetRoot, Path.GetFileName(dir));
                if (Directory.Exists(destDir)) SafeDeleteDirectory(destDir);
                Directory.Move(dir, destDir);
            }

            foreach (string file in Directory.GetFiles(nestedCore))
            {
                File.Copy(file, Path.Combine(targetRoot, Path.GetFileName(file)), overwrite: true);
                File.Delete(file);
            }

            SafeDeleteDirectory(nestedCore);
        }
    }

    private async Task PerformLauncherUpdateAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_launcherDownloadUrl))
        {
            IsLauncherUpdateAvailable = false;
            return;
        }

        var updateProgress = new Progress<(double Percent, string Status)>(p =>
        {
            ProgressValue = p.Percent;
            StatusText = $"Скачивание лаунчера: {p.Status}";
        });

        string newExePath = Path.Combine(GamePath, "CapeLandLauncher_new.exe");
        if (File.Exists(newExePath)) File.Delete(newExePath);

        await ModManagerService.DownloadDirectFileAsync(_launcherDownloadUrl, GamePath, "CapeLandLauncher_new.exe", updateProgress, cancellationToken);
        ApplyWindowsLauncherUpdate(newExePath);
    }

    private void ApplyWindowsLauncherUpdate(string newExe)
    {
        string currentExe = Process.GetCurrentProcess().MainModule?.FileName
            ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CapeLandLauncher.exe");

        if (!File.Exists(newExe)) return;

        var newVerInfo = FileVersionInfo.GetVersionInfo(newExe);
        string downloadedVersion = $"{newVerInfo.FileMajorPart}.{newVerInfo.FileMinorPart}.{newVerInfo.FileBuildPart}";

        if (!IsRemoteNewer(CurrentLauncherVersion, downloadedVersion))
        {
            IsLauncherUpdateAvailable = false;
            try { File.Delete(newExe); } catch (Exception ex) { Log.Catch(ex, "PerformLauncherUpdateAsync:DeleteOldExe"); }
            return;
        }

        int currentPid = Process.GetCurrentProcess().Id;
        string batScript = Path.Combine(Path.GetTempPath(), $"update_capeland_{currentPid}.bat");
        string batContent = $@"@echo off
:wait_loop
tasklist /fi ""PID eq {currentPid}"" | find ""{currentPid}"" > nul
if not errorlevel 1 (
    timeout /t 1 /nobreak > nul
    goto wait_loop
)

copy /y ""{newExe}"" ""{currentExe}"" > nul
del ""{newExe}"" > nul
start """" ""{currentExe}""
del ""%~f0""
";

        File.WriteAllText(batScript, batContent, new UTF8Encoding(false));
        Process.Start(new ProcessStartInfo { FileName = batScript, CreateNoWindow = true, UseShellExecute = false });
        Environment.Exit(0);
    }

    private static void EnableAllResourcePacks(string instanceDir)
    {
        string optionsPath = Path.Combine(instanceDir, "options.txt");
        string resourcePacksFolder = Path.Combine(instanceDir, "resourcepacks");
        if (!Directory.Exists(resourcePacksFolder)) return;

        string[] zipFiles = Directory.GetFiles(resourcePacksFolder, "*.zip");
        if (zipFiles.Length == 0) return;

        var packList = new List<string> { "\"vanilla\"" };
        foreach (string file in zipFiles) packList.Add($"\"file/{Path.GetFileName(file)}\"");
        string packEntry = $"[{string.Join(",", packList)}]";

        try
        {
            var lines = File.Exists(optionsPath) ? File.ReadAllLines(optionsPath).ToList() : new List<string>();
            bool updated = false;
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].StartsWith("resourcePacks:", StringComparison.Ordinal))
                {
                    lines[i] = $"resourcePacks:{packEntry}";
                    updated = true;
                    break;
                }
            }
            if (!updated) lines.Add($"resourcePacks:{packEntry}");
            File.WriteAllLines(optionsPath, lines, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "MainViewModel:WriteResourcePackOptions");
        }
    }

    private void LoadSettings()
    {
        try
        {
            Directory.CreateDirectory(GamePath);

            var asmVer = Assembly.GetExecutingAssembly().GetName().Version;
            CurrentLauncherVersion = asmVer != null
                ? $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}"
                : "1.1.2";

            if (File.Exists(_versionsFilePath))
            {
                using var vDoc = JsonDocument.Parse(File.ReadAllText(_versionsFilePath));
                var vRoot = vDoc.RootElement;
                CurrentCoreVersion = ReadStringProperty(vRoot, "Core") ?? "0.0.0";
                CurrentModpackVersion = ReadStringProperty(vRoot, "Modpack") ?? "0.0.0";
                CurrentVisualVersion = ReadStringProperty(vRoot, "Visual") ?? "0.0.0";
                CurrentEmotesVersion = ReadStringProperty(vRoot, "Emotes") ?? "0.0.0";
                CurrentShadersVersion = ReadStringProperty(vRoot, "Shaders") ?? "0.0.0";
                CurrentResourcesVersion = ReadStringProperty(vRoot, "Resources") ?? "0.0.0";
            }

            if (!HasOfficialCoreOnDisk()) CurrentCoreVersion = "0.0.0";

            if (File.Exists(_settingsFilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_settingsFilePath));
                var root = doc.RootElement;

                if (root.TryGetProperty("AllocatedRamMb", out var ram))
                    AllocatedRamMb = Math.Clamp(ram.GetInt32(), 1024, MaxSystemRamMb);
                if (root.TryGetProperty("CloseAfterLaunch", out var close)) CloseAfterLaunch = close.GetBoolean();
                if (root.TryGetProperty("UserZoomScale", out var zoom))
                    UserZoomScale = Math.Clamp(zoom.GetDouble(), 0.75, 1.45);
                if (root.TryGetProperty("SelectedInstanceId", out var sid) && sid.ValueKind == JsonValueKind.String)
                {
                    string? s = sid.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) _selectedInstanceId = s;
                }
                if (root.TryGetProperty("HasCompletedTutorial", out var tut))
                    HasCompletedTutorial = tut.GetBoolean();
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "MainViewModel:LoadSettings");
        }
    }

    private void SaveInstalledVersions()
    {
        try
        {
            Directory.CreateDirectory(GamePath);
            var versions = new
            {
                Core = CurrentCoreVersion,
                Modpack = CurrentModpackVersion,
                Visual = CurrentVisualVersion,
                Emotes = CurrentEmotesVersion,
                Shaders = CurrentShadersVersion,
                Resources = CurrentResourcesVersion,
                Launcher = CurrentLauncherVersion
            };

            string json = JsonSerializer.Serialize(versions, new JsonSerializerOptions { WriteIndented = true });
            string tmpPath = _versionsFilePath + ".tmp";
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, _versionsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "MainViewModel:SaveInstalledVersions");
        }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(GamePath);
            var settings = new
            {
                AllocatedRamMb,
                CloseAfterLaunch,
                UserZoomScale,
                SelectedInstanceId = _selectedInstanceId,
                HasCompletedTutorial
            };

            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            string tmpPath = _settingsFilePath + ".tmp";
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, _settingsFilePath, overwrite: true);
            SaveInstalledVersions();
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "MainViewModel:SaveSettings");
        }
    }

    private static string FormatMonochromeNews(string raw)
    {
        return raw
            .Replace("✨", "✦").Replace("🚀", "▲").Replace("🎉", "✦")
            .Replace("🔐", "▪").Replace("🧍‍♂️", "▪").Replace("🧍", "▪")
            .Replace("⚙️", "▪").Replace("⚙", "▪").Replace("🌍", "◈")
            .Replace("🎮", "▸").Replace("📦", "▪").Replace("💬", "▸")
            .Replace("🌐", "◈").Replace("❤️", "♦").Replace("❤", "♦")
            .Replace("\uFE0F", "");
    }

    private string ResolveOsLauncherUrl(JsonElement root)
    {
        if (root.TryGetProperty("downloads", out var downloads) &&
            downloads.TryGetProperty("launcher", out var launcherDownloads))
        {
            if (launcherDownloads.ValueKind == JsonValueKind.String)
                return launcherDownloads.GetString()?.Trim() ?? string.Empty;

            if (launcherDownloads.ValueKind == JsonValueKind.Object)
            {
                string osKey = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
                    : RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                        ? (RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx_arm64" : "osx_x64")
                        : "linux_x64";

                if (launcherDownloads.TryGetProperty(osKey, out var urlProp) &&
                    urlProp.ValueKind == JsonValueKind.String)
                    return urlProp.GetString()?.Trim() ?? string.Empty;
            }
        }

        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? $"{BaseReleaseUrl}/CapeLandLauncher.exe"
            : string.Empty;
    }

    private static string? ReadStringProperty(JsonElement obj, string propName)
    {
        if (obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString()?.Trim();
        return null;
    }

    private static string[] ReadUrlArray(JsonElement root, string key, string[] fallback)
    {
        if (root.TryGetProperty("downloads", out var downloads) &&
            downloads.TryGetProperty(key, out var entry))
        {
            if (entry.ValueKind == JsonValueKind.String)
            {
                string? s = entry.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s)) return new[] { s };
            }
            else if (entry.ValueKind == JsonValueKind.Array)
            {
                var list = new List<string>();
                foreach (var item in entry.EnumerateArray())
                {
                    string? s = item.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
                }
                if (list.Count > 0) return list.ToArray();
            }
        }
        return fallback;
    }

    private static Version ParseNormalizedVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new Version(0, 0, 0, 0);
        string cleaned = raw.Trim().TrimStart('v', 'V');
        int plusIdx = cleaned.IndexOf('+');
        if (plusIdx > 0) cleaned = cleaned[..plusIdx];
        int dashIdx = cleaned.IndexOf('-');
        if (dashIdx > 0) cleaned = cleaned[..dashIdx];

        if (Version.TryParse(cleaned, out var parsed))
            return new Version(Math.Max(0, parsed.Major), Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision));

        return new Version(0, 0, 0, 0);
    }

    private static bool IsRemoteNewer(string current, string remote) =>
        ParseNormalizedVersion(remote) > ParseNormalizedVersion(current);

    private static void SafeDeleteDirectory(string targetDir)
    {
        if (!Directory.Exists(targetDir)) return;
        // Use EnumerateFiles to avoid loading all paths into memory at once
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
            try { Directory.Delete(targetDir, true); return; }
            catch (IOException) { Thread.Sleep(200); }
        }
    }

    private static void FlattenArchivesSafely(string targetDir, string searchPattern)
    {
        if (!Directory.Exists(targetDir)) return;
        foreach (string subDir in Directory.GetDirectories(targetDir))
        {
            // Use EnumerateFiles with limit
            int fileCount = 0;
            const int MaxFiles = 5000;
            foreach (string file in Directory.EnumerateFiles(subDir, searchPattern, SearchOption.AllDirectories))
            {
                if (fileCount++ >= MaxFiles) break;
                try { File.Move(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true); }
                catch (Exception ex) { Log.Catch(ex, "FlattenArchivesSafely:MoveFile"); }
            }
            try { if (!Directory.EnumerateFileSystemEntries(subDir).Any()) Directory.Delete(subDir, false); }
            catch (Exception ex) { Log.Catch(ex, "FlattenArchivesSafely:DeleteSubDir"); }
        }
    }

    public new void Dispose()
    {
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();

        // Dispose all Bitmaps to prevent leaks
        NewsBannerBitmap?.Dispose();
        NewsBannerBitmap = null;

        foreach (var head in OnlinePlayerHeads)
            head.Dispose();
        OnlinePlayerHeads.Clear();

        base.Dispose();
    }
}