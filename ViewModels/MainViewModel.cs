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

    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private bool _isInitializing = true;
    private bool _isManifestLoaded;
    private Task? _manifestLoadTask;
    private string? _cachedNewsMarkdown;
    private double _baseUiScale = 1.0;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly object _settingsIoLock = new();
    private CancellationTokenSource? _saveSettingsDebounceCts;
    private bool _hasPendingSettingsSave;
    private string[] _lastOnlineHeadsNames = Array.Empty<string>();
    private int _statusPollCounter;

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
    public IModpackService ModpackService { get; }
    public string GamePath { get; }
    public IAuthService AuthService { get; }
    public IInstanceService InstanceService { get; }
    public IVersionManifestService VersionManifestService { get; }
    public IModrinthService ModrinthService { get; }
    public IMinecraftLauncherService LauncherService { get; }
    public IModManagerService ModManagerService { get; }
    private readonly IDiscordRpcService _discordRpc;

    public LauncherAccount? CurrentProfile { get; private set; }
    private CancellationTokenSource? _msaLoginCts;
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
    [ObservableProperty] private AccountType _loginMode = AccountType.CapeLand;
    [ObservableProperty] private string _loginInput = string.Empty;
    [ObservableProperty] private string _passwordInput = string.Empty;
    [ObservableProperty] private string _offlineNickInput = string.Empty;
    [ObservableProperty] private MicrosoftDeviceCodeInfo? _pendingMsaCode;
    [ObservableProperty] private bool _isMsaPolling;
    [ObservableProperty] private string _authError = string.Empty;

    public bool IsCapeLandLoginMode => LoginMode == AccountType.CapeLand;
    public bool IsMicrosoftLoginMode => LoginMode == AccountType.Microsoft;
    public bool IsOfflineLoginMode => LoginMode == AccountType.Offline;
    public bool IsElyByLoginMode => LoginMode == AccountType.ElyBy;
    public bool IsCapeLandAccount => CurrentProfile?.Type == AccountType.CapeLand;
    public bool IsMicrosoftAccount => CurrentProfile?.Type == AccountType.Microsoft;
    public bool IsOfflineAccount => CurrentProfile?.Type == AccountType.Offline;
    public bool IsElyByAccount => CurrentProfile?.Type == AccountType.ElyBy;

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
    [ObservableProperty] private bool _isStatusError;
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

    partial void OnLoginModeChanged(AccountType value)
    {
        OnPropertyChanged(nameof(IsCapeLandLoginMode));
        OnPropertyChanged(nameof(IsMicrosoftLoginMode));
        OnPropertyChanged(nameof(IsOfflineLoginMode));
        OnPropertyChanged(nameof(IsElyByLoginMode));
        AuthError = string.Empty;
    }
    [RelayCommand]
    private void SetLoginModeElyBy() => LoginMode = AccountType.ElyBy;

    [RelayCommand]
    private async Task LoginElyByAsync()
    {
        AuthError = string.Empty;
        IsLoggingIn = true;
        try
        {
            LauncherAccount account = await AuthService.LoginElyByAsync(_shutdownCts.Token);
            ApplyAuthenticatedProfile(account, loadCachedImmediately: false);
            await RefreshTexturesInBackgroundAsync(account);
        }
        catch (OperationCanceledException)
        {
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
    public MainViewModel(
        IGamePathService gamePathService,
        IAuthService authService,
        IInstanceService instanceService,
        IVersionManifestService versionManifestService,
        IModrinthService modrinthService,
        IModpackService modpackService,
        IMinecraftLauncherService launcherService,
        IModManagerService modManagerService,
        IDiscordRpcService discordRpcService,
        IServiceProvider serviceProvider)
    {
        ModpackService = modpackService;
        _discordRpc = discordRpcService;
        _serviceProvider = serviceProvider;
        _httpClient = HttpClientPool.Shared;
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
            SupportedMcPrefix: "26.1.2"));

        InitSystemRamBounds();
        LoadSettings();

        InstanceConfig official = InstanceService.EnsureDefaultOfficialInstance(_officialMcVersion, _officialFabricLoaderVersion);
        var allInstances = InstanceService.LoadAllInstances(includeHidden: true);
        ActiveInstance = allInstances.FirstOrDefault(i => string.Equals(i.Id, _selectedInstanceId, StringComparison.OrdinalIgnoreCase))
                         ?? allInstances.FirstOrDefault(i => !i.IsHidden)
                         ?? official;

        _isInitializing = false;
    }

    public async Task InitializeAsync()
    {
        CurrentPageViewModel = HomePage;
        _discordRpc.Start();
        UpdateMenuDiscordPresence();
        HomePage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(HomeViewModel.IsTutorialOpen))
                OnPropertyChanged(nameof(IsHomeSkinActive));
        };

        _manifestLoadTask = CheckForUpdatesAndNewsAsync(_shutdownCts.Token);
        _ = RestoreSessionAndStatusAsync(_shutdownCts.Token);

        if (_manifestLoadTask != null)
        {
            try
            {
                await _manifestLoadTask;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "InitializeAsync:CheckForUpdatesAndNewsAsync");
            }
        }
    }

    public void SetBaseUiScale(double baseScale)
    {
        _baseUiScale = Math.Clamp(baseScale, 0.78, 1.55);
        RecalculateEffectiveUiScale();
    }

    private void RecalculateEffectiveUiScale()
    {
        EffectiveUiScale = Math.Clamp(_baseUiScale * UserZoomScale, 0.65, 1.85);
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

    private void UpdateMenuDiscordPresence()
    {
        string subtitle = CurrentTab switch
        {
            NavigationTab.Profiles => "Просматривает профили",
            NavigationTab.Wardrobe => "В 3D-гардеробе",
            _ => ActiveInstance != null ? $"Выбрана: {ActiveInstance.Name}" : "Выбирает сборку"
        };
        _discordRpc.SetMenu(subtitle);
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
        UpdateMenuDiscordPresence();
    }

    partial void OnActiveModalViewModelChanged(ViewModelBase? oldValue, ViewModelBase? newValue)
    {
        if (oldValue != null && !ReferenceEquals(oldValue, newValue))
        {
            oldValue.Dispose();
        }

        OnPropertyChanged(nameof(IsModalOpen));
        OnPropertyChanged(nameof(IsHomeSkinActive));
        OnPropertyChanged(nameof(IsWardrobeSkinActive));
    }

    partial void OnIsAuthenticatedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsHomeSkinActive));
        OnPropertyChanged(nameof(IsWardrobeSkinActive));
    }

    partial void OnAllocatedRamMbChanged(int value) { if (!_isInitializing) ScheduleSaveSettings(); }
    partial void OnCloseAfterLaunchChanged(bool value) { if (!_isInitializing) SaveSettings(); }
    partial void OnUserZoomScaleChanged(double value)
    {
        RecalculateEffectiveUiScale();
        if (!_isInitializing) ScheduleSaveSettings();
    }

    private void ScheduleSaveSettings()
    {
        _hasPendingSettingsSave = true;
        _saveSettingsDebounceCts?.Cancel();
        _saveSettingsDebounceCts?.Dispose();
        _saveSettingsDebounceCts = new CancellationTokenSource();
        CancellationToken ct = _saveSettingsDebounceCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, ct);
                if (!ct.IsCancellationRequested)
                    SaveSettings();
            }
            catch (OperationCanceledException)
            {
            }
        }, ct);
    }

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
        _homePage?.RefreshActiveInstanceInfo();
        _profilesPage?.UpdateActiveHighlights();
    }

    public void RefreshProfiles() => _profilesPage?.ReloadProfiles();
    public void RefreshActiveInstanceUi()
    {
        if (ActiveInstance != null)
        {
            var fresh = InstanceService.LoadAllInstances(includeHidden: true)
                .FirstOrDefault(i => string.Equals(i.Id, ActiveInstance.Id, StringComparison.OrdinalIgnoreCase));
            if (fresh != null)
                ActiveInstance = fresh;
        }
        _homePage?.RefreshActiveInstanceInfo();
    }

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
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "LoadNewsBannerAsync");
        }
    }

    private async Task RestoreSessionAndStatusAsync(CancellationToken cancellationToken)
    {
        _ = PollServerStatusLoopAsync(cancellationToken);

        try
        {
            LauncherAccount? account = await AuthService.RefreshActiveAccountAsync(cancellationToken);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (account != null)
                {
                    ApplyAuthenticatedProfile(account, loadCachedImmediately: true);
                }
                IsAuthChecking = false;
            });

            if (account != null)
            {
                await RefreshTexturesInBackgroundAsync(account);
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

            string[] topNames = names.Take(16).ToArray();
            bool shouldRefreshHeads = _statusPollCounter++ % 12 == 0 ||
                                      !topNames.SequenceEqual(_lastOnlineHeadsNames, StringComparer.OrdinalIgnoreCase);

            List<Bitmap>? validHeads = null;
            if (shouldRefreshHeads)
            {
                using var gate = new SemaphoreSlim(6);
                var headTasks = topNames.Select(async name =>
                {
                    await gate.WaitAsync(cts.Token);
                    try { return await AuthService.FetchPlayerHeadBitmapAsync(name); }
                    finally { gate.Release(); }
                });

                Bitmap?[] fetchedHeads = await Task.WhenAll(headTasks);
                validHeads = fetchedHeads.Where(b => b != null).Cast<Bitmap>().ToList();
                _lastOnlineHeadsNames = topNames;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsServerOnline = online;
                OnlineCountText = $"{players}/{max}";
                ServerStateText = online ? "Сервер онлайн" : "Технический перерыв";

                if (validHeads != null)
                {
                    var oldHeads = OnlinePlayerHeads.ToList();
                    OnlinePlayerHeads.Clear();
                    foreach (var head in validHeads) OnlinePlayerHeads.Add(head);
                    HasOnlineHeads = OnlinePlayerHeads.Count > 0;

                    foreach (var old in oldHeads) old.Dispose();
                }
            });
        }
        catch (OperationCanceledException)
        {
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

    private void ApplyAuthenticatedProfile(LauncherAccount account, bool loadCachedImmediately)
    {
        CurrentProfile = account;
        PlayerUsername = account.Username;
        PlayerRank = account.Rank;

        if (loadCachedImmediately)
        {
            PlayerSkinBytes = AuthService.LoadCachedSkinBytes(account.Id);
            PlayerCapeBytes = AuthService.LoadCachedCapeBytes(account.Id);
        }
        else
        {
            PlayerSkinBytes = CapeLandLauncher.Services.AuthService.LoadDefaultSteveSkinBytes();
            PlayerCapeBytes = null;
        }

        OnPropertyChanged(nameof(CurrentProfile));
        OnPropertyChanged(nameof(IsCapeLandAccount));
        OnPropertyChanged(nameof(IsMicrosoftAccount));
        OnPropertyChanged(nameof(IsOfflineAccount));

        _wardrobePage?.SyncFromMainTextures();
        IsAuthenticated = true;
        AuthError = string.Empty;
        PasswordInput = string.Empty;
        IsPasswordVisible = false;
    }

    public void ActivateStoredAccount(LauncherAccount account)
    {
        AuthService.SetActiveAccount(account.Id);
        ApplyAuthenticatedProfile(account, loadCachedImmediately: true);
        _ = RefreshTexturesInBackgroundAsync(account);
    }

    public void RemoveAccount(string accountId)
    {
        AuthService.RemoveAccount(accountId);
        LauncherAccount? next = AuthService.GetActiveAccount();
        if (next != null)
        {
            ApplyAuthenticatedProfile(next, loadCachedImmediately: true);
            _ = RefreshTexturesInBackgroundAsync(next);
        }
        else
        {
            ClearAuthenticatedState();
        }
    }

    private async Task RefreshTexturesInBackgroundAsync(LauncherAccount account)
    {
        var (skin, cape) = await AuthService.RefreshAndCacheTexturesAsync(account, _shutdownCts.Token);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (CurrentProfile == null || !string.Equals(CurrentProfile.Id, account.Id, StringComparison.OrdinalIgnoreCase)) return;
            PlayerSkinBytes = skin;
            PlayerCapeBytes = cape;
            _wardrobePage?.SyncFromMainTextures();
        });
    }

    public void UpdateProfileSkin(string newSkinUrl, byte[] skinBytes)
    {
        if (CurrentProfile == null) return;
        string normalizedUrl = string.IsNullOrWhiteSpace(newSkinUrl)
            ? string.Empty
            : CapeLandLauncher.Services.AuthService.BuildAbsoluteUrl(newSkinUrl, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        AuthService.SaveCachedSkinBytes(CurrentProfile.Id, skinBytes);
        PlayerSkinBytes = skinBytes;

        CurrentProfile = CurrentProfile with { SkinUrl = normalizedUrl };
        AuthService.UpdateStoredAccount(CurrentProfile);

        _wardrobePage?.SyncFromMainTextures();
    }

    public void UpdateProfileCape(string newCapeUrl, byte[] capeBytes)
    {
        if (CurrentProfile == null) return;
        string normalizedUrl = CapeLandLauncher.Services.AuthService.BuildAbsoluteUrl(
            newCapeUrl,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());

        AuthService.SaveCachedCapeBytes(CurrentProfile.Id, capeBytes);
        PlayerCapeBytes = capeBytes;

        CurrentProfile = CurrentProfile with { CapeUrl = normalizedUrl };
        AuthService.UpdateStoredAccount(CurrentProfile);

        _wardrobePage?.SyncFromMainTextures();
    }

    public void UpdateStoredProfile(LauncherAccount account)
    {
        CurrentProfile = account;
        AuthService.UpdateStoredAccount(account);
    }

    [RelayCommand]
    private void SetLoginModeCapeLand() => LoginMode = AccountType.CapeLand;

    [RelayCommand]
    private void SetLoginModeMicrosoft() => LoginMode = AccountType.Microsoft;

    [RelayCommand]
    private void SetLoginModeOffline() => LoginMode = AccountType.Offline;

    [RelayCommand]
    private async Task LoginAsync()
    {
        if (IsLoggingIn) return;
        AuthError = string.Empty;
        IsLoggingIn = true;

        try
        {
            LauncherAccount account = await AuthService.LoginCapeLandAsync(LoginInput, PasswordInput, _shutdownCts.Token);
            ApplyAuthenticatedProfile(account, loadCachedImmediately: false);
            await RefreshTexturesInBackgroundAsync(account);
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

    [RelayCommand]
    private void LoginOffline()
    {
        AuthError = string.Empty;
        try
        {
            LauncherAccount account = AuthService.AddOrSelectOfflineAccount(OfflineNickInput);
            OfflineNickInput = string.Empty;
            ApplyAuthenticatedProfile(account, loadCachedImmediately: true);
            _ = RefreshTexturesInBackgroundAsync(account);
        }
        catch (Exception ex)
        {
            AuthError = ex.Message;
        }
    }

    [RelayCommand]
    private async Task StartMicrosoftLoginAsync()
    {
        if (IsMsaPolling) return;
        AuthError = string.Empty;
        _msaLoginCts?.Cancel();
        _msaLoginCts?.Dispose();
        _msaLoginCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
        CancellationToken ct = _msaLoginCts.Token;

        IsMsaPolling = true;
        try
        {
            MicrosoftDeviceCodeInfo codeInfo = await AuthService.StartMicrosoftDeviceCodeAsync(ct);
            PendingMsaCode = codeInfo;
            OpenUrl(codeInfo.VerificationUri);

            LauncherAccount account = await AuthService.PollMicrosoftDeviceCodeAsync(codeInfo, ct);
            PendingMsaCode = null;
            ApplyAuthenticatedProfile(account, loadCachedImmediately: false);
            await RefreshTexturesInBackgroundAsync(account);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AuthError = ex.Message;
        }
        finally
        {
            PendingMsaCode = null;
            IsMsaPolling = false;
        }
    }

    [RelayCommand]
    private void CancelMicrosoftLogin()
    {
        _msaLoginCts?.Cancel();
        PendingMsaCode = null;
        IsMsaPolling = false;
    }

    public void Logout()
    {
        AuthService.LogoutActiveAccount();
        LauncherAccount? next = AuthService.GetActiveAccount();
        if (next != null)
        {
            ApplyAuthenticatedProfile(next, loadCachedImmediately: true);
            _ = RefreshTexturesInBackgroundAsync(next);
            return;
        }

        ClearAuthenticatedState();
    }

    private void ClearAuthenticatedState()
    {
        CurrentProfile = null;
        ActiveModalViewModel = null;
        IsAuthenticated = false;
        PlayerUsername = string.Empty;
        PlayerRank = "Игрок";
        PlayerSkinBytes = null;
        PlayerCapeBytes = null;
        PasswordInput = string.Empty;
        IsPasswordVisible = false;
        AuthError = string.Empty;

        OnPropertyChanged(nameof(CurrentProfile));
        OnPropertyChanged(nameof(IsCapeLandAccount));
        OnPropertyChanged(nameof(IsMicrosoftAccount));
        OnPropertyChanged(nameof(IsOfflineAccount));

        _wardrobePage?.ResetForLogout();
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

            string? msaClientId = ReadStringProperty(root, "msa_client_id");
            if (!string.IsNullOrWhiteSpace(msaClientId) && string.IsNullOrWhiteSpace(AuthService.MicrosoftClientId))
                AuthService.MicrosoftClientId = msaClientId;

            string? elyClientId = ReadStringProperty(root, "ely_client_id");
            if (!string.IsNullOrWhiteSpace(elyClientId) && string.IsNullOrWhiteSpace(AuthService.ElyByClientId))
                AuthService.ElyByClientId = elyClientId;

            string? elyClientSecret = ReadStringProperty(root, "ely_client_secret");
            if (!string.IsNullOrWhiteSpace(elyClientSecret) && string.IsNullOrWhiteSpace(AuthService.ElyByClientSecret))
                AuthService.ElyByClientSecret = elyClientSecret;

            string? discordAppId = ReadStringProperty(root, "discord_app_id");
            if (!string.IsNullOrWhiteSpace(discordAppId) && string.IsNullOrWhiteSpace(_discordRpc.ClientId))
                _discordRpc.ClientId = discordAppId;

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
                    _homePage?.RefreshActiveInstanceInfo();
                }
                _profilesPage?.ReloadProfiles();
            });

            await LoadNewsBannerAsync(rawNewsImage, cancellationToken);
        }
        catch (OperationCanceledException)
        {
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

        if (!IsAuthenticated || CurrentProfile == null || string.IsNullOrWhiteSpace(CurrentProfile.Username))
        {
            IsStatusError = true;
            StatusText = "Ошибка: Сначала выберите или добавьте аккаунт.";
            StatusTextColor = "#F87171";
            return;
        }

        if (instance.IsOfficialServer && CurrentProfile.Type != AccountType.CapeLand)
        {
            IsStatusError = true;
            StatusText = "Для официального сервера CapeLand переключитесь на аккаунт CapeLand.";
            StatusTextColor = "#F87171";
            OpenAccountModal();
            return;
        }

        string cleanNick = CurrentProfile.Username.Trim();
        if (!Regex.IsMatch(cleanNick, "^[a-zA-Z0-9_]{3,16}$"))
        {
            IsStatusError = true;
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
        IsStatusError = false;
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
                versionIdToLaunch = await PrepareOfficialServerInstanceAsync(instance, _shutdownCts.Token);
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
            LauncherAccount launchAccount = await AuthService.EnsureValidAccountForLaunchAsync(CurrentProfile, _shutdownCts.Token);
            if (!ReferenceEquals(launchAccount, CurrentProfile))
                UpdateStoredProfile(launchAccount);

            if (launchAccount.Type == AccountType.CapeLand || instance.RequireCapeGuard)
            {
                await InstanceService.SyncManagedModsAsync(instance, _managedMods, ModrinthService, syncProgress, _shutdownCts.Token);
            }

            await EnsureJavaRuntimeAsync(requiredJava, _shutdownCts.Token);

            SaveSettings();
            StatusText = $"Запуск {instance.Name}...";
            ProgressValue = 92;
            string instanceDir = InstanceService.GetInstanceDirectory(instance.Id);
            if (launchAccount.Type == AccountType.ElyBy)
            {
                try
                {
                    string cslDir = Path.Combine(instanceDir, "CustomSkinLoader");
                    Directory.CreateDirectory(cslDir);
                    string cslCfg = Path.Combine(cslDir, "CustomSkinLoader.json");
                    string elyCslJson = "{\n" +
                        "  \"enable\": true,\n" +
                        "  \"loadlist\": [\n" +
                        "    {\n" +
                        "      \"name\": \"Ely.by\",\n" +
                        "      \"type\": \"Ely.by\"\n" +
                        "    }\n" +
                        "  ]\n" +
                        "}\n";
                    File.WriteAllText(cslCfg, elyCslJson, new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    Log.Catch(ex, "PlayInstanceAsync:WriteElyBySkin");
                }
            }
            if (launchAccount.Type == AccountType.Offline && PlayerSkinBytes != null && PlayerSkinBytes.Length > 0)
            {
                try
                {
                    string cslDir = Path.Combine(instanceDir, "CustomSkinLoader");
                    Directory.CreateDirectory(cslDir);
                    string localSkinPng = Path.Combine(cslDir, $"{cleanNick}.png");
                    File.WriteAllBytes(localSkinPng, PlayerSkinBytes);

                    string cslCfg = Path.Combine(cslDir, "CustomSkinLoader.json");
                    string offlineCslJson = "{\n" +
                        "  \"enable\": true,\n" +
                        "  \"loadlist\": [\n" +
                        "    {\n" +
                        "      \"name\": \"Local\",\n" +
                        "      \"type\": \"Legacy\",\n" +
                        $"      \"skin\": \"CustomSkinLoader/{cleanNick}.png\"\n" +
                        "    }\n" +
                        "  ]\n" +
                        "}\n";
                    File.WriteAllText(cslCfg, offlineCslJson, new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    Log.Catch(ex, "PlayInstanceAsync:WriteOfflineSkin");
                }
            }

            await EnsureJavaRuntimeAsync(requiredJava, _shutdownCts.Token);

            SaveSettings();
            StatusText = $"Запуск {instance.Name}...";
            ProgressValue = 92;

            int ramToUse = instance.CustomRamMb ?? AllocatedRamMb;
            string userType = launchAccount.Type == AccountType.Microsoft ? "msa" : "legacy";

            Process? startedProcess = null;
            var request = new LaunchRequest(
                Username: launchAccount.Username,
                VersionId: versionIdToLaunch,
                VanillaVersionId: vanillaVersionId,
                GameDirectory: instanceDir,
                MainClass: mainClassToUse,
                AutoConnectServer: instance.AutoConnectServer,
                AllocatedRamMb: ramToUse,
                RequiredJavaMajor: requiredJava,
                ExtraJvmArgs: instance.ExtraJvmArgs,
                Uuid: launchAccount.Uuid,
                AccessToken: launchAccount.AccessToken,
                UserType: userType);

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
                string loaderLabel = instance.LoaderType == ModLoaderType.Vanilla
                    ? "Vanilla"
                    : instance.LoaderType.ToString();
                _discordRpc.SetPlaying(instance.Name, $"{instance.MinecraftVersion} • {loaderLabel}", instance.IsOfficialServer);
                _ = TrackGameSessionAsync(instance, startedProcess, _shutdownCts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            IsStatusError = true;
            StatusText = "Превышено время ожидания ответа от сервера. Попробуйте ещё раз.";
            StatusTextColor = "#F87171";
        }
        catch (Exception ex)
        {
            IsStatusError = true;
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

        int? exitCode = null;
        try
        {
            await gameProcess.WaitForExitAsync(cancellationToken);
            exitCode = gameProcess.ExitCode;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "TrackGameSessionAsync:WaitForExitAsync");
            IsStatusError = true;
        }
        finally
        {
            sessionTimer.Stop();
            gameProcess.Dispose();
            InstanceService.RecordPlayTime(instance, sessionTimer.Elapsed);

            string? crashPath = null;
            if (exitCode is not null and not 0 && !isHidden)
            {
                try
                {
                    string instanceDir = InstanceService.GetInstanceDirectory(instance.Id);
                    string gameLog = Path.Combine(instanceDir, "launcher_game.log");
                    string crashLog = Path.Combine(instanceDir, "launcher_crash.log");
                    if (File.Exists(gameLog) && new FileInfo(gameLog).Length > 0)
                    {
                        File.Copy(gameLog, crashLog, overwrite: true);
                        crashPath = crashLog;
                    }
                }
                catch (Exception ex)
                {
                    Log.Catch(ex, "TrackGameSessionAsync:CopyCrashLog");
                }
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (exitCode is not null and not 0 && !isHidden)
                {
                    IsStatusError = true;
                    StatusTextColor = "#F87171";
                    StatusText = !string.IsNullOrEmpty(crashPath)
                        ? $"Игра завершилась с ошибкой (код {exitCode}). Лог: {crashPath}"
                        : $"Игра завершилась с ошибкой (код {exitCode}). Проверьте вкладку «Логи».";
                }

                _profilesPage?.ReloadProfiles();
                _homePage?.RefreshActiveInstanceInfo();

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
        CancellationToken cancellationToken = default,
        bool verifyChecksums = false)
    {
        var versions = await VersionManifestService.GetMinecraftVersionsAsync(releasesOnly: false, forceRefresh: verifyChecksums, cancellationToken: cancellationToken);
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
            cancellationToken,
            verifyChecksums);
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

    private async Task<string> PrepareOfficialServerInstanceAsync(InstanceConfig official, CancellationToken cancellationToken)
    {
        string sharedPath = InstanceService.SharedPath;
        string instanceDir = InstanceService.GetInstanceDirectory(official.Id);
        string modsFolder = Path.Combine(instanceDir, "mods");
        string shadersFolder = Path.Combine(instanceDir, "shaderpacks");
        string resourcePacksFolder = Path.Combine(instanceDir, "resourcepacks");
        string emotesFolder = Path.Combine(instanceDir, "emotes");

        string? officialVersionId = ResolveOfficialFabricVersionId();

        if (!HasOfficialCoreOnDisk() || string.IsNullOrEmpty(officialVersionId) || IsCoreUpdateAvailable)
        {
            if (IsCoreUpdateAvailable)
            {
                StatusText = "Обновление официального ядра...";
                FileSystemUtil.DeleteDirectoryWithRetry(Path.Combine(sharedPath, "versions", _officialMcVersion));
                FileSystemUtil.DeleteDirectoryWithRetry(Path.Combine(sharedPath, "versions", $"{_officialMcVersion}-fabric"));
                FileSystemUtil.DeleteDirectoryWithRetry(Path.Combine(instanceDir, ".fabric"));
            }

            var coreProgress = new Progress<(double Percent, string Status)>(p =>
            {
                ProgressValue = p.Percent * 0.30;
                StatusText = $"Ядро: {p.Status}";
            });

            bool coreExtracted = false;
            try
            {
                await ModManagerService.DownloadAndExtractPackAsync(_coreUrls, sharedPath, coreProgress, cancellationToken);
                UnwrapNestedCoreFolders(sharedPath);
                officialVersionId = ResolveOfficialFabricVersionId();
                coreExtracted = HasOfficialCoreOnDisk() && !string.IsNullOrEmpty(officialVersionId);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "PrepareOfficialServerInstanceAsync:CorePackFallback");
            }

            if (!coreExtracted)
            {
                officialVersionId = await InstallOfficialCoreViaManifestAsync(coreProgress, cancellationToken);
            }

            if (!HasOfficialCoreOnDisk() || string.IsNullOrEmpty(officialVersionId))
                throw new Exception($"Ядро {_officialMcVersion} не удалось установить.");

            CurrentCoreVersion = LatestCoreVersion;
            IsCoreUpdateAvailable = false;
            SaveInstalledVersions();
        }

        string requiredListPath = Path.Combine(instanceDir, "required_mods_list.txt");
        bool hasRequiredMods = AreManifestFilesPresent(requiredListPath, modsFolder);

        if (!hasRequiredMods || IsModpackUpdateAvailable)
        {
            var reqProgress = new Progress<(double Percent, string Status)>(p =>
            {
                ProgressValue = 30 + (p.Percent * 0.18);
                StatusText = $"Обязательные моды: {p.Status}";
            });

            await InstallModArchiveWithManifestAsync(
                _modpackUrls, modsFolder, requiredListPath,
                Path.Combine(instanceDir, "_temp_required"), wipeAllModsIfNoManifest: IsModpackUpdateAvailable, reqProgress, cancellationToken);

            CurrentModpackVersion = LatestModpackVersion;
            IsModpackUpdateAvailable = false;
            SaveInstalledVersions();
        }

        string visualListPath = Path.Combine(instanceDir, "visual_mods_list.txt");
        if (official.IncludeVisualMods)
        {
            if (!AreManifestFilesPresent(visualListPath, modsFolder) || IsVisualUpdateAvailable)
            {
                var progress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 48 + (p.Percent * 0.14);
                    StatusText = $"Визуальные моды: {p.Status}";
                });

                await InstallModArchiveWithManifestAsync(
                    _visualUrls, modsFolder, visualListPath, Path.Combine(instanceDir, "_temp_visual"),
                    wipeAllModsIfNoManifest: false, progress, cancellationToken);

                CurrentVisualVersion = LatestVisualVersion;
                IsVisualUpdateAvailable = false;
                SaveInstalledVersions();
            }
        }
        else if (File.Exists(visualListPath))
        {
            RemoveManifestFiles(visualListPath, modsFolder);
            CurrentVisualVersion = "0.0.0";
            IsVisualUpdateAvailable = false;
            SaveInstalledVersions();
        }

        bool hasEmotes = Directory.Exists(emotesFolder) && Directory.EnumerateFiles(emotesFolder, "*", SearchOption.AllDirectories).Any();
        if (official.IncludeEmotes)
        {
            if (!hasEmotes || IsEmotesUpdateAvailable)
            {
                var progress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 62 + (p.Percent * 0.10);
                    StatusText = $"Эмоции: {p.Status}";
                });

                if (IsEmotesUpdateAvailable) FileSystemUtil.DeleteDirectoryWithRetry(emotesFolder);
                await ModManagerService.DownloadAndExtractPackAsync(_emotesUrls, emotesFolder, progress, cancellationToken);

                CurrentEmotesVersion = LatestEmotesVersion;
                IsEmotesUpdateAvailable = false;
                SaveInstalledVersions();
            }
        }
        else if (CurrentEmotesVersion != "0.0.0")
        {
            FileSystemUtil.DeleteDirectoryWithRetry(emotesFolder);
            CurrentEmotesVersion = "0.0.0";
            IsEmotesUpdateAvailable = false;
            SaveInstalledVersions();
        }

        bool hasShaders = Directory.Exists(shadersFolder) && Directory.EnumerateFiles(shadersFolder, "*", SearchOption.AllDirectories).Any();
        if (official.IncludeShaders)
        {
            if (!hasShaders || IsShadersUpdateAvailable)
            {
                var progress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 72 + (p.Percent * 0.09);
                    StatusText = $"Шейдеры: {p.Status}";
                });

                if (IsShadersUpdateAvailable) FileSystemUtil.DeleteDirectoryWithRetry(shadersFolder);
                await ModManagerService.DownloadAndExtractPackAsync(_shadersUrls, shadersFolder, progress, cancellationToken);
                FlattenArchivesSafely(shadersFolder, "*.zip");

                CurrentShadersVersion = LatestShadersVersion;
                IsShadersUpdateAvailable = false;
                SaveInstalledVersions();
            }
        }
        else if (CurrentShadersVersion != "0.0.0")
        {
            FileSystemUtil.DeleteDirectoryWithRetry(shadersFolder);
            CurrentShadersVersion = "0.0.0";
            IsShadersUpdateAvailable = false;
            SaveInstalledVersions();
        }

        bool hasResources = Directory.Exists(resourcePacksFolder) && Directory.EnumerateFiles(resourcePacksFolder, "*", SearchOption.AllDirectories).Any();
        if (official.IncludeResourcePacks)
        {
            if (!hasResources || IsResourcesUpdateAvailable)
            {
                var progress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 81 + (p.Percent * 0.08);
                    StatusText = $"Текстуры: {p.Status}";
                });

                if (IsResourcesUpdateAvailable) FileSystemUtil.DeleteDirectoryWithRetry(resourcePacksFolder);
                await ModManagerService.DownloadAndExtractPackAsync(_resourcesUrls, resourcePacksFolder, progress, cancellationToken);
                FlattenArchivesSafely(resourcePacksFolder, "*.zip");
                EnableAllResourcePacks(instanceDir);

                CurrentResourcesVersion = LatestResourcesVersion;
                IsResourcesUpdateAvailable = false;
                SaveInstalledVersions();
            }
        }
        else if (CurrentResourcesVersion != "0.0.0")
        {
            FileSystemUtil.DeleteDirectoryWithRetry(resourcePacksFolder);
            ResetResourcePacksInOptions(instanceDir);
            CurrentResourcesVersion = "0.0.0";
            IsResourcesUpdateAvailable = false;
            SaveInstalledVersions();
        }

        return officialVersionId;
    }

    private string? ResolveOfficialFabricVersionId()
    {
        string versionsDir = Path.Combine(InstanceService.SharedPath, "versions");
        string legacyId = $"{_officialMcVersion}-fabric";
        if (File.Exists(Path.Combine(versionsDir, legacyId, $"{legacyId}.json")))
            return legacyId;

        if (Directory.Exists(versionsDir))
        {
            foreach (string dir in Directory.GetDirectories(versionsDir))
            {
                string id = Path.GetFileName(dir);
                if (id.StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase) &&
                    id.EndsWith($"-{_officialMcVersion}", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(Path.Combine(dir, $"{id}.json")))
                {
                    return id;
                }
            }
        }

        return null;
    }

    private async Task<string> InstallOfficialCoreViaManifestAsync(
        IProgress<(double Percent, string Status)> progress,
        CancellationToken cancellationToken)
    {
        var versions = await VersionManifestService.GetMinecraftVersionsAsync(releasesOnly: false, cancellationToken: cancellationToken);
        McVersionEntry? targetEntry = versions.FirstOrDefault(v =>
            string.Equals(v.Id, _officialMcVersion, StringComparison.OrdinalIgnoreCase));

        if (targetEntry == null)
            throw new Exception($"Версия Minecraft {_officialMcVersion} не найдена в манифесте.");

        string? fabricVersion = _officialFabricLoaderVersion;
        if (string.IsNullOrWhiteSpace(fabricVersion))
        {
            var loaders = await VersionManifestService.GetLoaderVersionsAsync(ModLoaderType.Fabric, _officialMcVersion, cancellationToken);
            fabricVersion = loaders.FirstOrDefault(l => l.IsRecommended)?.Version ?? loaders.FirstOrDefault()?.Version;
        }

        if (string.IsNullOrWhiteSpace(fabricVersion))
            throw new Exception($"Не найдена версия Fabric для Minecraft {_officialMcVersion}.");

        InstalledVersionInfo installed = await VersionManifestService.InstallVersionAsync(
            targetEntry,
            ModLoaderType.Fabric,
            fabricVersion,
            EnsureJavaAndGetExeAsync,
            progress,
            cancellationToken);

        return installed.VersionId;
    }

    private static bool AreManifestFilesPresent(string manifestPath, string targetFolder)
    {
        if (!File.Exists(manifestPath) || !Directory.Exists(targetFolder)) return false;

        var entries = File.ReadAllLines(manifestPath)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Where(l =>
                !l.StartsWith("capeland-skins-", StringComparison.OrdinalIgnoreCase) &&
                !l.StartsWith("capeguard", StringComparison.OrdinalIgnoreCase) &&
                !l.StartsWith("CustomSkinLoader", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (entries.Count == 0) return false;

        foreach (string name in entries)
        {
            string fullPath = Path.Combine(targetFolder, name);
            if (!File.Exists(fullPath) && !File.Exists(fullPath + ".disabled"))
            {
                Log.Warn($"[OfficialMods] Missing manifest file '{name}' in '{targetFolder}'");
                return false;
            }
        }

        return true;
    }

    private static void RemoveManifestFiles(string manifestPath, string targetFolder)
    {
        if (!File.Exists(manifestPath)) return;
        foreach (string line in File.ReadAllLines(manifestPath))
        {
            string name = line.Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            string path = Path.Combine(targetFolder, name);
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "RemoveManifestFiles");
            }
        }
        try
        {
            File.Delete(manifestPath);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "RemoveManifestFiles:DeleteManifest");
        }
    }

    private static void ResetResourcePacksInOptions(string instanceDir)
    {
        string optionsPath = Path.Combine(instanceDir, "options.txt");
        if (!File.Exists(optionsPath)) return;
        try
        {
            var lines = File.ReadAllLines(optionsPath).ToList();
            for (int i = 0; i < lines.Count; i++)
            {
                if (lines[i].StartsWith("resourcePacks:", StringComparison.Ordinal))
                {
                    lines[i] = "resourcePacks:[\"vanilla\"]";
                    File.WriteAllLines(optionsPath, lines, new UTF8Encoding(false));
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ResetResourcePacksInOptions");
        }
    }

    private async Task EnsureJavaRuntimeAsync(int requiredMajor, CancellationToken cancellationToken)
    {
        if (LauncherService.HasRequiredJava(requiredMajor)) return;

        string runtimeDir = Path.Combine(InstanceService.SharedPath, "runtime", $"jre-{requiredMajor}");
        FileSystemUtil.DeleteDirectoryWithRetry(runtimeDir);
        string os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "mac"
            : "linux";
        string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x64";

        var javaProgress = new Progress<(double Percent, string Status)>(p =>
        {
            ProgressValue = 88 + (p.Percent * 0.04);
            StatusText = $"Загрузка Java {requiredMajor} (один раз): {p.Status}";
        });

        bool preferZulu = requiredMajor == 8 &&
                          RuntimeInformation.IsOSPlatform(OSPlatform.OSX) &&
                          RuntimeInformation.OSArchitecture == Architecture.Arm64;

        if (!preferZulu)
        {
            try
            {
                string adoptiumUrl = $"https://api.adoptium.net/v3/binary/latest/{requiredMajor}/ga/{os}/{arch}/jre/hotspot/normal/eclipse";
                await ModManagerService.DownloadAndExtractPackAsync(adoptiumUrl, runtimeDir, javaProgress, cancellationToken);
                ModManagerService.EnsureRuntimeUnixPermissions(runtimeDir);
                File.WriteAllText(Path.Combine(runtimeDir, ".jre_ready"), "ok", new UTF8Encoding(false));
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "EnsureJavaRuntimeAsync:Adoptium");
            }
        }

        var fallbackUrls = new List<string>();
        string? zuluUrl = await ResolveZuluJavaUrlAsync(requiredMajor, cancellationToken);
        if (!string.IsNullOrWhiteSpace(zuluUrl))
            fallbackUrls.Add(zuluUrl);

        string? libericaUrl = await ResolveLibericaJavaUrlAsync(requiredMajor, cancellationToken);
        if (!string.IsNullOrWhiteSpace(libericaUrl))
            fallbackUrls.Add(libericaUrl);

        if (fallbackUrls.Count == 0)
            throw new Exception($"Не удалось скачать Java {requiredMajor} ни с одного зеркала.");

        await ModManagerService.DownloadAndExtractPackAsync(fallbackUrls.ToArray(), runtimeDir, javaProgress, cancellationToken);
        ModManagerService.EnsureRuntimeUnixPermissions(runtimeDir);
        File.WriteAllText(Path.Combine(runtimeDir, ".jre_ready"), "ok", new UTF8Encoding(false));
    }

    private async Task<string?> ResolveZuluJavaUrlAsync(int javaMajor, CancellationToken cancellationToken)
    {
        try
        {
            string os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
                : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macos"
                : "linux";
            string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm" : "x64";
            string archiveType = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "zip" : "tar.gz";

            string apiUrl =
                $"https://api.azul.com/metadata/v1/zulu/packages/?java_version={javaMajor}&os={os}&arch={arch}&archive_type={archiveType}&java_package_type=jre&javafx_bundled=false&release_status=ga&availability_types=CA&latest=true&page_size=1";
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            string json = await _httpClient.GetStringAsync(apiUrl, cts.Token);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var first = doc.RootElement[0];
                if (first.TryGetProperty("download_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String)
                    return urlProp.GetString();
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ResolveZuluJavaUrlAsync");
        }
        return null;
    }

    private async Task<string?> ResolveLibericaJavaUrlAsync(int javaMajor, CancellationToken cancellationToken)
    {
        try
        {
            string os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
                : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macos"
                : "linux";
            string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm" : "x86";
            string pkgType = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "zip" : "tar.gz";

            string apiUrl =
                $"https://api.bell-sw.com/v1/liberica/releases?version-feature={javaMajor}&bitness=64&os={os}&arch={arch}&package-type={pkgType}&bundle-type=jre&version-modifier=latest";
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));
            string json = await _httpClient.GetStringAsync(apiUrl, cts.Token);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var first = doc.RootElement[0];
                if (first.TryGetProperty("downloadUrl", out var urlProp) && urlProp.ValueKind == JsonValueKind.String)
                    return urlProp.GetString();
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ResolveLibericaJavaUrlAsync");
        }
        return null;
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
                               Directory.EnumerateFiles(librariesFolder, "fabric-loader-*.jar", SearchOption.AllDirectories).Any();

        bool hasAssets = Directory.Exists(assetsFolder) && Directory.EnumerateDirectories(assetsFolder).Any();

        return hasOfficialClient && hasFabricLoader && hasAssets;
    }

    private async Task InstallModArchiveWithManifestAsync(
        string[] urls, string modsFolder, string manifestFilePath,
        string tempDir, bool wipeAllModsIfNoManifest,
        IProgress<(double Percent, string Status)> progress,
        CancellationToken cancellationToken)
    {
        FileSystemUtil.DeleteDirectoryWithRetry(tempDir);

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
                FileSystemUtil.DeleteDirectoryWithRetry(modsFolder);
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
            FileSystemUtil.DeleteDirectoryWithRetry(tempDir);
        }
    }

    private static void UnwrapNestedCoreFolders(string targetRoot)
    {
        foreach (string nestedName in new[] { "game_core", "clean_mc" })
        {
            string nestedCore = Path.Combine(targetRoot, nestedName);
            if (!Directory.Exists(nestedCore)) continue;

            MergeDirectory(nestedCore, targetRoot);
            FileSystemUtil.DeleteDirectoryWithRetry(nestedCore);
        }
    }

    private static void MergeDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);

        foreach (string file in Directory.EnumerateFiles(sourceDir))
        {
            string destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Move(file, destFile, overwrite: true);
        }

        foreach (string subDir in Directory.EnumerateDirectories(sourceDir))
        {
            string destSubDir = Path.Combine(destDir, Path.GetFileName(subDir));
            MergeDirectory(subDir, destSubDir);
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
            CurrentLauncherVersion = LatestLauncherVersion;
            SaveInstalledVersions();
            SaveSettings();
            try { File.Delete(newExe); } catch (Exception ex) { Log.Catch(ex, "PerformLauncherUpdateAsync:DeleteOldExe"); }
            return;
        }

        int currentPid = Process.GetCurrentProcess().Id;
        string batScript = Path.Combine(Path.GetTempPath(), $"update_capeland_{currentPid}.bat");
        string batContent =
            "@echo off\r\n" +
            "chcp 65001 > nul\r\n" +
            ":wait_loop\r\n" +
            $"tasklist /fi \"PID eq {currentPid}\" | find \"{currentPid}\" > nul\r\n" +
            "if not errorlevel 1 (\r\n" +
            "    timeout /t 1 /nobreak > nul\r\n" +
            "    goto wait_loop\r\n" +
            ")\r\n" +
            "copy /y \"%CAPELAND_NEW_EXE%\" \"%CAPELAND_CUR_EXE%\" > nul\r\n" +
            "del \"%CAPELAND_NEW_EXE%\" > nul\r\n" +
            "start \"\" \"%CAPELAND_CUR_EXE%\"\r\n" +
            "del \"%~f0\"\r\n";

        File.WriteAllText(batScript, batContent, new UTF8Encoding(false));

        var psi = new ProcessStartInfo
        {
            FileName = batScript,
            CreateNoWindow = true,
            UseShellExecute = false
        };
        psi.Environment["CAPELAND_NEW_EXE"] = newExe;
        psi.Environment["CAPELAND_CUR_EXE"] = currentExe;

        Process.Start(psi);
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
            bool isExplicitVer = asmVer != null && !(asmVer.Major == 1 && asmVer.Minor == 0 && asmVer.Build <= 0);
            CurrentLauncherVersion = isExplicitVer
                ? $"{asmVer!.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}"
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
        lock (_settingsIoLock)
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

                string json = JsonSerializer.Serialize(versions, IndentedJsonOptions);
                string tmpPath = _versionsFilePath + ".tmp";
                File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
                File.Move(tmpPath, _versionsFilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "MainViewModel:SaveInstalledVersions");
            }
        }
    }

    private void SaveSettings()
    {
        lock (_settingsIoLock)
        {
            _hasPendingSettingsSave = false;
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

                string json = JsonSerializer.Serialize(settings, IndentedJsonOptions);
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

    private static void FlattenArchivesSafely(string targetDir, string searchPattern)
    {
        if (!Directory.Exists(targetDir)) return;
        foreach (string subDir in Directory.GetDirectories(targetDir))
        {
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

    protected override void OnDisposing()
    {
        _saveSettingsDebounceCts?.Cancel();
        _saveSettingsDebounceCts?.Dispose();
        _saveSettingsDebounceCts = null;
        if (_hasPendingSettingsSave)
            SaveSettings();

        _msaLoginCts?.Cancel();
        _msaLoginCts?.Dispose();
        _msaLoginCts = null;

        _shutdownCts.Cancel();
        _shutdownCts.Dispose();

        ActiveModalViewModel?.Dispose();
        ActiveModalViewModel = null;

        _homePage?.Dispose();
        _profilesPage?.Dispose();
        _wardrobePage?.Dispose();

        NewsBannerBitmap?.Dispose();
        NewsBannerBitmap = null;

        foreach (var head in OnlinePlayerHeads)
            head.Dispose();
        OnlinePlayerHeads.Clear();
        _discordRpc.Clear();
        base.OnDisposing();
    }
}