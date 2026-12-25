using CapeLandLauncher.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public enum ModrinthProjectType
{
    Mod,
    ResourcePack,
    Shader,
    Modpack
}

public sealed record ModrinthSearchResult(
    string ProjectId,
    string Slug,
    string Title,
    string Description,
    string Author,
    string? IconUrl,
    long Downloads,
    string[] Categories
);

public sealed record ModrinthDependency(
    string? ProjectId,
    string? VersionId,
    string DependencyType
);

public sealed record ModrinthVersionInfo(
    string Id,
    string ProjectId,
    string Name,
    string VersionNumber,
    string VersionType,
    string FileName,
    string DownloadUrl,
    string? Sha1,
    long Size,
    List<ModrinthDependency> Dependencies
);

public sealed record MrpackFileEntry(
    string Path,
    string[] Downloads,
    string? Sha1,
    string? Sha512,
    long FileSize
);

public sealed record MrpackMetadata(
    string Name,
    string VersionId,
    string Summary,
    string MinecraftVersion,
    ModLoaderType LoaderType,
    string? LoaderVersion,
    List<MrpackFileEntry> Files
);

public sealed class ModrinthService : IModrinthService
{
    private const string ApiBase = "https://api.modrinth.com/v2";
    private readonly HttpClient _httpClient;
    private readonly IModManagerService _modManager;

    public ModrinthService(IModManagerService? modManager = null)
    {
        _modManager = modManager ?? new ModManagerService();
        _httpClient = HttpClientPool.Shared;
    }

    public async Task<List<ModrinthSearchResult>> SearchAsync(
        string query,
        ModrinthProjectType projectType,
        string? mcVersion = null,
        string? loader = null,
        string sortBy = "relevance",
        int limit = 20,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var facets = new List<string[]>
        {
            new[] { $"project_type:{ProjectTypeToApi(projectType)}" }
        };

        if (!string.IsNullOrWhiteSpace(mcVersion))
        {
            facets.Add(new[] { $"versions:{mcVersion.Trim()}" });
        }

        if (projectType == ModrinthProjectType.Mod && !string.IsNullOrWhiteSpace(loader))
        {
            string normalizedLoader = loader.Trim().ToLowerInvariant();
            if (normalizedLoader != "vanilla")
            {
                facets.Add(new[] { $"categories:{normalizedLoader}" });
            }
        }

        string facetsJson = JsonSerializer.Serialize(facets);
        string url = $"{ApiBase}/search?query={Uri.EscapeDataString(query ?? string.Empty)}" +
                     $"&facets={Uri.EscapeDataString(facetsJson)}" +
                     $"&index={Uri.EscapeDataString(sortBy)}" +
                     $"&limit={Math.Clamp(limit, 1, 50)}" +
                     $"&offset={Math.Max(0, offset)}";

        string json = await _httpClient.GetStringAsync(url, cancellationToken);
        using var doc = JsonDocument.Parse(json);

        var results = new List<ModrinthSearchResult>();
        if (!doc.RootElement.TryGetProperty("hits", out var hitsProp) || hitsProp.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var hit in hitsProp.EnumerateArray())
        {
            string? projectId = hit.TryGetProperty("project_id", out var pid) ? pid.GetString() : null;
            string? title = hit.TryGetProperty("title", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(title)) continue;

            string slug = hit.TryGetProperty("slug", out var sl) ? sl.GetString() ?? projectId : projectId;
            string desc = hit.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty;
            string author = hit.TryGetProperty("author", out var a) ? a.GetString() ?? string.Empty : string.Empty;
            string? iconUrl = hit.TryGetProperty("icon_url", out var ic) && ic.ValueKind == JsonValueKind.String ? ic.GetString() : null;
            long downloads = hit.TryGetProperty("downloads", out var dl) && dl.TryGetInt64(out long dlVal) ? dlVal : 0;

            var categories = new List<string>();
            if (hit.TryGetProperty("categories", out var catProp) && catProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in catProp.EnumerateArray())
                {
                    string? cs = c.GetString();
                    if (!string.IsNullOrWhiteSpace(cs)) categories.Add(cs);
                }
            }

            results.Add(new ModrinthSearchResult(projectId, slug, title, desc, author, iconUrl, downloads, categories.ToArray()));
        }

        return results;
    }

    public async Task<string?> GetProjectIconUrlAsync(string projectId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectId)) return null;

        try
        {
            string url = $"{ApiBase}/project/{Uri.EscapeDataString(projectId)}";
            string json = await _httpClient.GetStringAsync(url, cancellationToken);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("icon_url", out var ic) && ic.ValueKind == JsonValueKind.String)
                return ic.GetString();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        return null;
    }

    public async Task<List<ModrinthVersionInfo>> GetCompatibleVersionsAsync(
        string projectId,
        string mcVersion,
        string? loader = null,
        ModrinthProjectType projectType = ModrinthProjectType.Mod,
        CancellationToken cancellationToken = default)
    {
        var queryParts = new List<string>
        {
            $"game_versions={Uri.EscapeDataString(JsonSerializer.Serialize(new[] { mcVersion }))}"
        };

        if (projectType == ModrinthProjectType.Mod && !string.IsNullOrWhiteSpace(loader))
        {
            string normalizedLoader = loader.Trim().ToLowerInvariant();
            if (normalizedLoader != "vanilla")
            {
                queryParts.Add($"loaders={Uri.EscapeDataString(JsonSerializer.Serialize(new[] { normalizedLoader }))}");
            }
        }

        string url = $"{ApiBase}/project/{Uri.EscapeDataString(projectId)}/version?{string.Join("&", queryParts)}";
        string json = await _httpClient.GetStringAsync(url, cancellationToken);
        using var doc = JsonDocument.Parse(json);

        var candidates = new List<ModrinthVersionInfo>();
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return candidates;

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var parsed = ParseVersionElement(item);
            if (parsed != null) candidates.Add(parsed);
        }

        return candidates;
    }

    public async Task<ModrinthVersionInfo?> GetCompatibleVersionAsync(
        string projectId,
        string mcVersion,
        string? loader = null,
        ModrinthProjectType projectType = ModrinthProjectType.Mod,
        CancellationToken cancellationToken = default)
    {
        List<ModrinthVersionInfo> candidates = await GetCompatibleVersionsAsync(
            projectId, mcVersion, loader, projectType, cancellationToken);

        if (candidates.Count == 0) return null;

        return candidates.FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
               ?? candidates[0];
    }

    public async Task<ModrinthVersionInfo?> GetLatestProjectVersionAsync(
        string projectId,
        CancellationToken cancellationToken = default)
    {
        string url = $"{ApiBase}/project/{Uri.EscapeDataString(projectId)}/version";
        string json = await _httpClient.GetStringAsync(url, cancellationToken);
        using var doc = JsonDocument.Parse(json);

        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        var candidates = new List<ModrinthVersionInfo>();
        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var parsed = ParseVersionElement(item);
            if (parsed != null) candidates.Add(parsed);
        }

        if (candidates.Count == 0) return null;

        return candidates.FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
               ?? candidates[0];
    }

    public async Task<ModrinthVersionInfo?> GetVersionByIdAsync(
        string versionId,
        CancellationToken cancellationToken = default)
    {
        string url = $"{ApiBase}/version/{Uri.EscapeDataString(versionId)}";
        string json = await _httpClient.GetStringAsync(url, cancellationToken);
        using var doc = JsonDocument.Parse(json);
        return ParseVersionElement(doc.RootElement);
    }

    public async Task<Dictionary<string, ModrinthVersionInfo>> LookupVersionsBySha1Async(
        IReadOnlyList<string> sha1Hashes,
        CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, ModrinthVersionInfo>(StringComparer.OrdinalIgnoreCase);
        if (sha1Hashes.Count == 0) return result;

        foreach (string[] batch in sha1Hashes.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(50))
        {
            string payload = JsonSerializer.Serialize(new { hashes = batch, algorithm = "sha1" });
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync($"{ApiBase}/version_files", content, cancellationToken);
            if (!response.IsSuccessStatusCode) continue;

            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var parsed = ParseVersionElement(prop.Value);
                if (parsed != null)
                {
                    result[prop.Name] = parsed;
                }
            }
        }

        return result;
    }

    public async Task<List<string>> InstallProjectWithDependenciesAsync(
        string projectId,
        string instanceDirectory,
        string mcVersion,
        string? loader,
        ModrinthProjectType projectType,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string targetFolderName = projectType switch
        {
            ModrinthProjectType.ResourcePack => "resourcepacks",
            ModrinthProjectType.Shader => "shaderpacks",
            _ => "mods"
        };

        string destDir = Path.Combine(instanceDirectory, targetFolderName);
        Directory.CreateDirectory(destDir);

        var installedFiles = new List<string>();
        var visitedProjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingQueue = new Queue<(string? ProjectId, string? VersionId)>();
        pendingQueue.Enqueue((projectId, null));

        while (pendingQueue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (curProjId, curVerId) = pendingQueue.Dequeue();

            if (!string.IsNullOrWhiteSpace(curProjId) && !visitedProjects.Add(curProjId))
                continue;

            ModrinthVersionInfo? versionInfo = !string.IsNullOrWhiteSpace(curVerId)
                ? await GetVersionByIdAsync(curVerId, cancellationToken)
                : (!string.IsNullOrWhiteSpace(curProjId)
                    ? await GetCompatibleVersionAsync(curProjId, mcVersion, loader, projectType, cancellationToken)
                    : null);

            if (versionInfo == null) continue;

            visitedProjects.Add(versionInfo.ProjectId);

            string destFilePath = Path.Combine(destDir, versionInfo.FileName);
            if (!IsFileValid(destFilePath, versionInfo.Sha1))
            {
                progress?.Report((0, $"Скачивание {versionInfo.FileName}..."));
                await _modManager.DownloadFileAsync(versionInfo.DownloadUrl, destFilePath, progress, cancellationToken);

                if (!string.IsNullOrWhiteSpace(versionInfo.Sha1) && !IsFileValid(destFilePath, versionInfo.Sha1))
                {
                    TryDeleteFile(destFilePath);
                    throw new Exception($"Ошибка проверки контрольной суммы файла {versionInfo.FileName}.");
                }
            }

            installedFiles.Add(versionInfo.FileName);

            foreach (var dep in versionInfo.Dependencies)
            {
                if (!string.Equals(dep.DependencyType, "required", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!string.IsNullOrWhiteSpace(dep.ProjectId) && visitedProjects.Contains(dep.ProjectId))
                    continue;

                pendingQueue.Enqueue((dep.ProjectId, dep.VersionId));
            }
        }

        if (installedFiles.Count == 0)
        {
            throw new Exception("На Modrinth не найдена совместимая версия для выбранных Minecraft и загрузчика.");
        }

        return installedFiles;
    }

    public async Task<MrpackMetadata> ReadMrpackMetadataAsync(string mrpackPath, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(mrpackPath))
            throw new FileNotFoundException("Файл .mrpack не найден.", mrpackPath);

        return await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(mrpackPath);
            var indexEntry = archive.GetEntry("modrinth.index.json")
                ?? throw new Exception("В архиве .mrpack отсутствует modrinth.index.json.");

            using var stream = indexEntry.Open();
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;

            string name = root.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String
                ? nProp.GetString()?.Trim() ?? "Modpack"
                : "Modpack";

            string versionId = root.TryGetProperty("versionId", out var vProp) && vProp.ValueKind == JsonValueKind.String
                ? vProp.GetString()?.Trim() ?? "1.0.0"
                : "1.0.0";

            string summary = root.TryGetProperty("summary", out var sProp) && sProp.ValueKind == JsonValueKind.String
                ? sProp.GetString()?.Trim() ?? string.Empty
                : string.Empty;

            string mcVersion = string.Empty;
            var loaderType = ModLoaderType.Vanilla;
            string? loaderVersion = null;

            if (root.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Object)
            {
                if (deps.TryGetProperty("minecraft", out var mcProp) && mcProp.ValueKind == JsonValueKind.String)
                    mcVersion = mcProp.GetString()?.Trim() ?? string.Empty;

                if (deps.TryGetProperty("fabric-loader", out var fabProp) && fabProp.ValueKind == JsonValueKind.String)
                {
                    loaderType = ModLoaderType.Fabric;
                    loaderVersion = fabProp.GetString()?.Trim();
                }
                else if (deps.TryGetProperty("quilt-loader", out var qProp) && qProp.ValueKind == JsonValueKind.String)
                {
                    loaderType = ModLoaderType.Quilt;
                    loaderVersion = qProp.GetString()?.Trim();
                }
                else if (deps.TryGetProperty("neoforge", out var neoProp) && neoProp.ValueKind == JsonValueKind.String)
                {
                    loaderType = ModLoaderType.NeoForge;
                    loaderVersion = neoProp.GetString()?.Trim();
                }
                else if (deps.TryGetProperty("forge", out var fProp) && fProp.ValueKind == JsonValueKind.String)
                {
                    loaderType = ModLoaderType.Forge;
                    loaderVersion = fProp.GetString()?.Trim();
                }
            }

            if (string.IsNullOrWhiteSpace(mcVersion))
                throw new Exception("В modrinth.index.json не указана версия Minecraft.");

            var files = new List<MrpackFileEntry>();
            if (root.TryGetProperty("files", out var filesProp) && filesProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var fileObj in filesProp.EnumerateArray())
                {
                    if (fileObj.TryGetProperty("env", out var envProp) &&
                        envProp.ValueKind == JsonValueKind.Object &&
                        envProp.TryGetProperty("client", out var clientEnv) &&
                        string.Equals(clientEnv.GetString(), "unsupported", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string? relPath = fileObj.TryGetProperty("path", out var pProp) ? pProp.GetString() : null;
                    if (string.IsNullOrWhiteSpace(relPath)) continue;

                    var downloads = new List<string>();
                    if (fileObj.TryGetProperty("downloads", out var dlProp) && dlProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var u in dlProp.EnumerateArray())
                        {
                            string? url = u.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(url)) downloads.Add(url);
                        }
                    }

                    if (downloads.Count == 0) continue;

                    string? sha1 = null;
                    string? sha512 = null;
                    if (fileObj.TryGetProperty("hashes", out var hashesProp) && hashesProp.ValueKind == JsonValueKind.Object)
                    {
                        if (hashesProp.TryGetProperty("sha1", out var s1)) sha1 = s1.GetString();
                        if (hashesProp.TryGetProperty("sha512", out var s512)) sha512 = s512.GetString();
                    }

                    long size = fileObj.TryGetProperty("fileSize", out var szProp) && szProp.TryGetInt64(out long sz) ? sz : 0;
                    files.Add(new MrpackFileEntry(relPath, downloads.ToArray(), sha1, sha512, size));
                }
            }

            return new MrpackMetadata(name, versionId, summary, mcVersion, loaderType, loaderVersion, files);
        }, cancellationToken);
    }

    public async Task InstallMrpackAsync(
        string mrpackPath,
        string instanceDirectory,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        MrpackMetadata meta = await ReadMrpackMetadataAsync(mrpackPath, cancellationToken);
        string baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instanceDirectory));
        string baseDirWithSep = baseDir + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(baseDir);

        int totalFiles = meta.Files.Count;
        int doneFiles = 0;

        await Parallel.ForEachAsync(
            meta.Files,
            new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = cancellationToken },
            async (file, ct) =>
            {
                string? destPath = ResolveSafePath(baseDir, baseDirWithSep, file.Path);
                if (destPath == null) return;

                if (!IsFileValid(destPath, file.Sha1))
                {
                    Exception? lastEx = null;
                    bool downloaded = false;

                    foreach (string url in file.Downloads)
                    {
                        try
                        {
                            await _modManager.DownloadFileAsync(url, destPath, null, ct);
                            if (IsFileValid(destPath, file.Sha1))
                            {
                                downloaded = true;
                                break;
                            }
                            TryDeleteFile(destPath);
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            lastEx = ex;
                            TryDeleteFile(destPath);
                        }
                    }

                    if (!downloaded)
                    {
                        throw lastEx ?? new Exception($"Не удалось скачать файл сборки: {file.Path}");
                    }
                }

                int current = Interlocked.Increment(ref doneFiles);
                double pct = totalFiles > 0 ? (double)current / totalFiles * 85.0 : 85.0;
                progress?.Report((pct, $"Скачано файлов: {current}/{totalFiles} ({Path.GetFileName(file.Path)})"));
            });

        progress?.Report((90, "Копирование конфигов и overrides..."));

        await Task.Run(() =>
        {
            using var archive = ZipFile.OpenRead(mrpackPath);
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(entry.Name)) continue;

                string normName = entry.FullName.Replace('\\', '/').TrimStart('/');
                string? relTarget = null;

                if (normName.StartsWith("overrides/", StringComparison.OrdinalIgnoreCase))
                    relTarget = normName["overrides/".Length..];
                else if (normName.StartsWith("client-overrides/", StringComparison.OrdinalIgnoreCase))
                    relTarget = normName["client-overrides/".Length..];

                if (string.IsNullOrWhiteSpace(relTarget)) continue;

                string? destPath = ResolveSafePath(baseDir, baseDirWithSep, relTarget);
                if (destPath == null) continue;

                Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                entry.ExtractToFile(destPath, overwrite: true);
            }
        }, cancellationToken);

        progress?.Report((100, "Сборка готова!"));
    }

    private static string? ResolveSafePath(string baseDir, string baseDirWithSep, string relativePath)
    {
        string cleaned = relativePath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar)
            .TrimStart(Path.DirectorySeparatorChar);

        if (string.IsNullOrWhiteSpace(cleaned)) return null;

        string fullPath = Path.GetFullPath(Path.Combine(baseDir, cleaned));
        StringComparison cmp = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return fullPath.StartsWith(baseDirWithSep, cmp) ? fullPath : null;
    }

    private static ModrinthVersionInfo? ParseVersionElement(JsonElement item)
    {
        string? id = item.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
        string? projectId = item.TryGetProperty("project_id", out var pidProp) ? pidProp.GetString() : null;
        string? name = item.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
        string? versionNumber = item.TryGetProperty("version_number", out var vnProp) ? vnProp.GetString() : null;
        string versionType = item.TryGetProperty("version_type", out var vtProp) ? vtProp.GetString() ?? "release" : "release";

        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(projectId))
            return null;

        if (!item.TryGetProperty("files", out var filesProp) || filesProp.ValueKind != JsonValueKind.Array)
            return null;

        JsonElement? chosenFile = null;
        foreach (var file in filesProp.EnumerateArray())
        {
            if (chosenFile == null) chosenFile = file;
            if (file.TryGetProperty("primary", out var prim) && prim.GetBoolean())
            {
                chosenFile = file;
                break;
            }
        }

        if (chosenFile == null) return null;

        string? fileName = chosenFile.Value.TryGetProperty("filename", out var fnProp) ? fnProp.GetString() : null;
        string? downloadUrl = chosenFile.Value.TryGetProperty("url", out var urlProp) ? urlProp.GetString() : null;
        long size = chosenFile.Value.TryGetProperty("size", out var szProp) && szProp.TryGetInt64(out long s) ? s : 0;

        if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(downloadUrl))
            return null;

        string? sha1 = null;
        if (chosenFile.Value.TryGetProperty("hashes", out var hashesProp) &&
            hashesProp.TryGetProperty("sha1", out var shaProp))
        {
            sha1 = shaProp.GetString();
        }

        var deps = new List<ModrinthDependency>();
        if (item.TryGetProperty("dependencies", out var depsProp) && depsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var dep in depsProp.EnumerateArray())
            {
                string? depProj = dep.TryGetProperty("project_id", out var dp) && dp.ValueKind == JsonValueKind.String ? dp.GetString() : null;
                string? depVer = dep.TryGetProperty("version_id", out var dv) && dv.ValueKind == JsonValueKind.String ? dv.GetString() : null;
                string depType = dep.TryGetProperty("dependency_type", out var dt) ? dt.GetString() ?? string.Empty : string.Empty;

                if (!string.IsNullOrWhiteSpace(depProj) || !string.IsNullOrWhiteSpace(depVer))
                {
                    deps.Add(new ModrinthDependency(depProj, depVer, depType));
                }
            }
        }

        return new ModrinthVersionInfo(
            id,
            projectId,
            name ?? versionNumber ?? fileName,
            versionNumber ?? id,
            versionType,
            fileName,
            downloadUrl,
            sha1,
            size,
            deps);
    }

    private static string ProjectTypeToApi(ModrinthProjectType type) => type switch
    {
        ModrinthProjectType.ResourcePack => "resourcepack",
        ModrinthProjectType.Shader => "shader",
        ModrinthProjectType.Modpack => "modpack",
        _ => "mod"
    };

    private static bool IsFileValid(string filePath, string? expectedSha1)
    {
        if (!File.Exists(filePath) || new FileInfo(filePath).Length == 0) return false;
        if (string.IsNullOrWhiteSpace(expectedSha1)) return true;

        try
        {
            using var fs = File.OpenRead(filePath);
            byte[] hash = SHA1.HashData(fs);
            return string.Equals(Convert.ToHexString(hash), expectedSha1, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ModrinthService:VerifySha1");
            return false;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Catch(ex, "TryDeleteFile"); }
    }
}