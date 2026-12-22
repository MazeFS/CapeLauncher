#nullable enable
using CapeLandLauncher.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public sealed class ModpackService : IModpackService
{
    private readonly IInstanceService _instanceService;
    private readonly IModrinthService _modrinthService;
    private readonly IModManagerService _modManager;

    public ModpackService(
        IInstanceService instanceService,
        IModrinthService modrinthService,
        IModManagerService modManager)
    {
        _instanceService = instanceService;
        _modrinthService = modrinthService;
        _modManager = modManager;
    }

    public async Task<InstanceConfig> ImportFromMrpackAsync(
        string mrpackPath,
        string? customName = null,
        string group = "Мои сборки",
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report((5, "Чтение манифеста .mrpack..."));
        MrpackMetadata meta = await _modrinthService.ReadMrpackMetadataAsync(mrpackPath, cancellationToken);

        string name = string.IsNullOrWhiteSpace(customName) ? meta.Name : customName.Trim();
        InstanceConfig created = _instanceService.CreateInstance(
            name: name,
            minecraftVersion: meta.MinecraftVersion,
            loaderType: meta.LoaderType,
            loaderVersion: meta.LoaderVersion,
            group: string.IsNullOrWhiteSpace(group) ? "Мои сборки" : group.Trim(),
            enableCapeLandSkins: false,
            iconKey: meta.LoaderType.ToString().ToLowerInvariant());

        try
        {
            string instanceDir = _instanceService.GetInstanceDirectory(created.Id);
            await _modrinthService.InstallMrpackAsync(mrpackPath, instanceDir, progress, cancellationToken);
            return created;
        }
        catch
        {
            try
            {
                _instanceService.DeleteInstance(created);
            }
            catch (Exception cleanupEx)
            {
                Log.Catch(cleanupEx, "ModpackService:ImportRollback");
            }
            throw;
        }
    }

    public async Task<InstanceConfig> ImportFromModrinthAsync(
        string projectId,
        string? customName = null,
        string group = "Мои сборки",
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        progress?.Report((2, "Поиск актуальной версии на Modrinth..."));
        ModrinthVersionInfo? latest = await _modrinthService.GetLatestProjectVersionAsync(projectId, cancellationToken);
        if (latest == null)
            throw new Exception("Не найдена доступная версия сборки на Modrinth.");

        string tempMrpack = Path.Combine(Path.GetTempPath(), $"capeland_modpack_{Guid.NewGuid():N}.mrpack");
        try
        {
            var dlProgress = new Progress<(double Percent, string Status)>(p =>
            {
                progress?.Report((p.Percent * 0.25, p.Status));
            });

            await _modManager.DownloadFileAsync(latest.DownloadUrl, tempMrpack, dlProgress, cancellationToken);

            var installProgress = new Progress<(double Percent, string Status)>(p =>
            {
                progress?.Report((25 + p.Percent * 0.75, p.Status));
            });

            return await ImportFromMrpackAsync(tempMrpack, customName, group, installProgress, cancellationToken);
        }
        finally
        {
            try { if (File.Exists(tempMrpack)) File.Delete(tempMrpack); }
            catch (Exception ex) { Log.Catch(ex, "ModpackService:DeleteTempMrpack"); }
        }
    }

    public async Task ExportToMrpackAsync(
        InstanceConfig instance,
        string outputMrpackPath,
        bool includeResourcePacks = true,
        bool includeShaderPacks = true,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string instanceDir = _instanceService.GetInstanceDirectory(instance.Id);
        string modsDir = _instanceService.GetModsDirectory(instance.Id);

        progress?.Report((10, "Сканирование модов..."));

        var localJars = new List<(string FilePath, string FileName, string Sha1, long Size)>();
        if (Directory.Exists(modsDir))
        {
            foreach (string jar in Directory.GetFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string fileName = Path.GetFileName(jar);
                if (IsCapeLandManagedFile(fileName)) continue;

                string sha1 = await Task.Run(() => ComputeSha1Hex(jar), cancellationToken);
                long size = new FileInfo(jar).Length;
                localJars.Add((jar, fileName, sha1, size));
            }
        }

        progress?.Report((35, "Поиск модов на Modrinth..."));
        var hashes = localJars.Select(j => j.Sha1).ToList();
        var modrinthMatches = await _modrinthService.LookupVersionsBySha1Async(hashes, cancellationToken);

        var mrpackFiles = new List<object>();
        var nonModrinthJars = new List<(string FilePath, string FileName)>();

        foreach (var jar in localJars)
        {
            if (modrinthMatches.TryGetValue(jar.Sha1, out var info))
            {
                mrpackFiles.Add(new
                {
                    path = $"mods/{jar.FileName}",
                    hashes = new { sha1 = jar.Sha1.ToLowerInvariant() },
                    env = new { client = "required", server = "required" },
                    downloads = new[] { info.DownloadUrl },
                    fileSize = jar.Size
                });
            }
            else
            {
                nonModrinthJars.Add((jar.FilePath, jar.FileName));
            }
        }

        var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["minecraft"] = instance.MinecraftVersion
        };

        if (instance.LoaderType != ModLoaderType.Vanilla && !string.IsNullOrWhiteSpace(instance.LoaderVersion))
        {
            string depKey = instance.LoaderType switch
            {
                ModLoaderType.Fabric => "fabric-loader",
                ModLoaderType.Quilt => "quilt-loader",
                ModLoaderType.NeoForge => "neoforge",
                ModLoaderType.Forge => "forge",
                _ => string.Empty
            };
            if (!string.IsNullOrEmpty(depKey))
                dependencies[depKey] = instance.LoaderVersion;
        }

        var indexObj = new
        {
            formatVersion = 1,
            game = "minecraft",
            versionId = "1.0.0",
            name = instance.Name,
            summary = $"Экспортировано из CapeLand Launcher ({instance.MinecraftVersion})",
            dependencies,
            files = mrpackFiles
        };

        string indexJson = JsonSerializer.Serialize(indexObj, new JsonSerializerOptions { WriteIndented = true });

        progress?.Report((65, "Упаковка архива .mrpack..."));
        string? outDir = Path.GetDirectoryName(outputMrpackPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        string tempOut = outputMrpackPath + ".tmp";
        try
        {
            await Task.Run(() =>
            {
                using var archive = ZipFile.Open(tempOut, ZipArchiveMode.Create);

                var indexEntry = archive.CreateEntry("modrinth.index.json", CompressionLevel.Optimal);
                using (var writer = new StreamWriter(indexEntry.Open(), new UTF8Encoding(false)))
                {
                    writer.Write(indexJson);
                }

                foreach (var jar in nonModrinthJars)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    archive.CreateEntryFromFile(jar.FilePath, $"overrides/mods/{jar.FileName}", CompressionLevel.Optimal);
                }

                AddDirectoryToOverrides(archive, Path.Combine(instanceDir, "config"), "overrides/config", cancellationToken);

                string optionsFile = Path.Combine(instanceDir, "options.txt");
                if (File.Exists(optionsFile))
                    archive.CreateEntryFromFile(optionsFile, "overrides/options.txt", CompressionLevel.Optimal);

                if (includeResourcePacks)
                    AddDirectoryToOverrides(archive, Path.Combine(instanceDir, "resourcepacks"), "overrides/resourcepacks", cancellationToken);

                if (includeShaderPacks)
                    AddDirectoryToOverrides(archive, Path.Combine(instanceDir, "shaderpacks"), "overrides/shaderpacks", cancellationToken);
            }, cancellationToken);

            File.Move(tempOut, outputMrpackPath, overwrite: true);
            progress?.Report((100, "Готово!"));
        }
        catch
        {
            try { if (File.Exists(tempOut)) File.Delete(tempOut); } catch { }
            throw;
        }
    }

    private static void AddDirectoryToOverrides(
        ZipArchive archive,
        string sourceDir,
        string archivePrefix,
        CancellationToken ct)
    {
        if (!Directory.Exists(sourceDir)) return;

        foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            string rel = Path.GetRelativePath(sourceDir, file).Replace('\\', '/');
            archive.CreateEntryFromFile(file, $"{archivePrefix}/{rel}", CompressionLevel.Optimal);
        }
    }

    private static bool IsCapeLandManagedFile(string fileName) =>
        fileName.StartsWith("capeland-skins-", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("capeguard", StringComparison.OrdinalIgnoreCase);

    private static string ComputeSha1Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA1.HashData(fs)).ToLowerInvariant();
    }
}