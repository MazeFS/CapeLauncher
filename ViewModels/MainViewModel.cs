#nullable enable
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CapeLandLauncher.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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

public partial class MainViewModel : ObservableObject
{
    private readonly ModManagerService _modManagerService = new();
    private readonly AuthService _authService;
    private readonly HttpClient _httpClient;
    private readonly string _gamePath;
    private readonly string _settingsFilePath;
    private readonly string _versionsFilePath;

    private bool _isInitializing = true;
    private bool _isManifestLoaded;
    private Task? _manifestLoadTask;
    private UserProfile? _currentProfile;

    private const string BaseReleaseUrl = "https://gitlab.com/MazeFS/capelauncher/-/raw/main";
    private string _discordInviteUrl = "https://discord.gg/capeland";
    private string _minecraftVersion = "26.1.2-fabric";
    private int _requiredJavaMajor = 25;
    private string _launcherDownloadUrl = $"{BaseReleaseUrl}/CapeLandLauncher.exe";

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

    public bool IsMainSkinActive => IsAuthenticated && !IsProfileOpen && !IsSettingsOpen;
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

    [ObservableProperty] private bool _isProfileOpen;
    [ObservableProperty] private bool _isSettingsOpen;
    [ObservableProperty] private bool _isSavingProfile;
    [ObservableProperty] private string _profileBioInput = string.Empty;
    [ObservableProperty] private string _profileStatusText = string.Empty;
    [ObservableProperty] private string _profileStatusColor = "#A1A1AA";
    [ObservableProperty] private byte[]? _previewSkinBytes;
    [ObservableProperty] private byte[]? _previewCapeBytes;
    private byte[]? _pendingNewSkinBytes;
    private byte[]? _pendingNewCapeBytes;

    public bool IsOverlayOpen => IsProfileOpen || IsSettingsOpen;

    [ObservableProperty] private string _onlineCountText = "0/50";
    [ObservableProperty] private string _serverStateText = "Проверка сервера...";
    [ObservableProperty] private bool _isServerOnline;
    [ObservableProperty] private bool _hasOnlineHeads;
    public ObservableCollection<Bitmap> OnlinePlayerHeads { get; } = new();

    [ObservableProperty] private double _userZoomScale = 1.0;
    [ObservableProperty] private double _effectiveUiScale = 1.0;
    [ObservableProperty] private int _allocatedRamMb = 3072;
    [ObservableProperty] private int _maxSystemRamMb = 8192;
    [ObservableProperty] private bool _closeAfterLaunch = true;

    [ObservableProperty] private string _nickname = string.Empty;
    [ObservableProperty] private bool _includeVisualMods = true;
    [ObservableProperty] private bool _includeShaders = true;
    [ObservableProperty] private bool _includeResourcePacks = true;
    [ObservableProperty] private bool _includeEmotes = true;

    [ObservableProperty] private string _serverNews = "Загрузка новостей...";

    [ObservableProperty] private string _currentCoreVersion = "0.0.0";
    [ObservableProperty] private string _currentModpackVersion = "0.0.0";
    [ObservableProperty] private string _currentVisualVersion = "0.0.0";
    [ObservableProperty] private string _currentEmotesVersion = "0.0.0";
    [ObservableProperty] private string _currentShadersVersion = "0.0.0";
    [ObservableProperty] private string _currentResourcesVersion = "0.0.0";
    [ObservableProperty] private string _currentLauncherVersion = "1.0.0";

    [ObservableProperty] private string _latestCoreVersion = "1.0.0";
    [ObservableProperty] private string _latestModpackVersion = "1.0.0";
    [ObservableProperty] private string _latestVisualVersion = "1.0.0";
    [ObservableProperty] private string _latestEmotesVersion = "1.0.0";
    [ObservableProperty] private string _latestShadersVersion = "1.0.0";
    [ObservableProperty] private string _latestResourcesVersion = "1.0.0";
    [ObservableProperty] private string _latestLauncherVersion = "1.0.0";

    [ObservableProperty] private bool _isCoreUpdateAvailable;
    [ObservableProperty] private bool _isModpackUpdateAvailable;
    [ObservableProperty] private bool _isVisualUpdateAvailable;
    [ObservableProperty] private bool _isEmotesUpdateAvailable;
    [ObservableProperty] private bool _isShadersUpdateAvailable;
    [ObservableProperty] private bool _isResourcesUpdateAvailable;
    [ObservableProperty] private bool _isLauncherUpdateAvailable;

    [ObservableProperty] private bool _isVisualModsDownloaded;
    [ObservableProperty] private bool _isShadersDownloaded;
    [ObservableProperty] private bool _isResourcePacksDownloaded;
    [ObservableProperty] private bool _isEmotesDownloaded;
    [ObservableProperty] private bool _hasMissingComponents = true;

    [ObservableProperty] private Bitmap? _bgImage;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _statusText = "Готов к запуску";
    [ObservableProperty] private string _statusTextColor = "#D4D4D8";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteVisualModsCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteShadersCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteResourcePacksCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteEmotesCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteFullGameCommand))]
    private bool _isBusy;

    [ObservableProperty] private bool _isGameDownloaded;
    [ObservableProperty] private string _playButtonText = "Скачать и Играть";

    private bool CanModifyFiles() => !IsBusy;

    public MainViewModel()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.All
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");

        _gamePath = GamePathService.GetGameFolderPath();
        _settingsFilePath = Path.Combine(_gamePath, "launcher_settings.json");
        _versionsFilePath = Path.Combine(_gamePath, "installed_versions.json");
        _authService = new AuthService(_gamePath);

        InitSystemRamBounds();
        LoadSettings();
        _isInitializing = false;

        LoadBackgroundImage();
        CheckIfGameDownloaded();

        _ = RestoreSessionAndStatusAsync();

        _manifestLoadTask = Task.Run(async () =>
        {
            FlattenArchivesSafely(Path.Combine(_gamePath, "mods"), "*.jar");
            FlattenArchivesSafely(Path.Combine(_gamePath, "shaderpacks"), "*.zip");
            FlattenArchivesSafely(Path.Combine(_gamePath, "resourcepacks"), "*.zip");

            await CheckForUpdatesAndNewsAsync();
        });
    }

    private void InitSystemRamBounds()
    {
        try
        {
            int totalMb = (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024));
            MaxSystemRamMb = Math.Clamp((totalMb - 1024) / 512 * 512, 2048, 16384);
            AllocatedRamMb = totalMb <= 4096 ? 2048 : totalMb <= 8192 ? 3072 : 4096;
        }
        catch
        {
            MaxSystemRamMb = 8192;
            AllocatedRamMb = 3072;
        }
    }

    partial void OnIsAuthenticatedChanged(bool value) => OnPropertyChanged(nameof(IsMainSkinActive));

    partial void OnIsProfileOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsOverlayOpen));
        OnPropertyChanged(nameof(IsMainSkinActive));
    }

    partial void OnIsSettingsOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsOverlayOpen));
        OnPropertyChanged(nameof(IsMainSkinActive));
    }

    partial void OnIncludeVisualModsChanged(bool value) { if (!_isInitializing) { SaveSettings(); CheckIfGameDownloaded(); } }
    partial void OnIncludeShadersChanged(bool value) { if (!_isInitializing) { SaveSettings(); CheckIfGameDownloaded(); } }
    partial void OnIncludeResourcePacksChanged(bool value) { if (!_isInitializing) { SaveSettings(); CheckIfGameDownloaded(); } }
    partial void OnIncludeEmotesChanged(bool value) { if (!_isInitializing) { SaveSettings(); CheckIfGameDownloaded(); } }
    partial void OnAllocatedRamMbChanged(int value) { if (!_isInitializing) SaveSettings(); }
    partial void OnCloseAfterLaunchChanged(bool value) { if (!_isInitializing) SaveSettings(); }
    partial void OnUserZoomScaleChanged(double value) { if (!_isInitializing) SaveSettings(); }

    private async Task RestoreSessionAndStatusAsync()
    {
        _ = PollServerStatusLoopAsync();

        try
        {
            var profile = await _authService.TryRestoreSessionAsync();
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
        catch
        {
            await Dispatcher.UIThread.InvokeAsync(() => IsAuthChecking = false);
        }
    }

    private async Task PollServerStatusLoopAsync()
    {
        await FetchServerStatusAsync();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(25));
        while (await timer.WaitForNextTickAsync())
        {
            await FetchServerStatusAsync();
        }
    }

    private async Task FetchServerStatusAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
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
                try
                {
                    return await _authService.FetchPlayerHeadBitmapAsync(name);
                }
                finally
                {
                    gate.Release();
                }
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
                foreach (var head in validHeads)
                {
                    OnlinePlayerHeads.Add(head);
                }
                HasOnlineHeads = OnlinePlayerHeads.Count > 0;

                foreach (var old in oldHeads)
                {
                    old.Dispose();
                }
            });
        }
        catch
        {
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
        _currentProfile = profile;
        PlayerUsername = profile.Username;
        PlayerRank = profile.Rank;
        Nickname = profile.Username;
        ProfileBioInput = profile.Bio;

        if (loadCachedImmediately)
        {
            PlayerSkinBytes = _authService.LoadCachedSkinBytes();
            PlayerCapeBytes = _authService.LoadCachedCapeBytes();
        }

        IsAuthenticated = true;
        AuthError = string.Empty;
        PasswordInput = string.Empty;
        IsPasswordVisible = false;
    }

    private async Task RefreshTexturesInBackgroundAsync(UserProfile profile)
    {
        var (skin, cape) = await _authService.RefreshAndCacheTexturesAsync(profile);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (skin != null) PlayerSkinBytes = skin;
            PlayerCapeBytes = cape;
        });
    }

    [RelayCommand]
    private async Task LoginAsync()
    {
        AuthError = string.Empty;
        IsLoggingIn = true;

        try
        {
            var profile = await _authService.LoginAsync(LoginInput, PasswordInput);
            ApplyAuthenticatedProfile(profile, loadCachedImmediately: false);
            _ = RefreshTexturesInBackgroundAsync(profile);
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
    private void OpenProfile()
    {
        if (!IsAuthenticated || _currentProfile == null) return;
        IsSettingsOpen = false;
        ProfileBioInput = _currentProfile.Bio;
        PreviewSkinBytes = PlayerSkinBytes;
        PreviewCapeBytes = PlayerCapeBytes;
        _pendingNewSkinBytes = null;
        _pendingNewCapeBytes = null;
        ProfileStatusText = string.Empty;
        IsProfileOpen = true;
    }

    [RelayCommand]
    private void CloseProfile() => IsProfileOpen = false;

    [RelayCommand]
    private void ToggleSettings()
    {
        IsProfileOpen = false;
        IsSettingsOpen = !IsSettingsOpen;
    }

    [RelayCommand]
    private void CloseSettings() => IsSettingsOpen = false;

    public void StagePreviewSkin(byte[] pngBytes)
    {
        AuthService.ValidateSkinPng(pngBytes);
        _pendingNewSkinBytes = pngBytes;
        PreviewSkinBytes = pngBytes;
        ProfileStatusText = "Скин выбран. Нажмите галочку для сохранения.";
        ProfileStatusColor = "#D4D4D8";
    }

    public void StagePreviewCape(byte[] pngBytes)
    {
        AuthService.ValidateCapePng(pngBytes);
        _pendingNewCapeBytes = pngBytes;
        PreviewCapeBytes = pngBytes;
        ProfileStatusText = "Плащ выбран. Нажмите галочку для сохранения.";
        ProfileStatusColor = "#D4D4D8";
    }

    [RelayCommand]
    private async Task SaveProfileAsync()
    {
        if (_currentProfile == null) return;
        IsSavingProfile = true;
        ProfileStatusText = "Сохранение...";
        ProfileStatusColor = "#A1A1AA";

        try
        {
            var updated = _currentProfile;

            if (ProfileBioInput.Trim() != updated.Bio)
            {
                string savedBio = await _authService.UpdateBioAsync(updated, ProfileBioInput);
                updated = updated with { Bio = savedBio };
                ProfileBioInput = savedBio;
            }

            if (_pendingNewSkinBytes != null)
            {
                string newSkinUrl = await _authService.UploadSkinAsync(updated, _pendingNewSkinBytes);
                updated = updated with { SkinUrl = newSkinUrl };
                PlayerSkinBytes = _pendingNewSkinBytes;
                _pendingNewSkinBytes = null;
            }

            if (_pendingNewCapeBytes != null)
            {
                string newCapeUrl = await _authService.UploadCapeAsync(updated, _pendingNewCapeBytes);
                updated = updated with { CapeUrl = newCapeUrl };
                PlayerCapeBytes = _pendingNewCapeBytes;
                _pendingNewCapeBytes = null;
            }

            _currentProfile = updated;
            _authService.UpdateStoredProfile(updated);

            ProfileStatusText = "Изменения сохранены";
            ProfileStatusColor = "#E4E4E7";
        }
        catch (Exception ex)
        {
            ProfileStatusText = ex.Message;
            ProfileStatusColor = "#F87171";
        }
        finally
        {
            IsSavingProfile = false;
        }
    }

    [RelayCommand]
    private void Logout()
    {
        _authService.Logout();
        _currentProfile = null;
        IsProfileOpen = false;
        IsSettingsOpen = false;
        IsAuthenticated = false;
        PlayerUsername = string.Empty;
        PlayerSkinBytes = null;
        PlayerCapeBytes = null;
        PreviewSkinBytes = null;
        PreviewCapeBytes = null;
        PasswordInput = string.Empty;
        IsPasswordVisible = false;
        AuthError = string.Empty;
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
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Process.Start(new ProcessStartInfo { FileName = "open", ArgumentList = { url }, UseShellExecute = false });
            }
            else
            {
                Process.Start(new ProcessStartInfo { FileName = "xdg-open", ArgumentList = { url }, UseShellExecute = false });
            }
        }
        catch
        {
        }
    }

    private async Task CheckForUpdatesAndNewsAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string url = $"{BaseReleaseUrl}/version.json?nocache={DateTime.UtcNow.Ticks}";
            string json = await _httpClient.GetStringAsync(url, cts.Token);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string newsText = root.TryGetProperty("news", out var newsProp)
                ? newsProp.GetString()?.Trim() ?? ""
                : "";

            string? discord = ReadStringProperty(root, "discord_url");
            if (!string.IsNullOrWhiteSpace(discord)) _discordInviteUrl = discord;

            string? remoteLauncher = ReadStringProperty(root, "launcher") ?? ReadStringProperty(root, "launcher_version");
            string? remoteCore = ReadStringProperty(root, "core");
            string? remoteModpack = ReadStringProperty(root, "modpack");
            string? remoteVisual = ReadStringProperty(root, "visual");
            string? remoteEmotes = ReadStringProperty(root, "emotes");
            string? remoteShaders = ReadStringProperty(root, "shaders");
            string? remoteResources = ReadStringProperty(root, "resources");

            string mcVersion = _minecraftVersion;
            int javaMajor = _requiredJavaMajor;
            if (root.TryGetProperty("minecraft", out var mcObj) && mcObj.ValueKind == JsonValueKind.Object)
            {
                mcVersion = ReadStringProperty(mcObj, "version") ?? mcVersion;
                if (mcObj.TryGetProperty("java_major", out var javaProp) && javaProp.TryGetInt32(out int parsedJava) && parsedJava >= 8)
                {
                    javaMajor = parsedJava;
                }
            }

            string launcherUrl = ResolveOsLauncherUrl(root);
            _minecraftVersion = mcVersion;
            _requiredJavaMajor = javaMajor;
            _launcherDownloadUrl = launcherUrl;
            _coreUrls = ReadUrlArray(root, "core", _coreUrls);
            _modpackUrls = ReadUrlArray(root, "modpack", _modpackUrls);
            _visualUrls = ReadUrlArray(root, "visual", _visualUrls);
            _emotesUrls = ReadUrlArray(root, "emotes", _emotesUrls);
            _shadersUrls = ReadUrlArray(root, "shaders", _shadersUrls);
            _resourcesUrls = ReadUrlArray(root, "resources", _resourcesUrls);
            _isManifestLoaded = true;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                ServerNews = !string.IsNullOrWhiteSpace(newsText)
                    ? FormatMonochromeNews(newsText)
                    : "Добро пожаловать на **CapeLand**!";

                if (!string.IsNullOrEmpty(remoteLauncher))
                {
                    LatestLauncherVersion = remoteLauncher;
                    IsLauncherUpdateAvailable = !string.IsNullOrEmpty(launcherUrl) &&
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
            });

            CheckIfGameDownloaded();
        }
        catch
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ServerNews == "Загрузка новостей...")
                    ServerNews = "Не удалось загрузить новости. Проверьте подключение к интернету.";
            });
            CheckIfGameDownloaded();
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

    private void LoadBackgroundImage()
    {
        try
        {
            var uri = new Uri("avares://CapeLandLauncher/Assets/background.png");
            if (Avalonia.Platform.AssetLoader.Exists(uri))
            {
                using var stream = Avalonia.Platform.AssetLoader.Open(uri);
                BgImage = new Bitmap(stream);
            }
        }
        catch
        {
            BgImage = null;
        }
    }

    private bool HasCoreFilesOnDisk()
    {
        string versionsFolder = Path.Combine(_gamePath, "versions");
        string librariesFolder = Path.Combine(_gamePath, "libraries");
        string assetsFolder = Path.Combine(_gamePath, "assets");

        return Directory.Exists(versionsFolder) && Directory.GetFiles(versionsFolder, "*.jar", SearchOption.AllDirectories).Length > 0 &&
               Directory.Exists(librariesFolder) && Directory.GetFiles(librariesFolder, "*.jar", SearchOption.AllDirectories).Length > 0 &&
               Directory.Exists(assetsFolder) && Directory.GetDirectories(assetsFolder).Length > 0;
    }

    private void CheckIfGameDownloaded(bool updateStatus = true)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                string modsFolder = Path.Combine(_gamePath, "mods");
                string shadersFolder = Path.Combine(_gamePath, "shaderpacks");
                string resourcePacksFolder = Path.Combine(_gamePath, "resourcepacks");
                string emotesFolder = Path.Combine(_gamePath, "emotes");

                bool hasCore = HasCoreFilesOnDisk();
                bool hasMods = Directory.Exists(modsFolder) && Directory.GetFiles(modsFolder, "*.jar", SearchOption.TopDirectoryOnly).Length > 0;

                IsGameDownloaded = hasCore && hasMods;

                IsVisualModsDownloaded = File.Exists(Path.Combine(_gamePath, "visual_mods_list.txt"));
                IsShadersDownloaded = Directory.Exists(shadersFolder) && Directory.GetFiles(shadersFolder, "*", SearchOption.AllDirectories).Length > 0;
                IsResourcePacksDownloaded = Directory.Exists(resourcePacksFolder) && Directory.GetFiles(resourcePacksFolder, "*", SearchOption.AllDirectories).Length > 0;
                IsEmotesDownloaded = Directory.Exists(emotesFolder) && Directory.GetFiles(emotesFolder, "*", SearchOption.AllDirectories).Length > 0;

                bool hasPendingDownloads = !IsGameDownloaded ||
                                           (IncludeVisualMods && !IsVisualModsDownloaded) ||
                                           (IncludeShaders && !IsShadersDownloaded) ||
                                           (IncludeResourcePacks && !IsResourcePacksDownloaded) ||
                                           (IncludeEmotes && !IsEmotesDownloaded);

                bool hasPendingUpdates = IsCoreUpdateAvailable ||
                                         IsModpackUpdateAvailable ||
                                         (IncludeVisualMods && IsVisualUpdateAvailable) ||
                                         (IncludeShaders && IsShadersUpdateAvailable) ||
                                         (IncludeResourcePacks && IsResourcesUpdateAvailable) ||
                                         (IncludeEmotes && IsEmotesUpdateAvailable);

                HasMissingComponents = hasPendingDownloads || hasPendingUpdates;

                bool canAutoUpdateLauncher = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && IsLauncherUpdateAvailable;

                if (canAutoUpdateLauncher) PlayButtonText = "Обновить лаунчер";
                else if (hasPendingUpdates) PlayButtonText = "Обновить сборку";
                else if (!IsGameDownloaded) PlayButtonText = "Скачать и Играть";
                else PlayButtonText = hasPendingDownloads ? "Докачать и играть" : "Начать игру";

                if (updateStatus)
                {
                    if (IsLauncherUpdateAvailable && !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    {
                        StatusText = $"Доступно обновление лаунчера v{LatestLauncherVersion} на capeland.ru";
                        StatusTextColor = "#E4E4E7";
                    }
                    else if (IsGameDownloaded && !hasPendingUpdates && !canAutoUpdateLauncher)
                    {
                        StatusText = "Сборка готова к запуску";
                        StatusTextColor = "#D4D4D8";
                    }
                }
            }
            catch
            {
            }
        });
    }

    private void LoadSettings()
    {
        try
        {
            Directory.CreateDirectory(_gamePath);

            var asmVer = Assembly.GetExecutingAssembly().GetName().Version;
            CurrentLauncherVersion = asmVer != null
                ? $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}"
                : "1.0.0";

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
            else
            {
                CurrentModpackVersion = ReadLegacyTxtVersion("modpack_version.txt");
                CurrentVisualVersion = ReadLegacyTxtVersion("visual_local_version.txt");
                CurrentEmotesVersion = ReadLegacyTxtVersion("emotes_local_version.txt");
                CurrentShadersVersion = ReadLegacyTxtVersion("shaders_local_version.txt");
                CurrentResourcesVersion = ReadLegacyTxtVersion("resources_local_version.txt");
                CurrentCoreVersion = HasCoreFilesOnDisk() ? "1.0.0" : "0.0.0";
                SaveInstalledVersions();
            }

            if (!HasCoreFilesOnDisk()) CurrentCoreVersion = "0.0.0";

            if (File.Exists(_settingsFilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_settingsFilePath));
                var root = doc.RootElement;

                if (root.TryGetProperty("IncludeVisualMods", out var vis)) IncludeVisualMods = vis.GetBoolean();
                if (root.TryGetProperty("IncludeShaders", out var shd)) IncludeShaders = shd.GetBoolean();
                if (root.TryGetProperty("IncludeResourcePacks", out var res)) IncludeResourcePacks = res.GetBoolean();
                if (root.TryGetProperty("IncludeEmotes", out var emo)) IncludeEmotes = emo.GetBoolean();
                if (root.TryGetProperty("AllocatedRamMb", out var ram))
                    AllocatedRamMb = Math.Clamp(ram.GetInt32(), 1024, MaxSystemRamMb);
                if (root.TryGetProperty("CloseAfterLaunch", out var close)) CloseAfterLaunch = close.GetBoolean();
                if (root.TryGetProperty("UserZoomScale", out var zoom))
                    UserZoomScale = Math.Clamp(zoom.GetDouble(), 0.75, 1.45);
            }
        }
        catch
        {
        }
    }

    private string ReadLegacyTxtVersion(string fileName)
    {
        string path = Path.Combine(_gamePath, fileName);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : "0.0.0";
    }

    private void SaveInstalledVersions()
    {
        try
        {
            Directory.CreateDirectory(_gamePath);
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
        catch
        {
        }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(_gamePath);
            var settings = new
            {
                IncludeVisualMods,
                IncludeShaders,
                IncludeResourcePacks,
                IncludeEmotes,
                AllocatedRamMb,
                CloseAfterLaunch,
                UserZoomScale
            };

            string json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            string tmpPath = _settingsFilePath + ".tmp";
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, _settingsFilePath, overwrite: true);
            SaveInstalledVersions();
        }
        catch
        {
        }
    }

    [RelayCommand]
    private void OpenGameFolder() => GamePathService.OpenFolder(_gamePath);

    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private void DeleteVisualMods()
    {
        try
        {
            string modsFolder = Path.Combine(_gamePath, "mods");
            string listFile = Path.Combine(_gamePath, "visual_mods_list.txt");

            if (File.Exists(listFile) && Directory.Exists(modsFolder))
            {
                foreach (string fileName in File.ReadAllLines(listFile))
                {
                    if (string.IsNullOrWhiteSpace(fileName)) continue;
                    string target = Path.Combine(modsFolder, fileName.Trim());
                    if (File.Exists(target)) File.Delete(target);
                }
                File.Delete(listFile);
            }

            CurrentVisualVersion = "0.0.0";
            SaveInstalledVersions();
            StatusText = "Визуальные моды удалены.";
            CheckIfGameDownloaded(false);
        }
        catch
        {
            StatusText = "Ошибка: Закройте запущенный Minecraft перед удалением.";
            StatusTextColor = "#F87171";
        }
    }

    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private void DeleteShaders()
    {
        try
        {
            SafeDeleteDirectory(Path.Combine(_gamePath, "shaderpacks"));
            CurrentShadersVersion = "0.0.0";
            SaveInstalledVersions();
            StatusText = "Шейдеры удалены.";
            CheckIfGameDownloaded(false);
        }
        catch
        {
            StatusText = "Ошибка: Закройте запущенный Minecraft перед удалением.";
            StatusTextColor = "#F87171";
        }
    }

    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private void DeleteResourcePacks()
    {
        try
        {
            SafeDeleteDirectory(Path.Combine(_gamePath, "resourcepacks"));
            CurrentResourcesVersion = "0.0.0";
            SaveInstalledVersions();
            StatusText = "Ресурс-паки удалены.";
            CheckIfGameDownloaded(false);
        }
        catch
        {
            StatusText = "Ошибка: Закройте запущенный Minecraft перед удалением.";
            StatusTextColor = "#F87171";
        }
    }

    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private void DeleteEmotes()
    {
        try
        {
            SafeDeleteDirectory(Path.Combine(_gamePath, "emotes"));
            CurrentEmotesVersion = "0.0.0";
            SaveInstalledVersions();
            StatusText = "Эмоции удалены.";
            CheckIfGameDownloaded(false);
        }
        catch
        {
            StatusText = "Ошибка: Закройте запущенный Minecraft перед удалением.";
            StatusTextColor = "#F87171";
        }
    }

    [RelayCommand(CanExecute = nameof(CanModifyFiles))]
    private void DeleteFullGame()
    {
        try
        {
            if (Directory.Exists(_gamePath))
            {
                foreach (string dir in Directory.GetDirectories(_gamePath))
                {
                    if (Path.GetFileName(dir).Equals("cache", StringComparison.OrdinalIgnoreCase)) continue;
                    SafeDeleteDirectory(dir);
                }

                foreach (string file in Directory.GetFiles(_gamePath))
                {
                    string name = Path.GetFileName(file);
                    if (name.Equals("auth_session.dat", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("launcher_settings.json", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); } catch { }
                }
            }

            CurrentCoreVersion = "0.0.0";
            CurrentModpackVersion = "0.0.0";
            CurrentVisualVersion = "0.0.0";
            CurrentEmotesVersion = "0.0.0";
            CurrentShadersVersion = "0.0.0";
            CurrentResourcesVersion = "0.0.0";
            SaveSettings();

            StatusText = "Игра удалена (аккаунт сохранён).";
            CheckIfGameDownloaded(false);
        }
        catch
        {
            StatusText = "Ошибка: Закройте Minecraft перед удалением.";
            StatusTextColor = "#F87171";
        }
    }

    private static void SafeDeleteDirectory(string targetDir)
    {
        if (!Directory.Exists(targetDir)) return;
        foreach (string file in Directory.GetFiles(targetDir, "*", SearchOption.AllDirectories))
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { }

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
            foreach (string file in Directory.GetFiles(subDir, searchPattern, SearchOption.AllDirectories))
            {
                try { File.Move(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true); } catch { }
            }
            try { if (!Directory.EnumerateFileSystemEntries(subDir).Any()) Directory.Delete(subDir, false); } catch { }
        }
    }

    [RelayCommand]
    private async Task DownloadAndPlayAsync()
    {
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

        SaveSettings();
        IsBusy = true;
        ProgressValue = 0;
        StatusTextColor = "#D4D4D8";

        try
        {
            if (_manifestLoadTask != null) await _manifestLoadTask;
            if (!_isManifestLoaded)
            {
                StatusText = "Получение манифеста обновлений...";
                await CheckForUpdatesAndNewsAsync();
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) && IsLauncherUpdateAvailable)
            {
                await PerformLauncherUpdateAsync();
                return;
            }

            string modsFolder = Path.Combine(_gamePath, "mods");
            string shadersFolder = Path.Combine(_gamePath, "shaderpacks");
            string resourcePacksFolder = Path.Combine(_gamePath, "resourcepacks");
            string emotesFolder = Path.Combine(_gamePath, "emotes");

            if (!HasCoreFilesOnDisk() || IsCoreUpdateAvailable)
            {
                if (IsCoreUpdateAvailable)
                {
                    StatusText = "Очистка старой версии ядра...";
                    SafeDeleteDirectory(Path.Combine(_gamePath, "versions"));
                    SafeDeleteDirectory(Path.Combine(_gamePath, "libraries"));
                    SafeDeleteDirectory(Path.Combine(_gamePath, "bin"));
                }

                var coreProgress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = p.Percent * 0.28;
                    StatusText = $"Ядро: {p.Status}";
                });

                await _modManagerService.DownloadAndExtractPackAsync(_coreUrls, _gamePath, coreProgress);
                UnwrapNestedCoreFolders();

                if (!HasCoreFilesOnDisk())
                    throw new Exception("Ядро распаковано некорректно (отсутствуют versions/libraries/assets).");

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
                    ProgressValue = 28 + (p.Percent * 0.16);
                    StatusText = $"Обязательные моды: {p.Status}";
                });

                await InstallModArchiveWithManifestAsync(
                    _modpackUrls, modsFolder, Path.Combine(_gamePath, "required_mods_list.txt"),
                    "_temp_required", wipeAllModsIfNoManifest: IsModpackUpdateAvailable, reqProgress);

                CurrentModpackVersion = LatestModpackVersion;
                IsModpackUpdateAvailable = false;
                SaveInstalledVersions();
            }

            string visualListPath = Path.Combine(_gamePath, "visual_mods_list.txt");
            if (IncludeVisualMods && (!File.Exists(visualListPath) || IsVisualUpdateAvailable))
            {
                var progress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 44 + (p.Percent * 0.14);
                    StatusText = $"Визуальные моды: {p.Status}";
                });

                await InstallModArchiveWithManifestAsync(
                    _visualUrls, modsFolder, visualListPath, "_temp_visual",
                    wipeAllModsIfNoManifest: false, progress);

                CurrentVisualVersion = LatestVisualVersion;
                IsVisualUpdateAvailable = false;
                SaveInstalledVersions();
            }

            if (IncludeEmotes && (!IsEmotesDownloaded || IsEmotesUpdateAvailable))
            {
                var progress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 58 + (p.Percent * 0.10);
                    StatusText = $"Эмоции: {p.Status}";
                });

                if (IsEmotesUpdateAvailable) SafeDeleteDirectory(emotesFolder);
                await _modManagerService.DownloadAndExtractPackAsync(_emotesUrls, emotesFolder, progress);

                CurrentEmotesVersion = LatestEmotesVersion;
                IsEmotesUpdateAvailable = false;
                SaveInstalledVersions();
            }

            if (IncludeShaders && (!IsShadersDownloaded || IsShadersUpdateAvailable))
            {
                var progress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 68 + (p.Percent * 0.11);
                    StatusText = $"Шейдеры: {p.Status}";
                });

                if (IsShadersUpdateAvailable) SafeDeleteDirectory(shadersFolder);
                await _modManagerService.DownloadAndExtractPackAsync(_shadersUrls, shadersFolder, progress);
                FlattenArchivesSafely(shadersFolder, "*.zip");

                CurrentShadersVersion = LatestShadersVersion;
                IsShadersUpdateAvailable = false;
                SaveInstalledVersions();
            }

            if (IncludeResourcePacks && (!IsResourcePacksDownloaded || IsResourcesUpdateAvailable))
            {
                var progress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 79 + (p.Percent * 0.11);
                    StatusText = $"Текстуры: {p.Status}";
                });

                if (IsResourcesUpdateAvailable) SafeDeleteDirectory(resourcePacksFolder);
                await _modManagerService.DownloadAndExtractPackAsync(_resourcesUrls, resourcePacksFolder, progress);
                FlattenArchivesSafely(resourcePacksFolder, "*.zip");
                EnableAllResourcePacks(_gamePath);

                CurrentResourcesVersion = LatestResourcesVersion;
                IsResourcesUpdateAvailable = false;
                SaveInstalledVersions();
            }

            string runtimeDir = Path.Combine(_gamePath, "runtime");
            string javaExeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "javaw.exe" : "java";
            bool hasJava = Directory.Exists(runtimeDir) &&
                           Directory.GetFiles(runtimeDir, javaExeName, SearchOption.AllDirectories).Length > 0;

            if (!hasJava)
            {
                string os = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows"
                    : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "mac"
                    : "linux";
                string arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "aarch64" : "x64";

                var javaProgress = new Progress<(double Percent, string Status)>(p =>
                {
                    ProgressValue = 90 + (p.Percent * 0.05);
                    StatusText = $"Загрузка Java {_requiredJavaMajor} (один раз): {p.Status}";
                });

                string javaUrl = $"https://api.adoptium.net/v3/binary/latest/{_requiredJavaMajor}/ga/{os}/{arch}/jre/hotspot/normal/eclipse";
                await _modManagerService.DownloadAndExtractPackAsync(javaUrl, runtimeDir, javaProgress);
                ModManagerService.EnsureRuntimeUnixPermissions(runtimeDir);
            }

            SaveSettings();

            StatusText = "Запуск Minecraft Fabric...";
            var launcherService = new MinecraftLauncherService(_gamePath, _modManagerService);
            await launcherService.LaunchAsync(cleanNick, _minecraftVersion, autoConnect: true, AllocatedRamMb, (status, percent) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    StatusText = status;
                    ProgressValue = 95 + (percent * 0.05);
                });
            }, _requiredJavaMajor);

            if (CloseAfterLaunch)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (Avalonia.Application.Current?.ApplicationLifetime is
                        Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
                    {
                        desktop.Shutdown();
                    }
                    else
                    {
                        Environment.Exit(0);
                    }
                });
            }

            CheckIfGameDownloaded(false);
            StatusText = "CapeLand запущен. Приятной игры!";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Превышено время ожидания ответа от сервера. Попробуйте ещё раз.";
            StatusTextColor = "#F87171";
            CheckIfGameDownloaded(false);
        }
        catch (Exception ex)
        {
            StatusText = $"Ошибка: {ex.Message}";
            StatusTextColor = "#F87171";
            CheckIfGameDownloaded(false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task InstallModArchiveWithManifestAsync(
        string[] urls, string modsFolder, string manifestFilePath,
        string tempFolderName, bool wipeAllModsIfNoManifest,
        IProgress<(double Percent, string Status)> progress)
    {
        string tempDir = Path.Combine(_gamePath, tempFolderName);
        SafeDeleteDirectory(tempDir);

        try
        {
            await _modManagerService.DownloadAndExtractPackAsync(urls, tempDir, progress);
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
                string visualManifest = Path.Combine(_gamePath, "visual_mods_list.txt");
                if (File.Exists(visualManifest)) File.Delete(visualManifest);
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

    private void UnwrapNestedCoreFolders()
    {
        foreach (string nestedName in new[] { "game_core", "clean_mc" })
        {
            string nestedCore = Path.Combine(_gamePath, nestedName);
            if (!Directory.Exists(nestedCore)) continue;

            foreach (string dir in Directory.GetDirectories(nestedCore))
            {
                string destDir = Path.Combine(_gamePath, Path.GetFileName(dir));
                if (Directory.Exists(destDir)) SafeDeleteDirectory(destDir);
                Directory.Move(dir, destDir);
            }

            foreach (string file in Directory.GetFiles(nestedCore))
            {
                File.Copy(file, Path.Combine(_gamePath, Path.GetFileName(file)), overwrite: true);
                File.Delete(file);
            }

            SafeDeleteDirectory(nestedCore);
        }
    }

    private async Task PerformLauncherUpdateAsync()
    {
        if (string.IsNullOrWhiteSpace(_launcherDownloadUrl))
        {
            IsLauncherUpdateAvailable = false;
            CheckIfGameDownloaded();
            return;
        }

        var updateProgress = new Progress<(double Percent, string Status)>(p =>
        {
            ProgressValue = p.Percent;
            StatusText = $"Скачивание лаунчера: {p.Status}";
        });

        string newExePath = Path.Combine(_gamePath, "CapeLandLauncher_new.exe");
        if (File.Exists(newExePath)) File.Delete(newExePath);

        await _modManagerService.DownloadDirectFileAsync(_launcherDownloadUrl, _gamePath, "CapeLandLauncher_new.exe", updateProgress);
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
            try { File.Delete(newExe); } catch { }
            CheckIfGameDownloaded();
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

    private static void EnableAllResourcePacks(string gamePath)
    {
        string optionsPath = Path.Combine(gamePath, "options.txt");
        string resourcePacksFolder = Path.Combine(gamePath, "resourcepacks");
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
        catch
        {
        }
    }
}