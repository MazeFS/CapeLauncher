using CapeLandLauncher.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public sealed record McVersionEntry(
    string Id,
    string Type,
    string Url,
    DateTimeOffset ReleaseTime
);

public sealed record LoaderVersionEntry(
    string Version,
    bool IsRecommended
);

public sealed record InstalledVersionInfo(
    string VersionId,
    string VanillaVersionId,
    string MainClass,
    int RequiredJavaMajor
);

public sealed class VersionManifestService : IVersionManifestService
{
    private readonly string _sharedPath;
    private readonly string _cachePath;
    private readonly HttpClient _httpClient;

    private sealed record VersionCacheSnapshot(List<McVersionEntry> Versions, DateTimeOffset CachedAt);
    private volatile VersionCacheSnapshot? _memoryVersionsCache;

    private static readonly string[] ManifestUrls =
    {
        "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json",
        "https://launchermeta.mojang.com/mc/game/version_manifest_v2.json",
        "https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json"
    };

    public VersionManifestService(string sharedPath)
    {
        _sharedPath = Path.GetFullPath(sharedPath);
        _cachePath = Path.Combine(_sharedPath, "cache");
        Directory.CreateDirectory(_cachePath);
        _httpClient = HttpClientPool.Downloads;
    }

    public async Task<List<McVersionEntry>> GetMinecraftVersionsAsync(
        bool releasesOnly = true,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        VersionCacheSnapshot? snapshot = _memoryVersionsCache;
        if (!forceRefresh && snapshot != null &&
            DateTimeOffset.UtcNow - snapshot.CachedAt < TimeSpan.FromMinutes(30))
        {
            return FilterVersions(snapshot.Versions, releasesOnly);
        }

        string diskCacheFile = Path.Combine(_cachePath, "version_manifest_v2.json");
        if (!forceRefresh && File.Exists(diskCacheFile))
        {
            DateTime writeTime = File.GetLastWriteTimeUtc(diskCacheFile);
            if (DateTime.UtcNow - writeTime < TimeSpan.FromMinutes(30))
            {
                try
                {
                    string cachedJson = await File.ReadAllTextAsync(diskCacheFile, cancellationToken);
                    List<McVersionEntry> parsed = ParseManifestVersions(cachedJson);
                    if (parsed.Count > 0)
                    {
                        _memoryVersionsCache = new VersionCacheSnapshot(parsed, DateTimeOffset.UtcNow);
                        return FilterVersions(parsed, releasesOnly);
                    }
                }
                catch (Exception ex)
                {
                    Log.Catch(ex, "GetMinecraftVersionsAsync:DiskCache");
                }
            }
        }

        try
        {
            string json = await GetStringWithFallbackAsync(ManifestUrls, cancellationToken);
            List<McVersionEntry> parsed = ParseManifestVersions(json);
            if (parsed.Count > 0)
            {
                _memoryVersionsCache = new VersionCacheSnapshot(parsed, DateTimeOffset.UtcNow);
                await WriteAllTextAtomicAsync(diskCacheFile, json, cancellationToken);
                return FilterVersions(parsed, releasesOnly);
            }
        }
        catch when (File.Exists(diskCacheFile))
        {
            string staleJson = await File.ReadAllTextAsync(diskCacheFile, cancellationToken);
            List<McVersionEntry> parsed = ParseManifestVersions(staleJson);
            if (parsed.Count > 0)
            {
                _memoryVersionsCache = new VersionCacheSnapshot(parsed, DateTimeOffset.UtcNow);
                return FilterVersions(parsed, releasesOnly);
            }
        }

        return new List<McVersionEntry>();
    }

    private static List<McVersionEntry> FilterVersions(List<McVersionEntry> all, bool releasesOnly)
    {
        return releasesOnly
            ? all.Where(v => string.Equals(v.Type, "release", StringComparison.OrdinalIgnoreCase)).ToList()
            : all.ToList();
    }

    private static List<McVersionEntry> ParseManifestVersions(string json)
    {
        var result = new List<McVersionEntry>(1024);
        using var doc = JsonDocument.Parse(json);

        if (!doc.RootElement.TryGetProperty("versions", out var versionsProp) ||
            versionsProp.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in versionsProp.EnumerateArray())
        {
            string? id = item.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
            string? type = item.TryGetProperty("type", out var typeProp) ? typeProp.GetString() : null;
            string? url = item.TryGetProperty("url", out var urlProp) ? urlProp.GetString() : null;

            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(url))
                continue;

            DateTimeOffset releaseTime = item.TryGetProperty("releaseTime", out var rtProp) &&
                                         rtProp.TryGetDateTimeOffset(out var dt)
                ? dt
                : DateTimeOffset.MinValue;

            result.Add(new McVersionEntry(id, type, url, releaseTime));
        }

        return result;
    }

    public async Task<List<LoaderVersionEntry>> GetLoaderVersionsAsync(
        ModLoaderType loaderType,
        string mcVersion,
        CancellationToken cancellationToken = default)
    {
        if (loaderType == ModLoaderType.Vanilla)
            return new List<LoaderVersionEntry>();

        string encVer = Uri.EscapeDataString(mcVersion);

        if (loaderType == ModLoaderType.Fabric)
        {
            return await FetchMetaLoaderAsync(
                new[]
                {
                    $"https://meta.fabricmc.net/v2/versions/loader/{encVer}",
                    $"https://bmclapi2.bangbang93.com/fabric-meta/v2/versions/loader/{encVer}"
                },
                cancellationToken);
        }

        if (loaderType == ModLoaderType.Quilt)
        {
            return await FetchMetaLoaderAsync(
                new[]
                {
                    $"https://meta.quiltmc.org/v3/versions/loader/{encVer}",
                    $"https://bmclapi2.bangbang93.com/quilt-meta/v3/versions/loader/{encVer}"
                },
                cancellationToken);
        }

        if (loaderType == ModLoaderType.NeoForge)
        {
            return await FetchNeoForgeVersionsAsync(mcVersion, cancellationToken);
        }

        if (loaderType == ModLoaderType.Forge)
        {
            return await FetchForgeVersionsAsync(mcVersion, cancellationToken);
        }

        return new List<LoaderVersionEntry>();
    }

    private async Task<List<LoaderVersionEntry>> FetchMetaLoaderAsync(string[] urls, CancellationToken ct)
    {
        string json = await GetStringWithFallbackAsync(urls, ct);
        using var doc = JsonDocument.Parse(json);
        var result = new List<LoaderVersionEntry>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return result;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("loader", out var loaderProp)) continue;
            string? ver = loaderProp.TryGetProperty("version", out var vProp) ? vProp.GetString() : null;
            bool stable = loaderProp.TryGetProperty("stable", out var sProp) && sProp.GetBoolean();
            if (!string.IsNullOrWhiteSpace(ver))
                result.Add(new LoaderVersionEntry(ver, stable));
        }

        return result;
    }

    private async Task<List<LoaderVersionEntry>> FetchNeoForgeVersionsAsync(string mcVersion, CancellationToken ct)
    {
        try
        {
            string json = await GetStringWithTimeoutAsync(
                "https://maven.neoforged.net/api/maven/versions/releases/net/neoforged/neoforge",
                ct);

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("versions", out var versProp) &&
                versProp.ValueKind == JsonValueKind.Array)
            {
                string? prefix = ComputeNeoForgePrefix(mcVersion);
                var list = new List<LoaderVersionEntry>();
                foreach (var v in versProp.EnumerateArray())
                {
                    string? s = v.GetString();
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    if (prefix == null || s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        bool stable = !s.Contains("beta", StringComparison.OrdinalIgnoreCase) &&
                                      !s.Contains("alpha", StringComparison.OrdinalIgnoreCase);
                        list.Add(new LoaderVersionEntry(s, stable));
                    }
                }
                if (list.Count > 0)
                {
                    list.Reverse();
                    return list;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "FetchNeoForgeVersionsAsync:Primary");
        }

        var result = new List<LoaderVersionEntry>();
        try
        {
            string json = await GetStringWithTimeoutAsync(
                $"https://bmclapi2.bangbang93.com/neoforge/list/{Uri.EscapeDataString(mcVersion)}",
                ct);

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    string? ver = item.TryGetProperty("version", out var vp) ? vp.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(ver))
                    {
                        bool stable = !ver.Contains("beta", StringComparison.OrdinalIgnoreCase) &&
                                      !ver.Contains("alpha", StringComparison.OrdinalIgnoreCase);
                        result.Add(new LoaderVersionEntry(ver, stable));
                    }
                }
                result.Reverse();
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "FetchNeoForgeVersionsAsync:Fallback");
        }

        return result;
    }

    private static string? ComputeNeoForgePrefix(string mcVersion)
    {
        if (string.Equals(mcVersion, "1.20.1", StringComparison.OrdinalIgnoreCase))
            return "47.";

        string[] parts = mcVersion.Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[0], out int first))
        {
            if (first == 1 && int.TryParse(parts[1], out int minor))
            {
                string patch = parts.Length >= 3 ? parts[2] : "0";
                return $"{minor}.{patch}.";
            }
            if (first >= 26)
            {
                string minorStr = parts[1];
                return $"{first}.{minorStr}.";
            }
        }

        return null;
    }

    private async Task<List<LoaderVersionEntry>> FetchForgeVersionsAsync(string mcVersion, CancellationToken ct)
    {
        var result = new List<LoaderVersionEntry>();
        try
        {
            string promoJson = await GetStringWithTimeoutAsync(
                "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json",
                ct);
            using var doc = JsonDocument.Parse(promoJson);
            if (doc.RootElement.TryGetProperty("promos", out var promos))
            {
                string? rec = promos.TryGetProperty($"{mcVersion}-recommended", out var rp) ? rp.GetString() : null;
                string? lat = promos.TryGetProperty($"{mcVersion}-latest", out var lp) ? lp.GetString() : null;

                if (!string.IsNullOrWhiteSpace(rec))
                    result.Add(new LoaderVersionEntry(rec, true));
                if (!string.IsNullOrWhiteSpace(lat) && !string.Equals(lat, rec, StringComparison.OrdinalIgnoreCase))
                    result.Add(new LoaderVersionEntry(lat, false));
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "FetchForgeVersionsAsync:Promos");
        }

        if (result.Count > 0) return result;

        try
        {
            string json = await GetStringWithTimeoutAsync(
                $"https://bmclapi2.bangbang93.com/forge/minecraft/{Uri.EscapeDataString(mcVersion)}",
                ct);

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    string? ver = item.TryGetProperty("version", out var vp) ? vp.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(ver))
                        result.Add(new LoaderVersionEntry(ver, false));
                }
                result.Reverse();
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "FetchForgeVersionsAsync:Fallback");
        }

        return result;
    }

    public async Task<InstalledVersionInfo> InstallVersionAsync(
        McVersionEntry mcVersion,
        ModLoaderType loaderType = ModLoaderType.Vanilla,
        string? loaderVersion = null,
        Func<int, IProgress<(double Percent, string Status)>?, CancellationToken, Task<string>>? ensureJavaCallback = null,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default,
        bool verifyChecksums = false)
    {
        string versionsDir = Path.Combine(_sharedPath, "versions");
        string librariesDir = Path.Combine(_sharedPath, "libraries");
        string assetsDir = Path.Combine(_sharedPath, "assets");

        progress?.Report((5, $"Загрузка манифеста {mcVersion.Id}..."));

        string vanillaJsonDir = Path.Combine(versionsDir, mcVersion.Id);
        string vanillaJsonPath = Path.Combine(vanillaJsonDir, $"{mcVersion.Id}.json");
        Directory.CreateDirectory(vanillaJsonDir);

        string? vanillaJsonContent = await TryReadValidJsonAsync(vanillaJsonPath, cancellationToken);
        if (vanillaJsonContent == null)
        {
            vanillaJsonContent = await GetStringWithFallbackAsync(BuildMojangMirrors(mcVersion.Url), cancellationToken);
            await WriteAllTextAtomicAsync(vanillaJsonPath, vanillaJsonContent, cancellationToken);
        }

        using var vanillaDoc = JsonDocument.Parse(vanillaJsonContent);
        var root = vanillaDoc.RootElement;

        int requiredJava = InferJavaMajor(mcVersion.Id);
        if (root.TryGetProperty("javaVersion", out var jvProp) &&
            jvProp.TryGetProperty("majorVersion", out var mvProp) &&
            mvProp.TryGetInt32(out int parsedJava) && parsedJava >= 8)
        {
            requiredJava = parsedJava;
        }

        string vanillaMainClass = root.TryGetProperty("mainClass", out var mcProp) && mcProp.ValueKind == JsonValueKind.String
            ? mcProp.GetString() ?? "net.minecraft.client.main.Main"
            : "net.minecraft.client.main.Main";

        if (root.TryGetProperty("downloads", out var downloadsProp) &&
            downloadsProp.TryGetProperty("client", out var clientProp))
        {
            string? clientUrl = clientProp.TryGetProperty("url", out var cu) ? cu.GetString() : null;
            string? clientSha1 = clientProp.TryGetProperty("sha1", out var cs) ? cs.GetString() : null;
            long clientSize = clientProp.TryGetProperty("size", out var csz) ? csz.GetInt64() : -1;

            if (!string.IsNullOrWhiteSpace(clientUrl))
            {
                string clientJarPath = Path.Combine(vanillaJsonDir, $"{mcVersion.Id}.jar");
                if (!IsValidFile(clientJarPath, clientSize, clientSha1, verifyChecksums, verifyChecksums))
                {
                    progress?.Report((15, $"Скачивание клиента {mcVersion.Id}..."));
                    await DownloadWithFallbackAsync(BuildMojangMirrors(clientUrl), clientJarPath, clientSha1, cancellationToken);
                }
            }
        }

        var downloadQueue = new List<(string[] Urls, string DestPath, long Size, string? Sha1)>();
        CollectMojangLibraries(root, librariesDir, downloadQueue);

        string finalVersionId = mcVersion.Id;
        string finalMainClass = vanillaMainClass;

        if ((loaderType == ModLoaderType.Fabric || loaderType == ModLoaderType.Quilt) &&
            !string.IsNullOrWhiteSpace(loaderVersion))
        {
            string loaderLabel = loaderType == ModLoaderType.Quilt ? "Quilt" : "Fabric";
            string expectedId = $"{loaderLabel.ToLowerInvariant()}-loader-{loaderVersion}-{mcVersion.Id}";
            string cachedLoaderJsonPath = Path.Combine(versionsDir, expectedId, $"{expectedId}.json");
            string? loaderJsonContent = await TryReadValidJsonAsync(cachedLoaderJsonPath, cancellationToken);
            bool fromCache = loaderJsonContent != null;

            if (loaderJsonContent == null)
            {
                progress?.Report((25, $"Загрузка профиля {loaderLabel} {loaderVersion}..."));
                string encMc = Uri.EscapeDataString(mcVersion.Id);
                string encLoader = Uri.EscapeDataString(loaderVersion);

                string[] profileUrls = loaderType == ModLoaderType.Quilt
                    ? new[]
                    {
                        $"https://meta.quiltmc.org/v3/versions/loader/{encMc}/{encLoader}/profile/json",
                        $"https://bmclapi2.bangbang93.com/quilt-meta/v3/versions/loader/{encMc}/{encLoader}/profile/json"
                    }
                    : new[]
                    {
                        $"https://meta.fabricmc.net/v2/versions/loader/{encMc}/{encLoader}/profile/json",
                        $"https://bmclapi2.bangbang93.com/fabric-meta/v2/versions/loader/{encMc}/{encLoader}/profile/json"
                    };

                loaderJsonContent = await GetStringWithFallbackAsync(profileUrls, cancellationToken);
            }

            using var loaderDoc = JsonDocument.Parse(loaderJsonContent);
            var fRoot = loaderDoc.RootElement;

            finalVersionId = fRoot.TryGetProperty("id", out var fidProp) && fidProp.ValueKind == JsonValueKind.String
                ? fidProp.GetString() ?? expectedId
                : expectedId;

            if (fRoot.TryGetProperty("mainClass", out var fmcProp) && fmcProp.ValueKind == JsonValueKind.String)
            {
                string? fmc = fmcProp.GetString();
                if (!string.IsNullOrWhiteSpace(fmc)) finalMainClass = fmc;
            }

            string loaderDir = Path.Combine(versionsDir, finalVersionId);
            string loaderJsonPath = Path.Combine(loaderDir, $"{finalVersionId}.json");
            if (!fromCache || !File.Exists(loaderJsonPath))
            {
                Directory.CreateDirectory(loaderDir);
                await WriteAllTextAtomicAsync(loaderJsonPath, loaderJsonContent, cancellationToken);
            }

            string defaultRepo = loaderType == ModLoaderType.Quilt
                ? "https://maven.quiltmc.org/repository/release/"
                : "https://maven.fabricmc.net/";
            CollectMavenLibraries(fRoot, librariesDir, downloadQueue, defaultRepo);
        }

        if (downloadQueue.Count > 0)
        {
            await DownloadLibrariesBatchAsync(downloadQueue, 30, 35, progress, cancellationToken, verifyChecksums);
        }

        if (root.TryGetProperty("assetIndex", out var assetIndexProp))
        {
            string? assetId = assetIndexProp.TryGetProperty("id", out var aid) ? aid.GetString() : null;
            string? assetUrl = assetIndexProp.TryGetProperty("url", out var aurl) ? aurl.GetString() : null;
            string? assetSha1 = assetIndexProp.TryGetProperty("sha1", out var asha) ? asha.GetString() : null;
            long assetSize = assetIndexProp.TryGetProperty("size", out var asz) ? asz.GetInt64() : -1;

            if (!string.IsNullOrWhiteSpace(assetId) && !string.IsNullOrWhiteSpace(assetUrl))
            {
                string indexesDir = Path.Combine(assetsDir, "indexes");
                Directory.CreateDirectory(indexesDir);
                string indexPath = Path.Combine(indexesDir, $"{assetId}.json");

                if (!IsValidFile(indexPath, assetSize, assetSha1, verifyChecksums, false))
                {
                    progress?.Report((66, $"Загрузка индекса ассетов {assetId}..."));
                    await DownloadWithFallbackAsync(BuildMojangMirrors(assetUrl), indexPath, assetSha1, cancellationToken);
                }

                await DownloadAssetsAsync(indexPath, assetsDir, progress, cancellationToken, verifyChecksums);
            }
        }

        if ((loaderType == ModLoaderType.NeoForge || loaderType == ModLoaderType.Forge) &&
            !string.IsNullOrWhiteSpace(loaderVersion))
        {
            var (loaderId, loaderMain) = await InstallForgeOrNeoForgeAsync(
                mcVersion.Id, loaderType, loaderVersion, requiredJava, versionsDir, librariesDir,
                ensureJavaCallback, progress, cancellationToken, verifyChecksums);

            finalVersionId = loaderId;
            finalMainClass = loaderMain;
        }
        progress?.Report((100, "Версия готова!"));
        return new InstalledVersionInfo(finalVersionId, mcVersion.Id, finalMainClass, requiredJava);
    }

    private static int InferJavaMajor(string mcVersion)
    {
        if (string.IsNullOrWhiteSpace(mcVersion)) return 17;

        string clean = mcVersion.Trim();
        var semver = Regex.Match(clean, @"^(\d+)\.(\d+)(?:\.(\d+))?");
        if (semver.Success &&
            int.TryParse(semver.Groups[1].Value, out int major) &&
            int.TryParse(semver.Groups[2].Value, out int minor))
        {
            int patch = semver.Groups[3].Success && int.TryParse(semver.Groups[3].Value, out int p) ? p : 0;
            if (major >= 26) return 25;
            if (major == 1)
            {
                if (minor <= 16) return 8;
                if (minor <= 19 || (minor == 20 && patch <= 4)) return 17;
                return 21;
            }
        }

        var snap = Regex.Match(clean, @"^(\d{2})w(\d{2})");
        if (snap.Success &&
            int.TryParse(snap.Groups[1].Value, out int year) &&
            int.TryParse(snap.Groups[2].Value, out int week))
        {
            if (year < 21 || (year == 21 && week <= 18)) return 8;
            if (year < 24 || (year == 24 && week <= 13)) return 17;
            if (year < 26) return 21;
            return 25;
        }

        return 17;
    }

    private async Task<(string VersionId, string MainClass)> InstallForgeOrNeoForgeAsync(
        string mcVersion,
        ModLoaderType loaderType,
        string loaderVersion,
        int requiredJava,
        string versionsDir,
        string librariesDir,
        Func<int, IProgress<(double Percent, string Status)>?, CancellationToken, Task<string>>? ensureJavaCallback,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct,
        bool verifyChecksums = false)
    {
        string expectedId = loaderType == ModLoaderType.NeoForge
            ? $"neoforge-{loaderVersion}"
            : $"{mcVersion}-forge-{loaderVersion}";

        string existingJson = Path.Combine(versionsDir, expectedId, $"{expectedId}.json");
        if (File.Exists(existingJson) && AreLocalGeneratedArtifactsPresent(existingJson, librariesDir))
        {
            if (verifyChecksums)
            {
                await VerifyLoaderJsonLibrariesAsync(existingJson, librariesDir, progress, ct);
            }

            string? mc = TryReadMainClass(existingJson);
            if (!string.IsNullOrEmpty(mc)) return (expectedId, mc);
        }

        string tempInstallerPath = Path.Combine(Path.GetTempPath(), $"capeland_installer_{Guid.NewGuid():N}.jar");

        try
        {
            progress?.Report((88, $"Скачивание установщика {loaderType} {loaderVersion}..."));

            string[] installerUrls = loaderType == ModLoaderType.NeoForge
                ? new[]
                {
                    $"https://maven.neoforged.net/releases/net/neoforged/neoforge/{loaderVersion}/neoforge-{loaderVersion}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/neoforged/neoforge/{loaderVersion}/neoforge-{loaderVersion}-installer.jar"
                }
                : new[]
                {
                    $"https://maven.minecraftforge.net/net/minecraftforge/forge/{mcVersion}-{loaderVersion}/forge-{mcVersion}-{loaderVersion}-installer.jar",
                    $"https://bmclapi2.bangbang93.com/maven/net/minecraftforge/forge/{mcVersion}-{loaderVersion}/forge-{mcVersion}-{loaderVersion}-installer.jar"
                };

            await DownloadWithFallbackAsync(installerUrls, tempInstallerPath, null, ct);

            string actualId = expectedId;
            string actualMain = "cpw.mods.bootstraplauncher.BootstrapLauncher";
            var preDownloadQueue = new List<(string[] Urls, string DestPath, long Size, string? Sha1)>();

            using (var archive = ZipFile.OpenRead(tempInstallerPath))
            {
                var verEntry = archive.GetEntry("version.json");
                if (verEntry != null)
                {
                    using var sr = new StreamReader(verEntry.Open(), Encoding.UTF8);
                    using var vDoc = JsonDocument.Parse(await sr.ReadToEndAsync(ct));
                    if (vDoc.RootElement.TryGetProperty("id", out var idP) && idP.ValueKind == JsonValueKind.String)
                        actualId = idP.GetString() ?? actualId;
                    if (vDoc.RootElement.TryGetProperty("mainClass", out var mcP) && mcP.ValueKind == JsonValueKind.String)
                        actualMain = mcP.GetString() ?? actualMain;

                    CollectMojangLibraries(vDoc.RootElement, librariesDir, preDownloadQueue);
                }

                var profEntry = archive.GetEntry("install_profile.json");
                if (profEntry != null)
                {
                    using var sr = new StreamReader(profEntry.Open(), Encoding.UTF8);
                    using var pDoc = JsonDocument.Parse(await sr.ReadToEndAsync(ct));
                    CollectMojangLibraries(pDoc.RootElement, librariesDir, preDownloadQueue);
                }
            }
            string targetJson = Path.Combine(versionsDir, actualId, $"{actualId}.json");
            if (File.Exists(targetJson) && AreLocalGeneratedArtifactsPresent(targetJson, librariesDir))
            {
                if (verifyChecksums)
                {
                    await VerifyLoaderJsonLibrariesAsync(targetJson, librariesDir, progress, ct);
                }

                string? verifiedMc = TryReadMainClass(targetJson);
                if (!string.IsNullOrEmpty(verifiedMc))
                    return (actualId, verifiedMc);
            }

            if (preDownloadQueue.Count > 0)
            {
                progress?.Report((90, $"Предзагрузка библиотек {loaderType}..."));
                await DownloadLibrariesBatchAsync(preDownloadQueue, 90, 5, progress, ct);
            }

            string profilesPath = Path.Combine(_sharedPath, "launcher_profiles.json");
            if (!File.Exists(profilesPath))
            {
                await WriteAllTextAtomicAsync(profilesPath, "{\"profiles\":{}}", ct);
            }

            string javaExe = ensureJavaCallback != null
                ? await ensureJavaCallback(requiredJava, progress, ct)
                : (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "java.exe" : "java");

            progress?.Report((96, $"Установка {loaderType} (патч клиента)..."));

            var psi = new ProcessStartInfo
            {
                FileName = javaExe,
                WorkingDirectory = _sharedPath,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-jar");
            psi.ArgumentList.Add(tempInstallerPath);
            psi.ArgumentList.Add("--installClient");
            psi.ArgumentList.Add(_sharedPath);

            using var proc = Process.Start(psi) ?? throw new Exception($"Не удалось запустить установщик {loaderType}.");
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(ct);
            try
            {
                await Task.WhenAll(stdoutTask, stderrTask, proc.WaitForExitAsync(ct));
            }
            catch
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                throw;
            }
            string stdout = stdoutTask.Result;
            string stderr = stderrTask.Result;

            if (proc.ExitCode != 0 || !File.Exists(targetJson) || !AreLocalGeneratedArtifactsPresent(targetJson, librariesDir))
            {
                TryDeleteFile(targetJson);
                throw new Exception($"Ошибка установки {loaderType} (код {proc.ExitCode}): {stderr}\n{stdout}");
            }

            return (actualId, TryReadMainClass(targetJson) ?? actualMain);
        }
        finally
        {
            TryDeleteFile(tempInstallerPath);
        }
    }

    private static bool AreLocalGeneratedArtifactsPresent(string versionJsonPath, string librariesDir)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(versionJsonPath));
            if (!doc.RootElement.TryGetProperty("libraries", out var libs) || libs.ValueKind != JsonValueKind.Array)
                return true;

            foreach (var lib in libs.EnumerateArray())
            {
                if (!lib.TryGetProperty("downloads", out var dl) ||
                    !dl.TryGetProperty("artifact", out var art))
                    continue;

                string? url = art.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (!string.IsNullOrWhiteSpace(url)) continue;

                string? relPath = art.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (string.IsNullOrWhiteSpace(relPath)) continue;

                string fullPath = Path.Combine(librariesDir, relPath.Replace('/', Path.DirectorySeparatorChar));
                var fi = new FileInfo(fullPath);
                if (!fi.Exists || fi.Length == 0 || !IsValidZipFile(fullPath))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? TryReadMainClass(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("mainClass", out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString()?.Trim();
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "TryReadMainClass");
        }
        return null;
    }

    private async Task VerifyLoaderJsonLibrariesAsync(
        string versionJsonPath,
        string librariesDir,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct)
    {
        string content = await File.ReadAllTextAsync(versionJsonPath, ct);
        using var doc = JsonDocument.Parse(content);
        var queue = new List<(string[] Urls, string DestPath, long Size, string? Sha1)>();
        CollectMojangLibraries(doc.RootElement, librariesDir, queue);
        if (queue.Count > 0)
            await DownloadLibrariesBatchAsync(queue, 88, 7, progress, ct, verifyChecksums: true);
    }

    private async Task DownloadLibrariesBatchAsync(
        List<(string[] Urls, string DestPath, long Size, string? Sha1)> queue,
        double startPercent,
        double spanPercent,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken cancellationToken,
        bool verifyChecksums = false)
    {
        int totalLibs = queue.Count;
        int doneLibs = 0;
        long lastTick = 0;
        var failed = new ConcurrentBag<string>();

        await Parallel.ForEachAsync(
            queue,
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (item, ct) =>
            {
                if (!IsValidFile(item.DestPath, item.Size, item.Sha1, verifyChecksums, verifyChecksums))
                {
                    try
                    {
                        await DownloadWithFallbackAsync(item.Urls, item.DestPath, item.Sha1, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        Log.Catch(ex, $"DownloadLibrariesBatchAsync:{Path.GetFileName(item.DestPath)}");
                        failed.Add(Path.GetFileName(item.DestPath));
                    }
                }

                int current = Interlocked.Increment(ref doneLibs);
                long now = Environment.TickCount64;
                long prev = Interlocked.Read(ref lastTick);
                if (now - prev >= 100 || current == totalLibs)
                {
                    Interlocked.Exchange(ref lastTick, now);
                    double pct = startPercent + (spanPercent * current / totalLibs);
                    progress?.Report((pct, $"Библиотеки ({current}/{totalLibs})..."));
                }
            });

        if (!failed.IsEmpty)
        {
            var sample = string.Join(", ", failed.Distinct(StringComparer.OrdinalIgnoreCase).Take(5));
            string extra = failed.Count > 5 ? $" и ещё {failed.Count - 5}" : string.Empty;
            throw new Exception($"Не удалось скачать библиотеки: {sample}{extra}. Проверьте подключение к интернету и попробуйте снова.");
        }
    }

    private async Task DownloadAssetsAsync(
        string indexPath,
        string assetsDir,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken cancellationToken,
        bool verifyChecksums = false)
    {
        string indexContent = await File.ReadAllTextAsync(indexPath, cancellationToken);
        using var indexDoc = JsonDocument.Parse(indexContent);

        if (!indexDoc.RootElement.TryGetProperty("objects", out var objectsProp) ||
            objectsProp.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var missingAssets = new List<(string Hash, long Size, string DestPath)>();
        string objectsDir = Path.Combine(assetsDir, "objects");

        foreach (var prop in objectsProp.EnumerateObject())
        {
            if (!prop.Value.TryGetProperty("hash", out var hProp) ||
                !prop.Value.TryGetProperty("size", out var sProp))
            {
                continue;
            }

            string? hash = hProp.GetString();
            long size = sProp.GetInt64();
            if (string.IsNullOrWhiteSpace(hash) || hash.Length < 2) continue;

            string prefix = hash[..2];
            string destPath = Path.Combine(objectsDir, prefix, hash);

            if (!IsValidFile(destPath, size, verifyChecksums ? hash : null, verifyChecksums, false))
            {
                missingAssets.Add((hash, size, destPath));
            }
        }

        if (missingAssets.Count == 0) return;

        int total = missingAssets.Count;
        int done = 0;
        long lastTick = 0;

        await Parallel.ForEachAsync(
            missingAssets,
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = cancellationToken },
            async (asset, ct) =>
            {
                string prefix = asset.Hash[..2];
                string[] urls =
                {
                    $"https://resources.download.minecraft.net/{prefix}/{asset.Hash}",
                    $"https://bmclapi2.bangbang93.com/assets/{prefix}/{asset.Hash}"
                };

                await DownloadWithFallbackAsync(urls, asset.DestPath, asset.Hash, ct);

                int current = Interlocked.Increment(ref done);
                long now = Environment.TickCount64;
                long prev = Interlocked.Read(ref lastTick);
                if (now - prev >= 120 || current == total)
                {
                    Interlocked.Exchange(ref lastTick, now);
                    double pct = 68.0 + (20.0 * current / total);
                    progress?.Report((pct, $"Ресурсы игры ({current}/{total})..."));
                }
            });
    }

    private static void CollectMojangLibraries(
        JsonElement root,
        string librariesDir,
        List<(string[] Urls, string DestPath, long Size, string? Sha1)> queue)
    {
        if (!root.TryGetProperty("libraries", out var libsProp) || libsProp.ValueKind != JsonValueKind.Array)
            return;

        string osName = GetMojangOsName();

        foreach (var lib in libsProp.EnumerateArray())
        {
            if (!AreLibraryRulesAllowed(lib, osName)) continue;
            if (!lib.TryGetProperty("downloads", out var downloads)) continue;

            if (downloads.TryGetProperty("artifact", out var artifact))
            {
                EnqueueArtifact(artifact, librariesDir, queue);
            }

            if (lib.TryGetProperty("natives", out var nativesObj) &&
                nativesObj.TryGetProperty(osName, out var classifierTemplateProp) &&
                classifierTemplateProp.ValueKind == JsonValueKind.String &&
                downloads.TryGetProperty("classifiers", out var classifiers))
            {
                string? classifierKey = classifierTemplateProp.GetString()?
                    .Replace("${arch}", Environment.Is64BitOperatingSystem ? "64" : "32", StringComparison.Ordinal);

                if (!string.IsNullOrEmpty(classifierKey) &&
                    classifiers.TryGetProperty(classifierKey, out var nativeArtifact))
                {
                    EnqueueArtifact(nativeArtifact, librariesDir, queue);
                }
            }
            else if (downloads.TryGetProperty("classifiers", out var classifiersFallback) &&
                     classifiersFallback.TryGetProperty($"natives-{osName}", out var directNative))
            {
                EnqueueArtifact(directNative, librariesDir, queue);
            }
        }
    }

    private static void CollectMavenLibraries(
        JsonElement root,
        string librariesDir,
        List<(string[] Urls, string DestPath, long Size, string? Sha1)> queue,
        string defaultRepo)
    {
        if (!root.TryGetProperty("libraries", out var libsProp) || libsProp.ValueKind != JsonValueKind.Array)
            return;

        foreach (var lib in libsProp.EnumerateArray())
        {
            string? coord = lib.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(coord) || !TryMavenToRelativePath(coord, out string relPath))
                continue;

            string baseRepo = lib.TryGetProperty("url", out var uProp) && uProp.ValueKind == JsonValueKind.String
                ? (uProp.GetString() ?? defaultRepo).TrimEnd('/') + "/"
                : defaultRepo;

            long size = lib.TryGetProperty("size", out var szProp) && szProp.TryGetInt64(out long s) ? s : -1;
            string? sha1 = lib.TryGetProperty("sha1", out var shProp) ? shProp.GetString() : null;

            string destPath = Path.Combine(librariesDir, relPath.Replace('/', Path.DirectorySeparatorChar));
            string[] urls =
            {
                baseRepo + relPath,
                "https://repo1.maven.org/maven2/" + relPath,
                "https://bmclapi2.bangbang93.com/maven/" + relPath
            };

            queue.Add((urls, destPath, size, sha1));
        }
    }

    private static void EnqueueArtifact(
        JsonElement artifact,
        string librariesDir,
        List<(string[] Urls, string DestPath, long Size, string? Sha1)> queue)
    {
        string? relPath = artifact.TryGetProperty("path", out var p) ? p.GetString() : null;
        string? url = artifact.TryGetProperty("url", out var u) ? u.GetString() : null;
        if (string.IsNullOrWhiteSpace(relPath) || string.IsNullOrWhiteSpace(url)) return;

        long size = artifact.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long s) ? s : -1;
        string? sha1 = artifact.TryGetProperty("sha1", out var sh) ? sh.GetString() : null;

        string destPath = Path.Combine(librariesDir, relPath.Replace('/', Path.DirectorySeparatorChar));
        queue.Add((BuildMojangMirrors(url), destPath, size, sha1));
    }

    private static string[] BuildMojangMirrors(string originalUrl)
    {
        var list = new List<string>(4) { originalUrl };

        if (originalUrl.StartsWith("https://libraries.minecraft.net/", StringComparison.OrdinalIgnoreCase))
        {
            string rel = originalUrl["https://libraries.minecraft.net/".Length..];
            list.Add("https://repo1.maven.org/maven2/" + rel);
            list.Add("https://bmclapi2.bangbang93.com/maven/" + rel);
        }
        else if (originalUrl.StartsWith("https://launchermeta.mojang.com/", StringComparison.OrdinalIgnoreCase))
            list.Add("https://bmclapi2.bangbang93.com/" + originalUrl["https://launchermeta.mojang.com/".Length..]);
        else if (originalUrl.StartsWith("https://piston-meta.mojang.com/", StringComparison.OrdinalIgnoreCase))
            list.Add("https://bmclapi2.bangbang93.com/" + originalUrl["https://piston-meta.mojang.com/".Length..]);
        else if (originalUrl.StartsWith("https://piston-data.mojang.com/", StringComparison.OrdinalIgnoreCase))
            list.Add("https://bmclapi2.bangbang93.com/" + originalUrl["https://piston-data.mojang.com/".Length..]);
        else if (originalUrl.StartsWith("https://maven.minecraftforge.net/", StringComparison.OrdinalIgnoreCase))
            list.Add("https://bmclapi2.bangbang93.com/maven/" + originalUrl["https://maven.minecraftforge.net/".Length..]);
        else if (originalUrl.StartsWith("https://maven.neoforged.net/releases/", StringComparison.OrdinalIgnoreCase))
            list.Add("https://bmclapi2.bangbang93.com/maven/" + originalUrl["https://maven.neoforged.net/releases/".Length..]);

        return list.ToArray();
    }

    private async Task<string> GetStringWithTimeoutAsync(string url, CancellationToken cancellationToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        return await _httpClient.GetStringAsync(url, cts.Token);
    }

    private async Task<string> GetStringWithFallbackAsync(string[] urls, CancellationToken cancellationToken)
    {
        Exception? lastEx = null;
        foreach (string url in urls)
        {
            try
            {
                return await GetStringWithTimeoutAsync(url, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastEx = ex;
            }
        }

        throw lastEx ?? new Exception("Не удалось получить данные ни с одного зеркала.");
    }

    private async Task DownloadWithFallbackAsync(
        string[] urls,
        string destPath,
        string? expectedSha1,
        CancellationToken cancellationToken)
    {
        string? dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tempPath = destPath + ".tmp";
        Exception? lastEx = null;

        foreach (string url in urls)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    cts.CancelAfter(TimeSpan.FromSeconds(30));

                    using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    response.EnsureSuccessStatusCode();

                    await using (var netStream = await response.Content.ReadAsStreamAsync(cts.Token))
                    await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                    {
                        await netStream.CopyToAsync(fs, 65536, cts.Token);
                    }

                    if (!string.IsNullOrWhiteSpace(expectedSha1) && !VerifySha1(tempPath, expectedSha1))
                    {
                        TryDeleteFile(tempPath);
                        throw new Exception($"Контрольная сумма не совпала: {Path.GetFileName(destPath)}");
                    }

                    File.Move(tempPath, destPath, overwrite: true);
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    TryDeleteFile(tempPath);
                    throw;
                }
                catch (Exception ex)
                {
                    TryDeleteFile(tempPath);
                    lastEx = ex;
                }
            }
        }

        throw lastEx ?? new Exception($"Не удалось скачать {Path.GetFileName(destPath)}.");
    }

    private static async Task<string?> TryReadValidJsonAsync(string path, CancellationToken ct)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists || fi.Length == 0) return null;

        try
        {
            string content = await File.ReadAllTextAsync(path, ct);
            using var _ = JsonDocument.Parse(content);
            return content;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsValidZipFile(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return archive.Entries.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsValidFile(string path, long expectedSize, string? expectedSha1, bool verifySha1 = false, bool verifyZip = false)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return false;
        long len = fi.Length;
        if (len == 0) return false;
        if (expectedSize > 0 && len != expectedSize) return false;
        if ((verifySha1 || expectedSize <= 0) && !string.IsNullOrWhiteSpace(expectedSha1) && !VerifySha1(path, expectedSha1))
            return false;
        if (verifyZip && path.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) && !IsValidZipFile(path))
            return false;
        return true;
    }

    private static bool VerifySha1(string filePath, string expectedHex)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            byte[] hash = SHA1.HashData(fs);
            return string.Equals(Convert.ToHexString(hash), expectedHex, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "VerifySha1");
            return false;
        }
    }

    private static async Task WriteAllTextAtomicAsync(string path, string content, CancellationToken cancellationToken)
    {
        string tmp = path + ".tmp";
        await File.WriteAllTextAsync(tmp, content, new UTF8Encoding(false), cancellationToken);
        File.Move(tmp, path, overwrite: true);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Catch(ex, "TryDeleteFile"); }
    }

    private static string GetMojangOsName() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" :
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "osx" : "linux";

    private static bool AreLibraryRulesAllowed(JsonElement lib, string currentOs)
    {
        if (!lib.TryGetProperty("rules", out var rulesProp) || rulesProp.ValueKind != JsonValueKind.Array)
            return true;

        bool allowed = false;
        string currentArch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x86_64";

        foreach (var rule in rulesProp.EnumerateArray())
        {
            string action = rule.TryGetProperty("action", out var actProp) ? actProp.GetString() ?? "allow" : "allow";
            bool matches = true;

            if (rule.TryGetProperty("os", out var osProp) && osProp.ValueKind == JsonValueKind.Object)
            {
                if (osProp.TryGetProperty("name", out var osNameProp) && osNameProp.ValueKind == JsonValueKind.String)
                {
                    if (!string.Equals(osNameProp.GetString(), currentOs, StringComparison.OrdinalIgnoreCase))
                        matches = false;
                }

                if (matches && osProp.TryGetProperty("arch", out var archProp) && archProp.ValueKind == JsonValueKind.String)
                {
                    string reqArch = archProp.GetString() ?? string.Empty;
                    bool archMatch = reqArch switch
                    {
                        "x86" => !Environment.Is64BitOperatingSystem,
                        "arm64" or "aarch64" => currentArch == "arm64",
                        "x64" or "x86_64" or "amd64" => currentArch == "x86_64",
                        _ => true
                    };
                    if (!archMatch) matches = false;
                }
            }

            if (matches)
                allowed = string.Equals(action, "allow", StringComparison.OrdinalIgnoreCase);
        }

        return allowed;
    }
    public static bool IsLoaderSupported(ModLoaderType loaderType, string? mcVersion)
    {
        if (loaderType == ModLoaderType.Vanilla) return true;
        if (string.IsNullOrWhiteSpace(mcVersion)) return false;

        string clean = mcVersion.Trim().ToLowerInvariant();

        if (clean.StartsWith("rd-", StringComparison.Ordinal) ||
            clean.StartsWith("c0.", StringComparison.Ordinal) ||
            clean.StartsWith("in-", StringComparison.Ordinal) ||
            clean.StartsWith("inf-", StringComparison.Ordinal) ||
            clean.StartsWith("a1.", StringComparison.Ordinal) ||
            clean.StartsWith("b1.", StringComparison.Ordinal))
        {
            return false;
        }

        var semver = Regex.Match(clean, @"^(\d+)\.(\d+)(?:\.(\d+))?");
        if (semver.Success &&
            int.TryParse(semver.Groups[1].Value, out int major) &&
            int.TryParse(semver.Groups[2].Value, out int minor))
        {
            int patch = semver.Groups[3].Success && int.TryParse(semver.Groups[3].Value, out int p) ? p : 0;

            if (major >= 26) return true;
            if (major == 1)
            {
                if (minor == 0) return false;
                return loaderType switch
                {
                    ModLoaderType.Forge => minor >= 1,
                    ModLoaderType.Fabric => minor >= 14,
                    ModLoaderType.Quilt => minor >= 14,
                    ModLoaderType.NeoForge => minor > 20 || (minor == 20 && patch >= 1),
                    _ => true
                };
            }
        }

        var snap = Regex.Match(clean, @"^(\d{2})w(\d{2})");
        if (snap.Success &&
            int.TryParse(snap.Groups[1].Value, out int year) &&
            int.TryParse(snap.Groups[2].Value, out int week))
        {
            if (year < 18 || (year == 18 && week < 43)) return false;
            return loaderType switch
            {
                ModLoaderType.Fabric => true,
                ModLoaderType.Quilt => true,
                ModLoaderType.NeoForge => year >= 24,
                _ => false
            };
        }

        return false;
    }
    private static bool TryMavenToRelativePath(string coordinate, out string relativePath)
    {
        relativePath = string.Empty;
        string[] mainParts = coordinate.Split('@');
        string ext = mainParts.Length > 1 ? mainParts[1] : "jar";
        string[] parts = mainParts[0].Split(':');

        if (parts.Length < 3) return false;

        string groupPath = parts[0].Replace('.', '/');
        string artifact = parts[1];
        string version = parts[2];
        string classifier = parts.Length > 3 ? "-" + parts[3] : string.Empty;

        relativePath = $"{groupPath}/{artifact}/{version}/{artifact}-{version}{classifier}.{ext}";
        return true;
    }
}