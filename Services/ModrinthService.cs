#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public enum ModrinthProjectType
{
    Mod,
    ResourcePack,
    Shader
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

public sealed class ModrinthService : IModrinthService
{
    private const string ApiBase = "https://api.modrinth.com/v2";
    private readonly HttpClient _httpClient;
    private readonly IModManagerService _modManager;

    public ModrinthService(IModManagerService? modManager = null)
    {
        _modManager = modManager ?? new ModManagerService();

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        _httpClient = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("CapeLandLauncher/2.0 (https://capeland.ru)");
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

    public async Task<ModrinthVersionInfo?> GetCompatibleVersionAsync(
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