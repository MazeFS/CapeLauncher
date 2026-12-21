#nullable enable
using Avalonia.Media.Imaging;
using SkiaSharp;
using System;
using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public sealed record UserProfile(
    int Id,
    string Username,
    string Email,
    string Rank,
    string Bio,
    string SkinUrl,
    string? CapeUrl,
    string Token
);

public sealed class AuthService : IAuthService
{
    private const string BaseApiUrl = "https://capeland.ru";
    private readonly HttpClient _httpClient;
    private readonly string _sessionFilePath;
    private readonly string _cacheDir;
    private readonly string _cachedSkinPath;
    private readonly string _cachedCapePath;

    public AuthService(string gamePath)
    {
        _sessionFilePath = Path.Combine(gamePath, "auth_session.dat");
        _cacheDir = Path.Combine(gamePath, "cache");
        _cachedSkinPath = Path.Combine(_cacheDir, "skin.png");
        _cachedCapePath = Path.Combine(_cacheDir, "cape.png");
        _httpClient = HttpClientPool.Shared;
    }

    public async Task<UserProfile> LoginAsync(string login, string password)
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
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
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

                var profile = ParseUserProfile(root.GetProperty("user"), token);
                SaveEncryptedSession(profile);
                return profile;
            }
        }
        catch (OperationCanceledException)
        {
            throw new Exception("Сервер capeland.ru не ответил вовремя. Проверьте интернет.");
        }
        catch (HttpRequestException)
        {
            throw new Exception("Не удалось подключиться к capeland.ru. Проверьте интернет.");
        }
    }

    public async Task<UserProfile?> TryRestoreSessionAsync()
    {
        var cached = LoadEncryptedSession();
        if (cached == null || string.IsNullOrWhiteSpace(cached.Token))
            return null;

        if (IsJwtExpired(cached.Token))
        {
            Logout();
            return null;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{BaseApiUrl}/api/auth/me");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cached.Token);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            using var response = await _httpClient.SendAsync(request, cts.Token);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Logout();
                return null;
            }

            if (response.IsSuccessStatusCode)
            {
                string json = await response.Content.ReadAsStringAsync(cts.Token);
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("user", out var userProp))
                {
                    var fresh = ParseUserProfile(userProp, cached.Token);
                    SaveEncryptedSession(fresh);
                    return fresh;
                }
            }

            return cached;
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "TryRestoreSessionAsync");
            return cached;
        }
    }

    public byte[]? LoadCachedSkinBytes() => ReadFileIfExists(_cachedSkinPath);
    public byte[]? LoadCachedCapeBytes() => ReadFileIfExists(_cachedCapePath);

    public void SaveCachedSkinBytes(byte[] pngBytes)
    {
        if (IsValidPngBytes(pngBytes))
            SaveToCache(_cachedSkinPath, pngBytes);
    }

    public void SaveCachedCapeBytes(byte[] pngBytes)
    {
        if (IsValidPngBytes(pngBytes))
            SaveToCache(_cachedCapePath, pngBytes);
    }

    public async Task<(byte[]? Skin, byte[]? Cape)> RefreshAndCacheTexturesAsync(UserProfile profile)
    {
        byte[]? skin = LoadCachedSkinBytes();
        byte[]? cape = LoadCachedCapeBytes();

        string skinUrl = BuildAbsoluteUrl(profile.SkinUrl, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            byte[] downloadedSkin = await _httpClient.GetByteArrayAsync(skinUrl, cts.Token);
            if (IsValidPngBytes(downloadedSkin))
            {
                SaveToCache(_cachedSkinPath, downloadedSkin);
                skin = downloadedSkin;
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "RefreshAndCacheTexturesAsync:SkinDownload");
        }

        if (!string.IsNullOrWhiteSpace(profile.CapeUrl))
        {
            string capeUrl = BuildAbsoluteUrl(profile.CapeUrl, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                byte[] downloadedCape = await _httpClient.GetByteArrayAsync(capeUrl, cts.Token);
                if (IsValidPngBytes(downloadedCape))
                {
                    SaveToCache(_cachedCapePath, downloadedCape);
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
            TryDeleteFile(_cachedCapePath);
            cape = null;
        }

        return (skin, cape);
    }

    public async Task<string> UpdateBioAsync(UserProfile profile, string bio)
    {
        string cleanBio = bio.Replace("<", "").Replace(">", "").Trim();
        if (cleanBio.Length > 250) cleanBio = cleanBio[..250];

        string payload = JsonSerializer.Serialize(new { bio = cleanBio });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseApiUrl}/api/profile/bio");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profile.Token);
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var response = await _httpClient.SendAsync(request, cts.Token);
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        if (!response.IsSuccessStatusCode)
            throw new Exception(ExtractError(json, response.StatusCode));

        var updated = profile with { Bio = cleanBio };
        SaveEncryptedSession(updated);
        return cleanBio;
    }

    public async Task<string> UploadSkinAsync(UserProfile profile, byte[] pngBytes)
    {
        ValidateSkinPng(pngBytes);

        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "skin", "skin.png");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseApiUrl}/api/profile/skin");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profile.Token);
        request.Content = form;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await _httpClient.SendAsync(request, cts.Token);
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        if (!response.IsSuccessStatusCode)
            throw new Exception(ExtractError(json, response.StatusCode));

        SaveToCache(_cachedSkinPath, pngBytes);
        using var doc = JsonDocument.Parse(json);
        string rel = doc.RootElement.TryGetProperty("skin_url", out var s) ? s.GetString() ?? "" : "";
        return string.IsNullOrEmpty(rel) ? profile.SkinUrl : BuildAbsoluteUrl(rel, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    public async Task<string> UploadCapeAsync(UserProfile profile, byte[] pngBytes)
    {
        ValidateCapePng(pngBytes);

        using var form = new MultipartFormDataContent();
        using var fileContent = new ByteArrayContent(pngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "cape", "cape.png");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{BaseApiUrl}/api/profile/cape");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", profile.Token);
        request.Content = form;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await _httpClient.SendAsync(request, cts.Token);
        string json = await response.Content.ReadAsStringAsync(cts.Token);

        if (!response.IsSuccessStatusCode)
            throw new Exception(ExtractError(json, response.StatusCode));

        SaveToCache(_cachedCapePath, pngBytes);
        using var doc = JsonDocument.Parse(json);
        string rel = doc.RootElement.TryGetProperty("cape_url", out var c) ? c.GetString() ?? "" : "";
        return string.IsNullOrEmpty(rel) ? (profile.CapeUrl ?? "") : BuildAbsoluteUrl(rel, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    public async Task<Bitmap?> FetchPlayerHeadBitmapAsync(string username)
    {
        string url = $"{BaseApiUrl}/skins/{Uri.EscapeDataString(username.Trim().ToLowerInvariant())}.png";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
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

    public void Logout()
    {
        TryDeleteFile(_sessionFilePath);
        TryDeleteFile(_cachedSkinPath);
        TryDeleteFile(_cachedCapePath);
    }

    public void UpdateStoredProfile(UserProfile profile) => SaveEncryptedSession(profile);

    private void SaveToCache(string path, byte[] data)
    {
        try
        {
            Directory.CreateDirectory(_cacheDir);
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "SaveToCache");
        }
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
        catch (Exception ex)
        {
            Log.Catch(ex, "TryDeleteFile");
        }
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

    private static UserProfile ParseUserProfile(JsonElement userObj, string token)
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

        return new UserProfile(
            id, username, email, rank, bio,
            BuildAbsoluteUrl(skinRel, ts),
            !string.IsNullOrWhiteSpace(capeRel) ? BuildAbsoluteUrl(capeRel, ts) : null,
            token);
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

    private void SaveEncryptedSession(UserProfile profile)
    {
        try
        {
            string sessionDir = Path.GetDirectoryName(_sessionFilePath)!;
            Directory.CreateDirectory(sessionDir);
            string json = JsonSerializer.Serialize(profile);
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

            string tmp = _sessionFilePath + ".tmp";
            File.WriteAllBytes(tmp, finalData);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            File.Move(tmp, _sessionFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "SaveEncryptedSession");
        }
    }

    private UserProfile? LoadEncryptedSession()
    {
        try
        {
            if (!File.Exists(_sessionFilePath)) return null;
            byte[] data = File.ReadAllBytes(_sessionFilePath);
            if (data.Length <= 28) return null;

            byte[] nonce = data[..12];
            byte[] tag = data[12..28];
            byte[] cipherBytes = data[28..];
            byte[] plainBytes = new byte[cipherBytes.Length];

            string sessionDir = Path.GetDirectoryName(_sessionFilePath)!;
            byte[] key = GetDecryptionKey(sessionDir);
            bool migrated = false;

            try
            {
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipherBytes, tag, plainBytes);
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "LoadEncryptedSession:DecryptFallback");
                using var aesOld = new AesGcm(DeriveDeviceKey(), 16);
                aesOld.Decrypt(nonce, cipherBytes, tag, plainBytes);
                migrated = true;
            }

            var profile = JsonSerializer.Deserialize<UserProfile>(Encoding.UTF8.GetString(plainBytes));
            if (profile != null && migrated)
                SaveEncryptedSession(profile);

            return profile;
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "LoadEncryptedSession");
            return null;
        }
    }
}