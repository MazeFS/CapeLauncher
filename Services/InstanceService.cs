#nullable enable
using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Platform;

namespace CapeLandLauncher.Services;

public sealed class InstanceService : IInstanceService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly IModManagerService _modManager;

    public string RootPath { get; }
    public string SharedPath { get; }
    public string InstancesPath { get; }
    public string IconsPath { get; }
    public string ManagedModsCachePath { get; }

    public InstanceService(string rootGamePath, IModManagerService? modManager = null)
    {
        RootPath = Path.GetFullPath(rootGamePath);
        SharedPath = Path.Combine(RootPath, "shared");
        InstancesPath = Path.Combine(RootPath, "instances");
        IconsPath = Path.Combine(RootPath, "icons");
        ManagedModsCachePath = Path.Combine(SharedPath, "managed_mods");
        _modManager = modManager ?? new ModManagerService();

        Directory.CreateDirectory(SharedPath);
        Directory.CreateDirectory(InstancesPath);
        Directory.CreateDirectory(IconsPath);
        Directory.CreateDirectory(ManagedModsCachePath);
    }

    public string GetInstanceDirectory(string instanceId)
    {
        string safeId = SanitizeFolderId(instanceId);
        string full = Path.GetFullPath(Path.Combine(InstancesPath, safeId));
        if (!full.StartsWith(InstancesPath + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Некорректный идентификатор сборки.");
        return full;
    }

    public string GetModsDirectory(string instanceId) =>
        Path.Combine(GetInstanceDirectory(instanceId), "mods");

    public string? ResolveCustomIconFullPath(InstanceConfig instance)
    {
        if (string.IsNullOrWhiteSpace(instance.CustomIconPath)) return null;

        string centralPath = Path.Combine(IconsPath, Path.GetFileName(instance.CustomIconPath));
        if (File.Exists(centralPath)) return centralPath;

        string legacyLocalPath = Path.Combine(GetInstanceDirectory(instance.Id), instance.CustomIconPath);
        if (File.Exists(legacyLocalPath)) return legacyLocalPath;

        return null;
    }

    public List<string> GetSavedIconFiles()
    {
        if (!Directory.Exists(IconsPath)) return new List<string>();

        return Directory.GetFiles(IconsPath)
            .Where(f =>
            {
                string ext = Path.GetExtension(f).ToLowerInvariant();
                return ext is ".png" or ".jpg" or ".jpeg" or ".webp";
            })
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();
    }
    public IReadOnlyList<Uri> GetBuiltInIconAssets()
    {
        try
        {
            var assetsRoot = new Uri("avares://CapeLandLauncher/Assets");
            return AssetLoader.GetAssets(assetsRoot, null)
                .Where(u => u.AbsolutePath.Contains("/Assets/Icons/", StringComparison.OrdinalIgnoreCase))
                .Where(u =>
                {
                    string ext = Path.GetExtension(u.AbsolutePath).ToLowerInvariant();
                    return ext is ".png" or ".jpg" or ".jpeg" or ".webp";
                })
                .OrderBy(u => u.AbsolutePath, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "InstanceService:GetBuiltInIconAssets");
            return Array.Empty<Uri>();
        }
    }

    public Stream? OpenInstanceIconStream(InstanceConfig instance)
    {
        string? customPath = ResolveCustomIconFullPath(instance);
        if (!string.IsNullOrEmpty(customPath))
            return File.OpenRead(customPath);

        if (!string.IsNullOrWhiteSpace(instance.IconKey) &&
            instance.IconKey.StartsWith("preset:", StringComparison.OrdinalIgnoreCase))
        {
            string fileName = Uri.UnescapeDataString(Path.GetFileName(instance.IconKey["preset:".Length..]));
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                var presetUri = new Uri($"avares://CapeLandLauncher/Assets/Icons/{Uri.EscapeDataString(fileName)}");
                if (AssetLoader.Exists(presetUri))
                    return AssetLoader.Open(presetUri);
            }
        }

        var defaultUri = new Uri("avares://CapeLandLauncher/Assets/logo.png");
        return AssetLoader.Exists(defaultUri) ? AssetLoader.Open(defaultUri) : null;
    }

    public List<InstanceConfig> LoadAllInstances(bool includeHidden = false)
    {
        var list = new List<InstanceConfig>();
        if (!Directory.Exists(InstancesPath)) return list;

        foreach (string dir in Directory.GetDirectories(InstancesPath))
        {
            string configPath = Path.Combine(dir, "instance.json");
            if (!File.Exists(configPath)) continue;

            try
            {
                string json = File.ReadAllText(configPath, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<InstanceConfig>(json, JsonOptions);
                if (cfg == null) continue;

                if (string.IsNullOrWhiteSpace(cfg.Id))
                    cfg.Id = Path.GetFileName(dir);

                if (string.IsNullOrWhiteSpace(cfg.Group))
                    cfg.Group = cfg.IsOfficialServer ? "Официальные" : "Без группы";

                cfg.InstalledManagedMods ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                if (!includeHidden && cfg.IsHidden) continue;
                list.Add(cfg);
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "LoadAllInstances:Deserialize");
            }
        }

        return list
            .OrderByDescending(i => i.IsPinned)
            .ThenByDescending(i => i.IsOfficialServer)
            .ThenByDescending(i => i.LastPlayedUtc ?? DateTimeOffset.MinValue)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public List<string> GetAllGroups()
    {
        return LoadAllInstances(includeHidden: true)
            .Select(i => string.IsNullOrWhiteSpace(i.Group) ? "Без группы" : i.Group.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public InstanceConfig EnsureDefaultOfficialInstance(string mcVersion, string? fabricLoaderVersion)
    {
        const string officialId = "capeland-official";
        string dir = GetInstanceDirectory(officialId);
        string configPath = Path.Combine(dir, "instance.json");

        if (File.Exists(configPath))
        {
            try
            {
                var existing = JsonSerializer.Deserialize<InstanceConfig>(File.ReadAllText(configPath, Encoding.UTF8), JsonOptions);
                if (existing != null)
                {
                    existing.Id = officialId;
                    existing.Name = "CapeLand";
                    existing.IsOfficialServer = true;
                    existing.EnableCapeLandSkins = true;
                    existing.RequireCapeGuard = true;
                    existing.MinecraftVersion = mcVersion;
                    if (string.IsNullOrWhiteSpace(existing.Group))
                        existing.Group = "Официальные";
                    if (!string.IsNullOrWhiteSpace(fabricLoaderVersion))
                    {
                        existing.LoaderType = ModLoaderType.Fabric;
                        existing.LoaderVersion = fabricLoaderVersion;
                    }
                    SaveInstance(existing);
                    return existing;
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "EnsureDefaultOfficialInstance:DeserializeExisting");
            }
        }

        var official = new InstanceConfig
        {
            Id = officialId,
            Name = "CapeLand",
            Group = "Официальные",
            IsPinned = true,
            IsHidden = false,
            MinecraftVersion = mcVersion,
            LoaderType = ModLoaderType.Fabric,
            LoaderVersion = fabricLoaderVersion,
            IconKey = "capeland",
            IsOfficialServer = true,
            IsSetupCompleted = false,
            IncludeVisualMods = true,
            IncludeShaders = true,
            IncludeResourcePacks = true,
            IncludeEmotes = true,
            AutoConnectServer = "mc.capeland.ru:25565",
            EnableCapeLandSkins = true,
            RequireCapeGuard = true
        };

        Directory.CreateDirectory(Path.Combine(dir, "mods"));
        Directory.CreateDirectory(Path.Combine(dir, "config"));
        SaveInstance(official);
        return official;
    }

    public InstanceConfig CreateInstance(
        string name,
        string minecraftVersion,
        ModLoaderType loaderType,
        string? loaderVersion,
        string group = "Без группы",
        bool enableCapeLandSkins = true,
        string iconKey = "default",
        byte[]? customIconBytes = null)
    {
        string cleanName = string.IsNullOrWhiteSpace(name) ? $"Minecraft {minecraftVersion}" : name.Trim();
        string baseId = SanitizeFolderId(cleanName);
        if (string.Equals(baseId, "capeland-official", StringComparison.OrdinalIgnoreCase))
            baseId = "capeland-custom";

        string uniqueId = baseId;
        int suffix = 1;

        while (Directory.Exists(Path.Combine(InstancesPath, uniqueId)))
        {
            uniqueId = $"{baseId}-{suffix++}";
        }

        string dir = GetInstanceDirectory(uniqueId);
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(Path.Combine(dir, "mods"));
        Directory.CreateDirectory(Path.Combine(dir, "config"));

        var config = new InstanceConfig
        {
            Id = uniqueId,
            Name = cleanName,
            Group = string.IsNullOrWhiteSpace(group) ? "Без группы" : group.Trim(),
            IsPinned = false,
            IsHidden = false,
            MinecraftVersion = minecraftVersion,
            LoaderType = loaderType,
            LoaderVersion = loaderType == ModLoaderType.Vanilla ? null : loaderVersion,
            IconKey = iconKey,
            IsOfficialServer = false,
            IsSetupCompleted = true,
            EnableCapeLandSkins = loaderType != ModLoaderType.Vanilla && enableCapeLandSkins,
            RequireCapeGuard = false
        };

        if (customIconBytes != null && customIconBytes.Length > 0)
        {
            config.CustomIconPath = SaveIconToCentralFolder(customIconBytes);
        }

        SaveInstance(config);
        return config;
    }

    public string SaveIconToCentralFolder(byte[] imageBytes)
    {
        Directory.CreateDirectory(IconsPath);
        string hash = Convert.ToHexString(SHA1.HashData(imageBytes)).ToLowerInvariant()[..16];
        string fileName = $"icon_{hash}.png";
        string fullPath = Path.Combine(IconsPath, fileName);
        if (!File.Exists(fullPath))
        {
            File.WriteAllBytes(fullPath, imageBytes);
        }
        return fileName;
    }

    public void SetCustomIcon(InstanceConfig config, byte[]? imageBytes)
    {
        if (imageBytes == null || imageBytes.Length == 0)
        {
            config.CustomIconPath = null;
        }
        else
        {
            config.CustomIconPath = SaveIconToCentralFolder(imageBytes);
        }

        SaveInstance(config);
    }

    public void SetCustomIconFileName(InstanceConfig config, string? fileName)
    {
        config.CustomIconPath = string.IsNullOrWhiteSpace(fileName) ? null : Path.GetFileName(fileName);
        SaveInstance(config);
    }

    public void SetPinned(InstanceConfig config, bool isPinned)
    {
        config.IsPinned = isPinned;
        SaveInstance(config);
    }

    public void SetHidden(InstanceConfig config, bool isHidden)
    {
        config.IsHidden = isHidden;
        SaveInstance(config);
    }

    public void SaveInstance(InstanceConfig config)
    {
        string dir = GetInstanceDirectory(config.Id);
        Directory.CreateDirectory(dir);

        string targetPath = Path.Combine(dir, "instance.json");
        string tmpPath = targetPath + ".tmp";
        string json = JsonSerializer.Serialize(config, JsonOptions);

        File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
        File.Move(tmpPath, targetPath, overwrite: true);
    }

    public void DeleteInstance(InstanceConfig config)
    {
        if (config.IsOfficialServer)
            throw new InvalidOperationException("Официальную сборку CapeLand нельзя удалить — её можно только скрыть.");

        string dir = GetInstanceDirectory(config.Id);
        if (!Directory.Exists(dir)) return;

        // Use EnumerateFiles to avoid loading all paths into memory at once
        // Limit to 10000 files as safety measure
        int fileCount = 0;
        const int MaxFiles = 10000;
        foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (fileCount++ >= MaxFiles) break;
            try { File.SetAttributes(file, FileAttributes.Normal); }
            catch (Exception ex) { Log.Catch(ex, "DeleteInstance:SetAttributes"); }
        }

        for (int i = 0; i < 3; i++)
        {
            try
            {
                Directory.Delete(dir, true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(150);
            }
        }
    }

    public void RecordPlayTime(InstanceConfig config, TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds > 1)
        {
            config.TotalPlayTimeSeconds += (long)elapsed.TotalSeconds;
        }
        config.LastPlayedUtc = DateTimeOffset.UtcNow;
        SaveInstance(config);
    }

    public async Task SyncManagedModsAsync(
        InstanceConfig instance,
        IReadOnlyList<ManagedModInfo> availableMods,
        IModrinthService? modrinthService = null,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string instanceDir = GetInstanceDirectory(instance.Id);
        string modsDir = GetModsDirectory(instance.Id);
        Directory.CreateDirectory(modsDir);

        if (instance.LoaderType == ModLoaderType.Vanilla)
        {
            RemoveAllManagedMods(instance, modsDir);
            SaveInstance(instance);
            return;
        }

        bool needsGuard = instance.IsOfficialServer || instance.RequireCapeGuard;

        if (instance.IsOfficialServer)
        {
            CleanupPrefixFiles(modsDir, "CustomSkinLoader", null);
            await SyncSingleManagedModAsync(instance, modsDir, "skins", true, availableMods, progress, cancellationToken);
        }
        else if (instance.EnableCapeLandSkins)
        {
            RemoveManagedModKey(instance, modsDir, "skins");
            CleanupPrefixFiles(modsDir, "capeland-skins-", null);
            await EnsureCustomSkinLoaderAsync(instance, instanceDir, modsDir, modrinthService, progress, cancellationToken);
        }
        else
        {
            RemoveManagedModKey(instance, modsDir, "skins");
            CleanupPrefixFiles(modsDir, "capeland-skins-", null);
            CleanupPrefixFiles(modsDir, "CustomSkinLoader", null);
        }

        await SyncSingleManagedModAsync(instance, modsDir, "capeguard", needsGuard, availableMods, progress, cancellationToken);

        SaveInstance(instance);
    }

    private async Task EnsureCustomSkinLoaderAsync(
        InstanceConfig instance,
        string instanceDir,
        string modsDir,
        IModrinthService? modrinthService,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken cancellationToken)
    {
        await EnsureCustomSkinLoaderConfigAsync(instanceDir, cancellationToken);

        bool hasCslJar = Directory.GetFiles(modsDir, "CustomSkinLoader*.jar").Length > 0 ||
                         Directory.GetFiles(modsDir, "CustomSkinLoader*.jar.disabled").Length > 0;
        if (hasCslJar || modrinthService == null) return;

        try
        {
            string loaderStr = instance.LoaderType.ToString().ToLowerInvariant();
            var versionInfo = await modrinthService.GetCompatibleVersionAsync(
                "customskinloader",
                instance.MinecraftVersion,
                loaderStr,
                ModrinthProjectType.Mod,
                cancellationToken);

            if (versionInfo != null)
            {
                string destPath = Path.Combine(modsDir, versionInfo.FileName);
                progress?.Report((0, $"Скачивание CustomSkinLoader для {instance.MinecraftVersion}..."));
                await _modManager.DownloadFileAsync(versionInfo.DownloadUrl, destPath, null, cancellationToken);
                instance.InstalledManagedMods["skins"] = versionInfo.FileName;
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "EnsureCustomSkinLoaderAsync:DownloadCSL");
        }
    }

    private static async Task EnsureCustomSkinLoaderConfigAsync(string instanceDir, CancellationToken cancellationToken)
    {
        string cslDir = Path.Combine(instanceDir, "CustomSkinLoader");
        Directory.CreateDirectory(cslDir);
        string cslConfigPath = Path.Combine(cslDir, "CustomSkinLoader.json");

        if (!File.Exists(cslConfigPath))
        {
            string defaultJson = "{\n" +
                                 "  \"enable\": true,\n" +
                                 "  \"enableDynamicSkull\": true,\n" +
                                 "  \"enableTransparentSkin\": true,\n" +
                                 "  \"enableCape\": true,\n" +
                                 "  \"forceLoadAllTextures\": true,\n" +
                                 "  \"loadlist\": [\n" +
                                 "    {\n" +
                                 "      \"name\": \"CapeLand\",\n" +
                                 "      \"type\": \"Legacy\",\n" +
                                 "      \"userAgent\": \"CapeLandLauncher/2.0\",\n" +
                                 "      \"checkPNG\": false,\n" +
                                 "      \"model\": \"auto\",\n" +
                                 "      \"skin\": \"https://capeland.ru/skins/{USERNAME}.png\",\n" +
                                 "      \"cape\": \"https://capeland.ru/capes/{USERNAME}.png\"\n" +
                                 "    }\n" +
                                 "  ]\n" +
                                 "}\n";

            await File.WriteAllTextAsync(cslConfigPath, defaultJson, new UTF8Encoding(false), cancellationToken);
            return;
        }

        try
        {
            string existingRaw = await File.ReadAllTextAsync(cslConfigPath, Encoding.UTF8, cancellationToken);
            if (existingRaw.Contains("capeland.ru", StringComparison.OrdinalIgnoreCase))
                return;

            var node = System.Text.Json.Nodes.JsonNode.Parse(existingRaw)?.AsObject();
            if (node == null) return;

            var loadlist = node["loadlist"] as System.Text.Json.Nodes.JsonArray ?? new System.Text.Json.Nodes.JsonArray();
            var capeLandEntry = new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = "CapeLand",
                ["type"] = "Legacy",
                ["userAgent"] = "CapeLandLauncher/2.0",
                ["checkPNG"] = false,
                ["model"] = "auto",
                ["skin"] = "https://capeland.ru/skins/{USERNAME}.png",
                ["cape"] = "https://capeland.ru/capes/{USERNAME}.png"
            };

            loadlist.Insert(0, capeLandEntry);
            node["loadlist"] = loadlist;
            node["enable"] = true;
            node["enableCape"] = true;

            string updated = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            string tmp = cslConfigPath + ".tmp";
            await File.WriteAllTextAsync(tmp, updated, new UTF8Encoding(false), cancellationToken);
            File.Move(tmp, cslConfigPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "EnsureCustomSkinLoaderConfigAsync:Merge");
        }
    }

    private async Task SyncSingleManagedModAsync(
        InstanceConfig instance,
        string modsDir,
        string modKey,
        bool isRequired,
        IReadOnlyList<ManagedModInfo> availableMods,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken cancellationToken)
    {
        if (!isRequired)
        {
            RemoveManagedModKey(instance, modsDir, modKey);
            return;
        }

        ManagedModInfo? mod = SelectBestManagedMod(availableMods, modKey, instance.MinecraftVersion);
        if (mod == null || mod.DownloadUrls.Length == 0) return;

        string cachedModPath = Path.Combine(ManagedModsCachePath, mod.FileName);
        bool cacheValid = IsFileValid(cachedModPath, mod.Sha1);

        if (!cacheValid)
        {
            progress?.Report((0, $"Обновление модуля {mod.Key} ({mod.Version})..."));
            await DownloadWithFallbackAsync(cachedModPath, mod.DownloadUrls, mod.Sha1, cancellationToken);
        }

        if (instance.InstalledManagedMods.TryGetValue(modKey, out string? previousFileName) &&
            !string.IsNullOrWhiteSpace(previousFileName) &&
            !string.Equals(previousFileName, mod.FileName, StringComparison.OrdinalIgnoreCase))
        {
            TryDeleteFile(Path.Combine(modsDir, previousFileName));
            TryDeleteFile(Path.Combine(modsDir, previousFileName + ".disabled"));
        }

        if (string.Equals(modKey, "skins", StringComparison.OrdinalIgnoreCase))
        {
            CleanupPrefixFiles(modsDir, "capeland-skins-", mod.FileName);
        }
        else if (string.Equals(modKey, "capeguard", StringComparison.OrdinalIgnoreCase))
        {
            CleanupPrefixFiles(modsDir, "capeguard", mod.FileName);
        }

        string destModPath = Path.Combine(modsDir, mod.FileName);
        string disabledDestModPath = destModPath + ".disabled";
        if (File.Exists(disabledDestModPath))
        {
            TryDeleteFile(disabledDestModPath);
        }

        if (!FilesMatchByHash(cachedModPath, destModPath))
        {
            File.Copy(cachedModPath, destModPath, overwrite: true);
        }

        instance.InstalledManagedMods[modKey] = mod.FileName;
    }

    private static void CleanupPrefixFiles(string modsDir, string prefix, string? keepFileName)
    {
        if (!Directory.Exists(modsDir)) return;

        foreach (string file in Directory.GetFiles(modsDir))
        {
            string name = Path.GetFileName(file);
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!string.IsNullOrEmpty(keepFileName) &&
                string.Equals(name, keepFileName, StringComparison.OrdinalIgnoreCase))
                continue;

            TryDeleteFile(file);
        }
    }

    private static ManagedModInfo? SelectBestManagedMod(
        IReadOnlyList<ManagedModInfo> availableMods,
        string modKey,
        string mcVersion)
    {
        var candidates = availableMods
            .Where(m => string.Equals(m.Key, modKey, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (candidates.Count == 0) return null;

        var exactOrPrefix = candidates.FirstOrDefault(m =>
            !string.IsNullOrWhiteSpace(m.SupportedMcPrefix) &&
            mcVersion.StartsWith(m.SupportedMcPrefix, StringComparison.OrdinalIgnoreCase));

        return exactOrPrefix ?? candidates.FirstOrDefault(m => string.IsNullOrWhiteSpace(m.SupportedMcPrefix));
    }

    private async Task DownloadWithFallbackAsync(
        string destPath,
        string[] urls,
        string? expectedSha1,
        CancellationToken cancellationToken)
    {
        Exception? lastEx = null;
        foreach (string url in urls)
        {
            if (string.IsNullOrWhiteSpace(url)) continue;
            try
            {
                await _modManager.DownloadFileAsync(url, destPath, null, cancellationToken);
                if (IsFileValid(destPath, expectedSha1)) return;
                TryDeleteFile(destPath);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastEx = ex;
                TryDeleteFile(destPath);
            }
        }

        throw lastEx ?? new Exception($"Не удалось скачать обязательный модуль {Path.GetFileName(destPath)}.");
    }

    private static void RemoveAllManagedMods(InstanceConfig instance, string modsDir)
    {
        foreach (string key in instance.InstalledManagedMods.Keys.ToList())
        {
            RemoveManagedModKey(instance, modsDir, key);
        }
    }

    private static void RemoveManagedModKey(InstanceConfig instance, string modsDir, string modKey)
    {
        if (instance.InstalledManagedMods.TryGetValue(modKey, out string? fileName))
        {
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                TryDeleteFile(Path.Combine(modsDir, fileName));
                TryDeleteFile(Path.Combine(modsDir, fileName + ".disabled"));
            }
            instance.InstalledManagedMods.Remove(modKey);
        }
    }

    public List<LocalModEntry> GetInstalledMods(InstanceConfig instance)
    {
        string modsDir = GetModsDirectory(instance.Id);
        if (!Directory.Exists(modsDir)) return new List<LocalModEntry>();

        var managedNames = new HashSet<string>(instance.InstalledManagedMods.Values, StringComparer.OrdinalIgnoreCase);
        var result = new List<LocalModEntry>();

        foreach (string file in Directory.GetFiles(modsDir))
        {
            string name = Path.GetFileName(file);
            bool isEnabled = name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            bool isDisabled = name.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase);
            if (!isEnabled && !isDisabled) continue;

            string baseName = isDisabled ? name[..^".disabled".Length] : name;
            bool isManaged = managedNames.Contains(baseName);
            long size = new FileInfo(file).Length;

            result.Add(new LocalModEntry(name, file, isEnabled, isManaged, size));
        }

        return result
            .OrderByDescending(m => m.IsManaged)
            .ThenBy(m => m.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool ToggleModEnabled(InstanceConfig instance, string fileName)
    {
        string modsDir = GetModsDirectory(instance.Id);
        string currentPath = Path.Combine(modsDir, fileName);
        if (!File.Exists(currentPath)) return false;

        string targetPath;
        if (fileName.EndsWith(".jar.disabled", StringComparison.OrdinalIgnoreCase))
        {
            targetPath = Path.Combine(modsDir, fileName[..^".disabled".Length]);
        }
        else if (fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            if (instance.IsOfficialServer && instance.InstalledManagedMods.Values.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                return false;

            targetPath = currentPath + ".disabled";
        }
        else
        {
            return false;
        }

        File.Move(currentPath, targetPath, overwrite: true);
        return true;
    }

    public bool DeleteMod(InstanceConfig instance, string fileName)
    {
        string modsDir = GetModsDirectory(instance.Id);
        string baseName = fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^".disabled".Length]
            : fileName;

        if (instance.IsOfficialServer && instance.InstalledManagedMods.Values.Contains(baseName, StringComparer.OrdinalIgnoreCase))
            return false;

        string fullPath = Path.Combine(modsDir, fileName);
        if (!File.Exists(fullPath)) return false;

        TryDeleteFile(fullPath);
        return true;
    }

    public List<LocalWorldEntry> GetInstalledWorlds(InstanceConfig instance)
    {
        string savesDir = Path.Combine(GetInstanceDirectory(instance.Id), "saves");
        if (!Directory.Exists(savesDir)) return new List<LocalWorldEntry>();

        var result = new List<LocalWorldEntry>();
        foreach (string dir in Directory.GetDirectories(savesDir))
        {
            try
            {
                var info = new DirectoryInfo(dir);
                long size = GetDirectorySize(dir);
                result.Add(new LocalWorldEntry(info.Name, info.FullName, size, info.LastWriteTime));
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "GetInstalledWorlds:Enumerate");
            }
        }

        return result.OrderByDescending(w => w.LastModified).ToList();
    }

    public void DeleteWorld(InstanceConfig instance, string folderName)
    {
        string savesDir = Path.Combine(GetInstanceDirectory(instance.Id), "saves");
        string full = Path.GetFullPath(Path.Combine(savesDir, folderName));
        if (!full.StartsWith(savesDir + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return;

        if (Directory.Exists(full))
        {
            Directory.Delete(full, true);
        }
    }

    public async Task<string> ReadLatestLogAsync(InstanceConfig instance, int maxLines = 250)
    {
        string instanceDir = GetInstanceDirectory(instance.Id);
        string[] candidates =
        {
            Path.Combine(instanceDir, "logs", "latest.log"),
            Path.Combine(instanceDir, "launcher_crash.log"),
            Path.Combine(instanceDir, "launcher_game.log")
        };

        foreach (string path in candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                return await Task.Run(() =>
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    if (fs.Length == 0) return "Лог пуст.";

                    long maxBytesToRead = 128 * 1024;
                    long startPos = Math.Max(0, fs.Length - maxBytesToRead);
                    fs.Seek(startPos, SeekOrigin.Begin);

                    using var reader = new StreamReader(fs, Encoding.UTF8);
                    string raw = reader.ReadToEnd();

                    var lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    var tail = lines.TakeLast(maxLines);

                    string notice = startPos > 0
                        ? $"[Показаны последние {maxLines} строк лога. Полный файл: {Path.GetFileName(path)}]\n\n"
                        : string.Empty;

                    return notice + string.Join(Environment.NewLine, tail);
                });
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "ReadLatestLogAsync:ReadFile");
            }
        }

        return "Логи пока отсутствуют. Запустите сборку хотя бы один раз.";
    }
    public InstanceStatsSummary GetInstanceStats(InstanceConfig instance)
    {
        long mobsKilled = 0;
        long blocksBroken = 0;
        long blocksPlaced = 0;
        long worldPlayTimeTicks = 0;

        try
        {
            string savesDir = Path.Combine(GetInstanceDirectory(instance.Id), "saves");
            if (Directory.Exists(savesDir))
            {
                foreach (string worldDir in Directory.GetDirectories(savesDir))
                {
                    string[] statsDirs =
                    {
                        Path.Combine(worldDir, "players", "stats"),
                        Path.Combine(worldDir, "stats")
                    };

                    foreach (string statsDir in statsDirs)
                    {
                        if (!Directory.Exists(statsDir)) continue;

                        foreach (string statFile in Directory.GetFiles(statsDir, "*.json"))
                        {
                            try
                            {
                                using var doc = JsonDocument.Parse(File.ReadAllText(statFile, Encoding.UTF8));
                                if (!doc.RootElement.TryGetProperty("stats", out var statsRoot) ||
                                    statsRoot.ValueKind != JsonValueKind.Object)
                                    continue;

                                if (statsRoot.TryGetProperty("minecraft:mined", out var mined) && mined.ValueKind == JsonValueKind.Object)
                                {
                                    foreach (var prop in mined.EnumerateObject())
                                    {
                                        if (prop.Value.TryGetInt64(out long v)) blocksBroken += v;
                                    }
                                }

                                if (statsRoot.TryGetProperty("minecraft:used", out var used) && used.ValueKind == JsonValueKind.Object)
                                {
                                    foreach (var prop in used.EnumerateObject())
                                    {
                                        if (IsNonBlockUsageItem(prop.Name)) continue;
                                        if (prop.Value.TryGetInt64(out long v)) blocksPlaced += v;
                                    }
                                }

                                long fileMobKills = 0;
                                if (statsRoot.TryGetProperty("minecraft:custom", out var custom) && custom.ValueKind == JsonValueKind.Object)
                                {
                                    if (custom.TryGetProperty("minecraft:mob_kills", out var mk) && mk.TryGetInt64(out long mkVal))
                                        fileMobKills = mkVal;

                                    if (custom.TryGetProperty("minecraft:play_time", out var pt) && pt.TryGetInt64(out long ptVal))
                                        worldPlayTimeTicks += ptVal;
                                    else if (custom.TryGetProperty("minecraft:play_one_minute", out var pom) && pom.TryGetInt64(out long pomVal))
                                        worldPlayTimeTicks += pomVal;
                                }

                                if (fileMobKills == 0 && statsRoot.TryGetProperty("minecraft:killed", out var killed) && killed.ValueKind == JsonValueKind.Object)
                                {
                                    foreach (var prop in killed.EnumerateObject())
                                    {
                                        if (prop.Value.TryGetInt64(out long v)) fileMobKills += v;
                                    }
                                }

                                mobsKilled += fileMobKills;
                            }
                            catch (Exception ex)
                            {
                                Log.Catch(ex, "GetInstanceStats:ParseStatFile");
                            }
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "GetInstanceStats:Outer");
        }

        long playSeconds = instance.TotalPlayTimeSeconds > 0
            ? instance.TotalPlayTimeSeconds
            : worldPlayTimeTicks / 20;

        return new InstanceStatsSummary(playSeconds, mobsKilled, blocksPlaced, blocksBroken);
    }

    private static bool IsNonBlockUsageItem(string itemId)
    {
        return itemId.EndsWith("_sword", StringComparison.Ordinal) ||
               itemId.EndsWith("_pickaxe", StringComparison.Ordinal) ||
               itemId.EndsWith("_axe", StringComparison.Ordinal) ||
               itemId.EndsWith("_shovel", StringComparison.Ordinal) ||
               itemId.EndsWith("_hoe", StringComparison.Ordinal) ||
               itemId.EndsWith("_potion", StringComparison.Ordinal) ||
               itemId.EndsWith("_bucket", StringComparison.Ordinal) ||
               itemId.Contains("bow", StringComparison.Ordinal) ||
               itemId.Contains("shield", StringComparison.Ordinal) ||
               itemId.Contains("shears", StringComparison.Ordinal) ||
               itemId.Contains("flint_and_steel", StringComparison.Ordinal) ||
               itemId.Contains("ender_pearl", StringComparison.Ordinal) ||
               itemId.Contains("firework_rocket", StringComparison.Ordinal) ||
               itemId.Contains("fishing_rod", StringComparison.Ordinal) ||
               itemId.Contains("apple", StringComparison.Ordinal) ||
               itemId.Contains("bread", StringComparison.Ordinal) ||
               itemId.Contains("cooked_", StringComparison.Ordinal) ||
               itemId.Contains("steak", StringComparison.Ordinal);
    }

    private static long GetDirectorySize(string path)
    {
        long total = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; }
                catch (Exception ex) { Log.Catch(ex, "GetDirectorySize:FileInfo"); }
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "GetDirectorySize:Enumerate");
        }
        return total;
    }

    private static bool IsFileValid(string filePath, string? expectedSha1)
    {
        if (!File.Exists(filePath)) return false;
        if (new FileInfo(filePath).Length == 0) return false;
        if (string.IsNullOrWhiteSpace(expectedSha1)) return true;

        return string.Equals(ComputeSha1Hex(filePath), expectedSha1, StringComparison.OrdinalIgnoreCase);
    }

    private static bool FilesMatchByHash(string fileA, string fileB)
    {
        if (!File.Exists(fileA) || !File.Exists(fileB)) return false;
        if (new FileInfo(fileA).Length != new FileInfo(fileB).Length) return false;
        return string.Equals(ComputeSha1Hex(fileA), ComputeSha1Hex(fileB), StringComparison.Ordinal);
    }

    private static string ComputeSha1Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA1.HashData(fs));
    }

    private static string SanitizeFolderId(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim().ToLowerInvariant())
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_')
                sb.Append(c);
            else if (char.IsWhiteSpace(c) || c == '.')
                sb.Append('-');
        }

        string cleaned = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(cleaned) ? "instance" : cleaned;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Catch(ex, "TryDeleteFile"); }
    }
}