#nullable enable
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CapeLandLauncher.Models;
using SkiaSharp;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public sealed class AuthService : IAuthService
{
    private const string BaseApiUrl = "https://capeland.ru";
    private const string MsaTenantUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0";
    private static readonly JsonSerializerOptions StoreJsonOptions = new() { WriteIndented = true };
    private static readonly Regex NickRegex = new("^[a-zA-Z0-9_]{3,16}$", RegexOptions.Compiled);

    private readonly HttpClient _httpClient;
    private readonly string _storeFilePath;
    private readonly string _legacySessionFilePath;
    private readonly string _cacheRootDir;
    private readonly string _accountsCacheDir;
    private readonly object _storeLock = new();
    private AccountStoreData? _store;

    public string MicrosoftClientId { get; set; }
    public string ElyByClientId { get; set; }
    public string ElyByClientSecret { get; set; }

    public AuthService(string gamePath)
    {
        _storeFilePath = Path.Combine(gamePath, "accounts_store.dat");
        _legacySessionFilePath = Path.Combine(gamePath, "auth_session.dat");
        _cacheRootDir = Path.Combine(gamePath, "cache");
        _accountsCacheDir = Path.Combine(_cacheRootDir, "accounts");
        _httpClient = HttpClientPool.Shared;
        ElyByClientId = Environment.GetEnvironmentVariable("CAPELAND_ELY_CLIENT_ID") ?? string.Empty;
        ElyByClientSecret = Environment.GetEnvironmentVariable("CAPELAND_ELY_CLIENT_SECRET") ?? string.Empty;
        MicrosoftClientId = Environment.GetEnvironmentVariable("CAPELAND_MSA_CLIENT_ID") 
            ?? "c36a9fb6-4f2a-41ff-90bd-ae7cc92031eb";
    }
    private static string GeneratePkceVerifier()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string GeneratePkceChallenge(string verifier)
    {
        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        return Convert.ToBase64String(hash)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public IReadOnlyList<LauncherAccount> GetAccounts()
    {
        lock (_storeLock)
        {
            return EnsureStoreLoaded().Accounts.ToList();
        }
    }

    public LauncherAccount? GetActiveAccount()
    {
        lock (_storeLock)
        {
            AccountStoreData store = EnsureStoreLoaded();
            if (store.Accounts.Count == 0) return null;

            LauncherAccount? active = !string.IsNullOrWhiteSpace(store.ActiveAccountId)
                ? store.Accounts.FirstOrDefault(a => string.Equals(a.Id, store.ActiveAccountId, StringComparison.OrdinalIgnoreCase))
                : null;

            return active ?? store.Accounts[0];
        }
    }

    public void SetActiveAccount(string accountId)
    {
        lock (_storeLock)
        {
            AccountStoreData store = EnsureStoreLoaded();
            if (store.Accounts.Any(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase)))
            {
                store.ActiveAccountId = accountId;
                SaveEncryptedStore(store);
            }
        }
    }

    public void RemoveAccount(string accountId)
    {
        lock (_storeLock)
        {
            AccountStoreData store = EnsureStoreLoaded();
            store.Accounts.RemoveAll(a => string.Equals(a.Id, accountId, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(store.ActiveAccountId, accountId, StringComparison.OrdinalIgnoreCase))
            {
                store.ActiveAccountId = store.Accounts.FirstOrDefault()?.Id;
            }
            SaveEncryptedStore(store);
        }

        TryDeleteDirectory(GetAccountCacheDir(accountId));
    }

    public void UpdateStoredAccount(LauncherAccount account)
    {
        lock (_storeLock)
        {
            AccountStoreData store = EnsureStoreLoaded();
            UpsertAccountLocked(store, account, setAsActive: false);
            SaveEncryptedStore(store);
        }
    }

    public void LogoutActiveAccount()
    {
        LauncherAccount? active = GetActiveAccount();
        if (active != null)
            RemoveAccount(active.Id);
    }

    public LauncherAccount AddOrSelectOfflineAccount(string username)
    {
        string clean = (username ?? string.Empty).Trim();
        if (!NickRegex.IsMatch(clean))
            throw new Exception("Никнейм должен содержать 3–16 символов (латиница, цифры или _).");

        string accId = $"offline:{clean.ToLowerInvariant()}";
        string skinPath = GetAccountSkinPath(accId);
        if (!File.Exists(skinPath))
        {
            byte[] steveBytes = LoadDefaultSteveSkinBytes();
            if (steveBytes.Length > 0)
                SaveToCache(skinPath, steveBytes);
        }

        var account = new LauncherAccount
        {
            Id = accId,
            Type = AccountType.Offline,
            Username = clean,
            Uuid = CreateOfflineUuid(clean),
            AccessToken = "0",
            Rank = "Оффлайн",
            SkinUrl = skinPath
        };

        lock (_storeLock)
        {
            AccountStoreData store = EnsureStoreLoaded();
            UpsertAccountLocked(store, account, setAsActive: true);
            SaveEncryptedStore(store);
        }

        return account;
    }

    public async Task<LauncherAccount> LoginCapeLandAsync(string login, string password, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(login) || string.IsNullOrWhiteSpace(password))
            throw new Exception("Введите ник/почту и пароль.");

        string payload = JsonSerializer.Serialize(new
        {
            username = login.Trim(),
            password
        });

        try
        {
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            using var response = await _httpClient.PostAsync($"{BaseApiUrl}/api/auth/login", content, cts.Token);

            string json = await response.Content.ReadAsStringAsync(cts.Token);

            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch { throw new Exception($"Сервер capeland.ru вернул некорректный ответ (HTTP {(int)response.StatusCode})."); }

            using (doc)
            {
                var root = doc.RootElement;
                if (!response.IsSuccessStatusCode)
                {
                    string errMsg = root.TryGetProperty("error", out var errProp)
                        ? errProp.GetString() ?? "Ошибка авторизации"
                        : $"Ошибка сервера ({(int)response.StatusCode})";
                    throw new Exception(errMsg);
                }

                string token = root.GetProperty("token").GetString()
                    ?? throw new Exception("Сервер не вернул токен сессии.");

                LauncherAccount account = ParseCapeLandAccount(root.GetProperty("user"), token);
                lock (_storeLock)
                {
                    AccountStoreData store = EnsureStoreLoaded();
                    UpsertAccountLocked(store, account, setAsActive: true);
                    SaveEncryptedStore(store);
                }
                return account;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new Exception("Сервер capeland.ru не ответил вовремя. Проверьте интернет.");
        }
        catch (HttpRequestException)
        {
            throw new Exception("Не удалось подключиться к capeland.ru. Проверьте интернет.");
        }
    }

    public async Task<MicrosoftDeviceCodeInfo> StartMicrosoftDeviceCodeAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(MicrosoftClientId))
            throw new Exception("Microsoft Client ID не настроен. Укажите CAPELAND_MSA_CLIENT_ID или msa_client_id в манифесте.");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = MicrosoftClientId,
            ["scope"] = "XboxLive.signin offline_access"
        });

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await _httpClient.PostAsync($"{MsaTenantUrl}/devicecode", form, cts.Token);
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!response.IsSuccessStatusCode)
        {
            string desc = root.TryGetProperty("error_description", out var dp) ? dp.GetString() ?? json : json;
            throw new Exception($"Ошибка Microsoft OAuth: {desc}");
        }

        string deviceCode = root.GetProperty("device_code").GetString() ?? throw new Exception("Не получен device_code.");
        string userCode = root.GetProperty("user_code").GetString() ?? throw new Exception("Не получен user_code.");
        string verificationUri = root.TryGetProperty("verification_uri", out var vu) ? vu.GetString() ?? "https://microsoft.com/link" : "https://microsoft.com/link";
        int expiresIn = root.TryGetProperty("expires_in", out var ex) && ex.TryGetInt32(out int exVal) ? exVal : 900;
        int interval = root.TryGetProperty("interval", out var iv) && iv.TryGetInt32(out int ivVal) ? Math.Max(2, ivVal) : 5;

        return new MicrosoftDeviceCodeInfo(deviceCode, userCode, verificationUri, expiresIn, interval);
    }

    public async Task<LauncherAccount> PollMicrosoftDeviceCodeAsync(MicrosoftDeviceCodeInfo deviceCode, CancellationToken cancellationToken = default)
    {
        int intervalSec = Math.Max(2, deviceCode.IntervalSeconds);
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(deviceCode.ExpiresInSeconds);

        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromSeconds(intervalSec), cancellationToken);

            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["client_id"] = MicrosoftClientId,
                ["device_code"] = deviceCode.DeviceCode
            });

            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            reqCts.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await _httpClient.PostAsync($"{MsaTenantUrl}/token", form, reqCts.Token);
            string json = await response.Content.ReadAsStringAsync(reqCts.Token);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (response.IsSuccessStatusCode)
            {
                string msaAccess = root.GetProperty("access_token").GetString()
                    ?? throw new Exception("Microsoft не вернул access_token.");
                string? msaRefresh = root.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;

                LauncherAccount account = await ExchangeMsaTokenForMinecraftAsync(msaAccess, msaRefresh, cancellationToken);
                lock (_storeLock)
                {
                    AccountStoreData store = EnsureStoreLoaded();
                    UpsertAccountLocked(store, account, setAsActive: true);
                    SaveEncryptedStore(store);
                }
                return account;
            }

            string err = root.TryGetProperty("error", out var ep) ? ep.GetString() ?? string.Empty : string.Empty;
            if (string.Equals(err, "authorization_pending", StringComparison.Ordinal))
                continue;
            if (string.Equals(err, "slow_down", StringComparison.Ordinal))
            {
                intervalSec += 5;
                continue;
            }
            if (string.Equals(err, "expired_token", StringComparison.Ordinal))
                throw new Exception("Время кода подтверждения истекло. Попробуйте снова.");
            if (string.Equals(err, "authorization_declined", StringComparison.Ordinal))
                throw new Exception("Вход через Microsoft отменён.");

            string desc = root.TryGetProperty("error_description", out var dp) ? dp.GetString() ?? err : err;
            throw new Exception(string.IsNullOrWhiteSpace(desc) ? "Ошибка авторизации Microsoft." : desc);
        }

        throw new Exception("Время ожидания подтверждения Microsoft истекло.");
    }

    public async Task<LauncherAccount> EnsureValidAccountForLaunchAsync(LauncherAccount account, CancellationToken cancellationToken = default)
    {
        if (account.Type == AccountType.Offline || account.Type == AccountType.ElyBy)
            return account;

        if (account.Type == AccountType.CapeLand)
        {
            if (string.IsNullOrWhiteSpace(account.AccessToken) || IsJwtExpired(account.AccessToken))
                throw new Exception("Сессия CapeLand истекла. Войдите в аккаунт CapeLand заново.");
            return account;
        }

        bool needsRefresh = !account.TokenExpiresAtUtc.HasValue ||
                            account.TokenExpiresAtUtc.Value <= DateTimeOffset.UtcNow.AddMinutes(5);

        if (!needsRefresh && !string.IsNullOrWhiteSpace(account.AccessToken) && account.AccessToken != "0")
            return account;

        if (string.IsNullOrWhiteSpace(account.RefreshToken))
            throw new Exception("Токен Microsoft истёк. Войдите через Microsoft заново.");

        LauncherAccount refreshed = await RefreshMicrosoftAccountAsync(account, cancellationToken);
        UpdateStoredAccount(refreshed);
        return refreshed;
    }

    public async Task<LauncherAccount> LoginElyByAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ElyByClientId))
            throw new Exception("Ely.by Client ID не настроен. Укажите CAPELAND_ELY_CLIENT_ID или ely_client_id в манифесте.");

        string clientId = ElyByClientId.Trim();
        const string redirectUri = "http://127.0.0.1:28543/callback";

        string codeVerifier = GeneratePkceVerifier();
        string codeChallenge = GeneratePkceChallenge(codeVerifier);

        string authUrl = $"https://account.ely.by/oauth2/v1?client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&response_type=code&scope={Uri.EscapeDataString("account_info account_email minecraft_server_session")}&code_challenge={Uri.EscapeDataString(codeChallenge)}&code_challenge_method=S256&prompt=select_account";

        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:28543/");
        try
        {
            listener.Start();
        }
        catch (Exception ex)
        {
            throw new Exception("Не удалось открыть локальный порт для авторизации Ely.by. Проверьте фаервол.", ex);
        }

        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                Process.Start(new ProcessStartInfo { FileName = authUrl, UseShellExecute = true });
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                Process.Start(new ProcessStartInfo { FileName = "open", ArgumentList = { authUrl }, UseShellExecute = false });
            else
                Process.Start(new ProcessStartInfo { FileName = "xdg-open", ArgumentList = { authUrl }, UseShellExecute = false });
        }
        catch (Exception ex)
        {
            listener.Stop();
            throw new Exception($"Не удалось открыть браузер: {ex.Message}");
        }

        string authCode;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            cts.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                var contextTask = listener.GetContextAsync();
                var completedTask = await Task.WhenAny(contextTask, Task.Delay(Timeout.Infinite, cts.Token));
                if (completedTask != contextTask)
                    throw new OperationCanceledException();

                HttpListenerContext context = await contextTask;
                string? code = context.Request.QueryString["code"];

                string responseString = "<html><body style='font-family:sans-serif;background:#090A0E;color:#FFF;display:flex;align-items:center;justify-content:center;height:90vh;'><h2>Успешный вход в Ely.by! Можете закрыть вкладку.</h2></body></html>";
                byte[] buffer = Encoding.UTF8.GetBytes(responseString);
                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.ContentLength64 = buffer.Length;
                await context.Response.OutputStream.WriteAsync(buffer, cancellationToken);
                context.Response.OutputStream.Close();

                if (string.IsNullOrWhiteSpace(code))
                    throw new Exception("Авторизация Ely.by была отменена пользователем.");

                authCode = code;
            }
            finally
            {
                listener.Stop();
            }
        }

        using var tokenForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["client_secret"] = string.IsNullOrWhiteSpace(ElyByClientSecret) ? string.Empty : ElyByClientSecret.Trim(),
            ["redirect_uri"] = redirectUri,
            ["code"] = authCode,
            ["code_verifier"] = codeVerifier
        });

        using var tokenRes = await _httpClient.PostAsync("https://account.ely.by/api/oauth2/v1/token", tokenForm, cancellationToken);
        string tokenJson = await tokenRes.Content.ReadAsStringAsync(cancellationToken);
        if (!tokenRes.IsSuccessStatusCode)
            throw new Exception($"Ошибка получения токена Ely.by: {tokenJson}");

        string accessToken;
        string? refreshToken;
        int expiresIn;
        using (var tDoc = JsonDocument.Parse(tokenJson))
        {
            accessToken = tDoc.RootElement.GetProperty("access_token").GetString() ?? throw new Exception("Не получен access_token Ely.by.");
            refreshToken = tDoc.RootElement.TryGetProperty("refresh_token", out var rf) ? rf.GetString() : null;
            expiresIn = tDoc.RootElement.TryGetProperty("expires_in", out var exp) && exp.TryGetInt32(out int ev) ? ev : 86400;
        }

        using var infoReq = new HttpRequestMessage(HttpMethod.Get, "https://account.ely.by/api/account/v1/info");
        infoReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var infoRes = await _httpClient.SendAsync(infoReq, cancellationToken);
        string infoJson = await infoRes.Content.ReadAsStringAsync(cancellationToken);
        if (!infoRes.IsSuccessStatusCode)
            throw new Exception($"Не удалось загрузить профиль Ely.by: {infoJson}");

        int elyUserId = 0;
        string username;
        string uuid;
        string? skinUrl = null;
        string? capeUrl = null;

        using (var iDoc = JsonDocument.Parse(infoJson))
        {
            var root = iDoc.RootElement;
            if (root.TryGetProperty("id", out var idp) && idp.TryGetInt32(out int parsedId))
                elyUserId = parsedId;
            username = root.GetProperty("username").GetString() ?? "Player";
            uuid = root.TryGetProperty("uuid", out var up) ? up.GetString() ?? CreateOfflineUuid(username) : CreateOfflineUuid(username);
            skinUrl = $"http://skinsystem.ely.by/skins/{Uri.EscapeDataString(username)}.png";
            capeUrl = $"http://skinsystem.ely.by/cloaks/{Uri.EscapeDataString(username)}.png";
        }

        var account = new LauncherAccount
        {
            Id = $"elyby:{uuid.ToLowerInvariant()}",
            Type = AccountType.ElyBy,
            Username = username,
            Uuid = uuid,
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            TokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(expiresIn),
            ElyByUserId = elyUserId,
            Rank = "Ely.by",
            SkinUrl = skinUrl,
            CapeUrl = capeUrl
        };

        lock (_storeLock)
        {
            AccountStoreData store = EnsureStoreLoaded();
            UpsertAccountLocked(store, account, setAsActive: true);
            SaveEncryptedStore(store);
        }

        return account;
    }

    public async Task<LauncherAccount?> RefreshActiveAccountAsync(CancellationToken cancellationToken = default)
    {
        LauncherAccount? active = GetActiveAccount();
        if (active == null) return null;

        if (active.Type == AccountType.Offline)
            return active;

        if (active.Type == AccountType.CapeLand)
        {
            if (string.IsNullOrWhiteSpace(active.AccessToken) || IsJwtExpired(active.AccessToken))
            {
                RemoveAccount(active.Id);
                return GetActiveAccount();
            }

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseApiUrl}/api/auth/me");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", active.AccessToken);

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(6));
                using var response = await _httpClient.SendAsync(request, cts.Token);

                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    RemoveAccount(active.Id);
                    return GetActiveAccount();
                }

                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync(cts.Token);
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("user", out var userProp))
                    {
                        LauncherAccount fresh = ParseCapeLandAccount(userProp, active.AccessToken);
                        UpdateStoredAccount(fresh);
                        return fresh;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "RefreshActiveAccountAsync:CapeLand");
            }

            return active;
        }

        if (active.TokenExpiresAtUtc <= DateTimeOffset.UtcNow.AddMinutes(5) && !string.IsNullOrWhiteSpace(active.RefreshToken))
        {
            try
            {
                LauncherAccount refreshed = await RefreshMicrosoftAccountAsync(active, cancellationToken);
                UpdateStoredAccount(refreshed);
                return refreshed;
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "RefreshActiveAccountAsync:Microsoft");
            }
        }

        return active;
    }

    public byte[]? LoadCachedSkinBytes(string accountId) => ReadFileIfExists(GetAccountSkinPath(accountId));
    public byte[]? LoadCachedCapeBytes(string accountId) => ReadFileIfExists(GetAccountCapePath(accountId));

    public void SaveCachedSkinBytes(string accountId, byte[] pngBytes)
    {
        if (IsValidPngBytes(pngBytes))
            SaveToCache(GetAccountSkinPath(accountId), pngBytes);
    }

    public void SaveCachedCapeBytes(string accountId, byte[] pngBytes)
    {
        if (IsValidPngBytes(pngBytes))
            SaveToCache(GetAccountCapePath(accountId), pngBytes);
    }

    public async Task<(byte[]? Skin, byte[]? Cape)> RefreshAndCacheTexturesAsync(LauncherAccount account, CancellationToken cancellationToken = default)
    {
        byte[]? skin = LoadCachedSkinBytes(account.Id);
        byte[]? cape = LoadCachedCapeBytes(account.Id);

        if (account.Type == AccountType.Offline)
        {
            if (skin == null || skin.Length == 0)
            {
                skin = LoadDefaultSteveSkinBytes();
                if (skin.Length > 0)
                    SaveToCache(GetAccountSkinPath(account.Id), skin);
            }
            return (skin, cape);
        }

        long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!string.IsNullOrWhiteSpace(account.SkinUrl))
        {
            string skinUrl = account.Type == AccountType.CapeLand
                ? BuildAbsoluteUrl(account.SkinUrl, ts)
                : account.SkinUrl;

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                byte[] downloadedSkin = await _httpClient.GetByteArrayAsync(skinUrl, cts.Token);
                if (IsValidPngBytes(downloadedSkin))
                {
                    SaveToCache(GetAccountSkinPath(account.Id), downloadedSkin);
                    skin = downloadedSkin;
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "RefreshAndCacheTexturesAsync:SkinDownload");
            }
        }

        if (!string.IsNullOrWhiteSpace(account.CapeUrl))
        {
            string capeUrl = account.Type == AccountType.CapeLand
                ? BuildAbsoluteUrl(account.CapeUrl, ts)
                : account.CapeUrl;

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(10));
                byte[] downloadedCape = await _httpClient.GetByteArrayAsync(capeUrl, cts.Token);
                if (IsValidPngBytes(downloadedCape))
                {
                    SaveToCache(GetAccountCapePath(account.Id), downloadedCape);
                    cape = downloadedCape;
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "RefreshAndCacheTexturesAsync:CapeDownload");
            }
        }
        else
        {
            TryDeleteFile(GetAccountCapePath(account.Id));
            cape = null;
        }

        return (skin, cape);
    }

    public async Task<string> UpdateBioAsync(LauncherAccount account, string bio, CancellationToken cancellationToken = default)
    {
        if (account.Type != AccountType.CapeLand)
            throw new Exception("Редактирование профиля доступно только для аккаунтов CapeLand.");

        string cleanBio = bio.Replace("<", "").Replace(">", "").Trim();
        if (cleanBio.Length > 250) cleanBio = cleanBio[..250];

        string payload = JsonSerializer.Serialize(new { bio = cleanBio });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseApiUrl}/api/profile/bio");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await _httpClient.SendAsync(request, cts.Token);
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        if (!response.IsSuccessStatusCode)
            throw new Exception(ExtractError(json, response.StatusCode));

        UpdateStoredAccount(account with { Bio = cleanBio });
        return cleanBio;
    }

    public async Task<string> UploadSkinAsync(LauncherAccount account, byte[] pngBytes, CancellationToken cancellationToken = default)
    {
        ValidateSkinPng(pngBytes);

        if (account.Type == AccountType.Offline)
        {
            SaveToCache(GetAccountSkinPath(account.Id), pngBytes);
            return string.Empty;
        }

        if (account.Type != AccountType.CapeLand)
            throw new Exception("Скин лицензионного аккаунта Microsoft меняется в официальном профиле Minecraft.");

        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "skin", "skin.png");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseApiUrl}/api/profile/skin");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
        request.Content = form;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await _httpClient.SendAsync(request, cts.Token);
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        if (!response.IsSuccessStatusCode)
            throw new Exception(ExtractError(json, response.StatusCode));

        SaveToCache(GetAccountSkinPath(account.Id), pngBytes);
        using var doc = JsonDocument.Parse(json);
        string rel = doc.RootElement.TryGetProperty("skin_url", out var s) ? s.GetString() ?? "" : "";
        return string.IsNullOrEmpty(rel) ? (account.SkinUrl ?? "") : BuildAbsoluteUrl(rel, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    public async Task<string> UploadCapeAsync(LauncherAccount account, byte[] pngBytes, CancellationToken cancellationToken = default)
    {
        ValidateCapePng(pngBytes);

        if (account.Type != AccountType.CapeLand)
            throw new Exception("Загрузка плаща доступна только для аккаунтов CapeLand.");

        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "cape", "cape.png");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseApiUrl}/api/profile/cape");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", account.AccessToken);
        request.Content = form;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await _httpClient.SendAsync(request, cts.Token);
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        if (!response.IsSuccessStatusCode)
            throw new Exception(ExtractError(json, response.StatusCode));

        SaveToCache(GetAccountCapePath(account.Id), pngBytes);
        using var doc = JsonDocument.Parse(json);
        string rel = doc.RootElement.TryGetProperty("cape_url", out var c) ? c.GetString() ?? "" : "";
        return string.IsNullOrEmpty(rel) ? (account.CapeUrl ?? "") : BuildAbsoluteUrl(rel, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    public async Task<Bitmap?> FetchPlayerHeadBitmapAsync(string username, CancellationToken cancellationToken = default)
    {
        string url = $"{BaseApiUrl}/skins/{Uri.EscapeDataString(username.Trim().ToLowerInvariant())}.png";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            byte[] pngBytes = await _httpClient.GetByteArrayAsync(url, cts.Token);

            using var skinBmp = SKBitmap.Decode(pngBytes);
            if (skinBmp == null || skinBmp.Width < 64) return null;

            float s = skinBmp.Width / 64f;

            using var surface = SKSurface.Create(new SKImageInfo(32, 32));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            using var paint = new SKPaint { IsAntialias = false };
            canvas.DrawBitmap(skinBmp, new SKRect(8 * s, 8 * s, 16 * s, 16 * s), new SKRect(0, 0, 32, 32), paint);
            if (skinBmp.Height >= skinBmp.Width)
            {
                canvas.DrawBitmap(skinBmp, new SKRect(40 * s, 8 * s, 48 * s, 16 * s), new SKRect(0, 0, 32, 32), paint);
            }

            using var img = surface.Snapshot();
            using var encoded = img.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = encoded.AsStream();
            return new Bitmap(stream);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "FetchPlayerHeadBitmapAsync");
            return null;
        }
    }

    private async Task<LauncherAccount> RefreshMicrosoftAccountAsync(LauncherAccount account, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(MicrosoftClientId))
            throw new Exception("Microsoft Client ID не настроен.");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = MicrosoftClientId,
            ["refresh_token"] = account.RefreshToken!,
            ["grant_type"] = "refresh_token",
            ["scope"] = "XboxLive.signin offline_access"
        });

        using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        reqCts.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await _httpClient.PostAsync($"{MsaTenantUrl}/token", form, reqCts.Token);
        string json = await response.Content.ReadAsStringAsync(reqCts.Token);

        using var doc = JsonDocument.Parse(json);
        if (!response.IsSuccessStatusCode)
        {
            string desc = doc.RootElement.TryGetProperty("error_description", out var dp) ? dp.GetString() ?? json : json;
            throw new Exception($"Не удалось обновить токен Microsoft: {desc}");
        }

        string msaAccess = doc.RootElement.GetProperty("access_token").GetString()
            ?? throw new Exception("Microsoft не вернул access_token.");
        string? newRefresh = doc.RootElement.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : account.RefreshToken;

        return await ExchangeMsaTokenForMinecraftAsync(msaAccess, newRefresh, ct);
    }

    private async Task<LauncherAccount> ExchangeMsaTokenForMinecraftAsync(string msaAccessToken, string? msaRefreshToken, CancellationToken ct)
    {
        string xblBody = JsonSerializer.Serialize(new
        {
            Properties = new
            {
                AuthMethod = "RPS",
                SiteName = "user.auth.xboxlive.com",
                RpsTicket = $"d={msaAccessToken}"
            },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT"
        });

        using var xblReq = new HttpRequestMessage(HttpMethod.Post, "https://user.auth.xboxlive.com/user/authenticate");
        xblReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        xblReq.Content = new StringContent(xblBody, Encoding.UTF8, "application/json");

        using var xblRes = await _httpClient.SendAsync(xblReq, ct);
        string xblJson = await xblRes.Content.ReadAsStringAsync(ct);
        if (!xblRes.IsSuccessStatusCode)
            throw new Exception($"Ошибка Xbox Live ({(int)xblRes.StatusCode}).");

        string xblToken;
        string userHash;
        using (var xblDoc = JsonDocument.Parse(xblJson))
        {
            xblToken = xblDoc.RootElement.GetProperty("Token").GetString()
                ?? throw new Exception("Не получен токен Xbox Live.");
            userHash = xblDoc.RootElement.GetProperty("DisplayClaims").GetProperty("xui")[0].GetProperty("uhs").GetString()
                ?? throw new Exception("Не получен UHS Xbox Live.");
        }

        string xstsBody = JsonSerializer.Serialize(new
        {
            Properties = new
            {
                SandboxId = "RETAIL",
                UserTokens = new[] { xblToken }
            },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT"
        });

        using var xstsReq = new HttpRequestMessage(HttpMethod.Post, "https://xsts.auth.xboxlive.com/xsts/authorize");
        xstsReq.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        xstsReq.Content = new StringContent(xstsBody, Encoding.UTF8, "application/json");

        using var xstsRes = await _httpClient.SendAsync(xstsReq, ct);
        string xstsJson = await xstsRes.Content.ReadAsStringAsync(ct);
        using var xstsDoc = JsonDocument.Parse(xstsJson);

        if (!xstsRes.IsSuccessStatusCode)
        {
            long xerr = xstsDoc.RootElement.TryGetProperty("XErr", out var xp) && xp.TryGetInt64(out long xv) ? xv : 0;
            throw new Exception(DescribeXstsError(xerr, (int)xstsRes.StatusCode));
        }

        string xstsToken = xstsDoc.RootElement.GetProperty("Token").GetString()
            ?? throw new Exception("Не получен XSTS-токен.");

        string mcAuthBody = JsonSerializer.Serialize(new
        {
            identityToken = $"XBL3.0 x={userHash};{xstsToken}"
        });

        using var mcAuthReq = new HttpRequestMessage(HttpMethod.Post, "https://api.minecraftservices.com/authentication/login_with_xbox");
        mcAuthReq.Content = new StringContent(mcAuthBody, Encoding.UTF8, "application/json");

        using var mcAuthRes = await _httpClient.SendAsync(mcAuthReq, ct);
        string mcAuthJson = await mcAuthRes.Content.ReadAsStringAsync(ct);
        if (!mcAuthRes.IsSuccessStatusCode)
            throw new Exception($"Ошибка входа Minecraft Services ({(int)mcAuthRes.StatusCode}): {mcAuthJson}");

        string mcToken;
        int expiresIn;
        using (var mcAuthDoc = JsonDocument.Parse(mcAuthJson))
        {
            mcToken = mcAuthDoc.RootElement.GetProperty("access_token").GetString()
                ?? throw new Exception("Не получен токен Minecraft.");
            expiresIn = mcAuthDoc.RootElement.TryGetProperty("expires_in", out var ep) && ep.TryGetInt32(out int ev) ? ev : 86400;
        }

        using var profileReq = new HttpRequestMessage(HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        profileReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mcToken);

        using var profileRes = await _httpClient.SendAsync(profileReq, ct);
        if (profileRes.StatusCode == HttpStatusCode.NotFound)
            throw new Exception("На этом аккаунте Microsoft нет лицензии Minecraft Java Edition.");

        string profileJson = await profileRes.Content.ReadAsStringAsync(ct);
        if (!profileRes.IsSuccessStatusCode)
            throw new Exception($"Не удалось получить профиль Minecraft ({(int)profileRes.StatusCode}).");

        using var profileDoc = JsonDocument.Parse(profileJson);
        var pRoot = profileDoc.RootElement;
        string uuid = pRoot.GetProperty("id").GetString() ?? throw new Exception("Не получен UUID профиля.");
        string username = pRoot.GetProperty("name").GetString() ?? "Player";

        string? skinUrl = null;
        if (pRoot.TryGetProperty("skins", out var skinsProp) && skinsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in skinsProp.EnumerateArray())
            {
                string? state = s.TryGetProperty("state", out var st) ? st.GetString() : null;
                string? url = s.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (!string.IsNullOrWhiteSpace(url) && (skinUrl == null || string.Equals(state, "ACTIVE", StringComparison.OrdinalIgnoreCase)))
                    skinUrl = url;
            }
        }

        string? capeUrl = null;
        if (pRoot.TryGetProperty("capes", out var capesProp) && capesProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in capesProp.EnumerateArray())
            {
                string? state = c.TryGetProperty("state", out var st) ? st.GetString() : null;
                string? url = c.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (!string.IsNullOrWhiteSpace(url) && string.Equals(state, "ACTIVE", StringComparison.OrdinalIgnoreCase))
                    capeUrl = url;
            }
        }

        return new LauncherAccount
        {
            Id = $"microsoft:{uuid.ToLowerInvariant()}",
            Type = AccountType.Microsoft,
            Username = username,
            Uuid = uuid,
            AccessToken = mcToken,
            RefreshToken = msaRefreshToken,
            TokenExpiresAtUtc = DateTimeOffset.UtcNow.AddSeconds(expiresIn),
            Rank = "Лицензия Microsoft",
            SkinUrl = skinUrl,
            CapeUrl = capeUrl
        };
    }

    private static string DescribeXstsError(long xerr, int statusCode) => xerr switch
    {
        2148916233 => "У этого аккаунта Microsoft ещё не создан профиль Xbox. Создайте его на xbox.com.",
        2148916235 => "Сервис Xbox Live недоступен в регионе этого аккаунта.",
        2148916236 or 2148916237 => "Требуется подтверждение возраста в аккаунте Xbox.",
        2148916238 => "Детский аккаунт Xbox. Добавьте его в семейную группу на xbox.com.",
        _ => $"Ошибка авторизации Xbox XSTS (код {statusCode}, XErr {xerr})."
    };

    public static void ValidateSkinPng(byte[] bytes)
    {
        if (bytes.Length > 512 * 1024)
            throw new Exception("Файл скина слишком большой (максимум 512 КБ).");

        var (w, h) = ReadPngSize(bytes);
        if (w != 64 || (h != 64 && h != 32))
            throw new Exception($"Неверный размер ({w}x{h}). Скин должен быть строго 64x64 или 64x32!");
    }

    public static void ValidateCapePng(byte[] bytes)
    {
        if (bytes.Length > 512 * 1024)
            throw new Exception("Файл плаща слишком большой (максимум 512 КБ).");

        var (w, h) = ReadPngSize(bytes);
        if (!((w == 64 && h == 32) || (w == 128 && h == 64)))
            throw new Exception($"Неверный размер ({w}x{h}). Плащ должен быть 64x32 или 128x64!");
    }

    private static (int W, int H) ReadPngSize(byte[] bytes)
    {
        if (!IsValidPngBytes(bytes))
            throw new Exception("Файл должен быть корректным PNG-изображением.");
        int w = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
        int h = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
        return (w, h);
    }

    private static bool IsValidPngBytes(byte[] bytes) =>
        bytes.Length >= 24 &&
        bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
        bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A;

    private static string ExtractError(string json, HttpStatusCode code)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err))
                return err.GetString() ?? $"Ошибка {(int)code}";
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ExtractError");
        }
        return $"Ошибка сервера ({(int)code})";
    }

    private string GetAccountCacheDir(string accountId)
    {
        string safe = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(accountId))).ToLowerInvariant()[..16];
        return Path.Combine(_accountsCacheDir, safe);
    }

    private string GetAccountSkinPath(string accountId) => Path.Combine(GetAccountCacheDir(accountId), "skin.png");
    private string GetAccountCapePath(string accountId) => Path.Combine(GetAccountCacheDir(accountId), "cape.png");

    private void SaveToCache(string path, byte[] data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "SaveToCache");
        }
    }

    public static byte[] LoadDefaultSteveSkinBytes()
    {
        try
        {
            var uri = new Uri("avares://CapeLandLauncher/Assets/steve.png");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "LoadDefaultSteveSkinBytes");
        }

        return Array.Empty<byte>();
    }

    private static byte[]? ReadFileIfExists(string path)
    {
        try { return File.Exists(path) ? File.ReadAllBytes(path) : null; }
        catch (Exception ex)
        {
            Log.Catch(ex, "ReadFileIfExists");
            return null;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Catch(ex, "TryDeleteFile"); }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (Exception ex) { Log.Catch(ex, "TryDeleteDirectory"); }
    }

    private static bool IsJwtExpired(string token)
    {
        try
        {
            string[] parts = token.Split('.');
            if (parts.Length != 3) return true;
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            switch (payload.Length % 4)
            {
                case 2: payload += "=="; break;
                case 3: payload += "="; break;
            }
            byte[] bytes = Convert.FromBase64String(payload);
            using var doc = JsonDocument.Parse(bytes);
            if (doc.RootElement.TryGetProperty("exp", out var expProp))
                return DateTimeOffset.UtcNow.ToUnixTimeSeconds() >= expProp.GetInt64();
            return false;
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "IsJwtExpired");
            return true;
        }
    }

    private static LauncherAccount ParseCapeLandAccount(JsonElement userObj, string token)
    {
        int id = userObj.TryGetProperty("id", out var idProp) ? idProp.GetInt32() : 0;
        string username = userObj.GetProperty("username").GetString() ?? "Player";
        string email = userObj.TryGetProperty("email", out var emProp) ? emProp.GetString() ?? "" : "";
        string rank = userObj.TryGetProperty("rank", out var rProp) ? rProp.GetString() ?? "Игрок" : "Игрок";
        string bio = userObj.TryGetProperty("bio", out var bProp) ? bProp.GetString() ?? "" : "";

        long ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string skinRel = userObj.TryGetProperty("skin_url", out var sProp) && sProp.ValueKind == JsonValueKind.String
            ? sProp.GetString() ?? $"/skins/{Uri.EscapeDataString(username.ToLowerInvariant())}.png"
            : $"/skins/{Uri.EscapeDataString(username.ToLowerInvariant())}.png";

        string? capeRel = userObj.TryGetProperty("cape_url", out var cProp) && cProp.ValueKind == JsonValueKind.String
            ? cProp.GetString()
            : null;

        return new LauncherAccount
        {
            Id = id > 0 ? $"capeland:{id}" : $"capeland:{username.ToLowerInvariant()}",
            Type = AccountType.CapeLand,
            Username = username,
            Uuid = CreateOfflineUuid(username),
            AccessToken = token,
            CapeLandUserId = id,
            Email = email,
            Rank = rank,
            Bio = bio,
            SkinUrl = BuildAbsoluteUrl(skinRel, ts),
            CapeUrl = !string.IsNullOrWhiteSpace(capeRel) ? BuildAbsoluteUrl(capeRel, ts) : null
        };
    }

    public static string BuildAbsoluteUrl(string pathOrUrl, long cacheBuster)
    {
        string full = pathOrUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? pathOrUrl
            : $"{BaseApiUrl}{(pathOrUrl.StartsWith('/') ? "" : "/")}{pathOrUrl}";

        if (full.Contains("?t=", StringComparison.Ordinal) || full.Contains("&t=", StringComparison.Ordinal))
            return full;

        return full.Contains('?') ? $"{full}&t={cacheBuster}" : $"{full}?t={cacheBuster}";
    }

    private static string CreateOfflineUuid(string username)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes($"OfflinePlayer:{username}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);

        string hex = Convert.ToHexString(hash).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    private static void UpsertAccountLocked(AccountStoreData store, LauncherAccount account, bool setAsActive)
    {
        int idx = store.Accounts.FindIndex(a => string.Equals(a.Id, account.Id, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
            store.Accounts[idx] = account;
        else
            store.Accounts.Add(account);

        if (setAsActive || string.IsNullOrWhiteSpace(store.ActiveAccountId))
            store.ActiveAccountId = account.Id;
    }

    private AccountStoreData EnsureStoreLoaded()
    {
        if (_store != null) return _store;

        _store = LoadEncryptedStore() ?? MigrateLegacySession() ?? new AccountStoreData();
        return _store;
    }

    private AccountStoreData? MigrateLegacySession()
    {
        try
        {
            if (!File.Exists(_legacySessionFilePath)) return null;
            byte[]? plainBytes = DecryptProtectedBytes(File.ReadAllBytes(_legacySessionFilePath), Path.GetDirectoryName(_legacySessionFilePath)!);
            if (plainBytes == null) return null;

            using var doc = JsonDocument.Parse(plainBytes);
            var root = doc.RootElement;
            string token = root.TryGetProperty("Token", out var tp) ? tp.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(token)) return null;

            int id = root.TryGetProperty("Id", out var idp) ? idp.GetInt32() : 0;
            string username = root.TryGetProperty("Username", out var up) ? up.GetString() ?? "Player" : "Player";
            string email = root.TryGetProperty("Email", out var ep) ? ep.GetString() ?? "" : "";
            string rank = root.TryGetProperty("Rank", out var rp) ? rp.GetString() ?? "Игрок" : "Игрок";
            string bio = root.TryGetProperty("Bio", out var bp) ? bp.GetString() ?? "" : "";
            string? skinUrl = root.TryGetProperty("SkinUrl", out var sp) ? sp.GetString() : null;
            string? capeUrl = root.TryGetProperty("CapeUrl", out var cp) ? cp.GetString() : null;

            var migrated = new LauncherAccount
            {
                Id = id > 0 ? $"capeland:{id}" : $"capeland:{username.ToLowerInvariant()}",
                Type = AccountType.CapeLand,
                Username = username,
                Uuid = CreateOfflineUuid(username),
                AccessToken = token,
                CapeLandUserId = id,
                Email = email,
                Rank = rank,
                Bio = bio,
                SkinUrl = skinUrl,
                CapeUrl = capeUrl
            };

            var store = new AccountStoreData
            {
                ActiveAccountId = migrated.Id,
                Accounts = new List<LauncherAccount> { migrated }
            };

            string oldSkin = Path.Combine(_cacheRootDir, "skin.png");
            string oldCape = Path.Combine(_cacheRootDir, "cape.png");
            if (File.Exists(oldSkin))
            {
                SaveToCache(GetAccountSkinPath(migrated.Id), File.ReadAllBytes(oldSkin));
                TryDeleteFile(oldSkin);
            }
            if (File.Exists(oldCape))
            {
                SaveToCache(GetAccountCapePath(migrated.Id), File.ReadAllBytes(oldCape));
                TryDeleteFile(oldCape);
            }

            SaveEncryptedStore(store);
            TryDeleteFile(_legacySessionFilePath);
            return store;
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "MigrateLegacySession");
            return null;
        }
    }

    private static byte[] DeriveDeviceKey()
    {
        string material = $"{Environment.MachineName}|{Environment.UserName}|CapeLand_Session_v2";
        return SHA256.HashData(Encoding.UTF8.GetBytes(material));
    }

    private byte[] GetOrCreateFallbackKey(string sessionDir)
    {
        string fallbackKeyPath = Path.Combine(sessionDir, "session.key");
        if (File.Exists(fallbackKeyPath))
        {
            try { return File.ReadAllBytes(fallbackKeyPath); }
            catch (Exception ex) { Log.Catch(ex, "GetOrCreateFallbackKey:ReadExisting"); }
        }

        byte[] newKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            Directory.CreateDirectory(sessionDir);
            File.WriteAllBytes(fallbackKeyPath, newKey);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(fallbackKeyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "GetOrCreateFallbackKey:WriteNew");
        }
        return newKey;
    }

    private byte[] GetDecryptionKey(string sessionDir)
    {
        byte[] deviceKey = DeriveDeviceKey();
        byte[] fallbackKey = GetOrCreateFallbackKey(sessionDir);

        byte[] combined = new byte[64];
        Buffer.BlockCopy(deviceKey, 0, combined, 0, 32);
        Buffer.BlockCopy(fallbackKey, 0, combined, 32, 32);
        return SHA256.HashData(combined);
    }

    private byte[]? DecryptProtectedBytes(byte[] data, string sessionDir)
    {
        if (data.Length <= 28) return null;

        byte[] nonce = data[..12];
        byte[] tag = data[12..28];
        byte[] cipherBytes = data[28..];
        byte[] plainBytes = new byte[cipherBytes.Length];

        byte[] key = GetDecryptionKey(sessionDir);
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipherBytes, tag, plainBytes);
            return plainBytes;
        }
        catch
        {
            using var aesOld = new AesGcm(DeriveDeviceKey(), 16);
            aesOld.Decrypt(nonce, cipherBytes, tag, plainBytes);
            return plainBytes;
        }
    }

    private void SaveEncryptedStore(AccountStoreData store)
    {
        try
        {
            string sessionDir = Path.GetDirectoryName(_storeFilePath)!;
            Directory.CreateDirectory(sessionDir);
            string json = JsonSerializer.Serialize(store, StoreJsonOptions);
            byte[] plainBytes = Encoding.UTF8.GetBytes(json);
            byte[] nonce = new byte[12];
            RandomNumberGenerator.Fill(nonce);
            byte[] tag = new byte[16];
            byte[] cipherBytes = new byte[plainBytes.Length];

            byte[] key = GetDecryptionKey(sessionDir);
            using (var aes = new AesGcm(key, 16))
                aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

            byte[] finalData = new byte[28 + cipherBytes.Length];
            Buffer.BlockCopy(nonce, 0, finalData, 0, 12);
            Buffer.BlockCopy(tag, 0, finalData, 12, 16);
            Buffer.BlockCopy(cipherBytes, 0, finalData, 28, cipherBytes.Length);

            string tmp = _storeFilePath + ".tmp";
            File.WriteAllBytes(tmp, finalData);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            File.Move(tmp, _storeFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "SaveEncryptedStore");
        }
    }

    private AccountStoreData? LoadEncryptedStore()
    {
        try
        {
            if (!File.Exists(_storeFilePath)) return null;
            byte[] data = File.ReadAllBytes(_storeFilePath);
            byte[]? plainBytes = DecryptProtectedBytes(data, Path.GetDirectoryName(_storeFilePath)!);
            if (plainBytes == null) return null;

            AccountStoreData? store = JsonSerializer.Deserialize<AccountStoreData>(Encoding.UTF8.GetString(plainBytes));
            if (store != null)
                store.Accounts ??= new List<LauncherAccount>();
            return store;
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "LoadEncryptedStore");
            return null;
        }
    }
}