using CapeLandLauncher.Models;
using CapeLandLauncher.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    public List<LocalModEntry> GetInstalledResourcePacks(InstanceConfig instance) => ScanPacks(instance, "resourcepacks");

    public bool ToggleResourcePackEnabled(InstanceConfig instance, string fileName)
    {
        string dir = Path.Combine(GetInstanceDirectory(instance.Id), "resourcepacks");
        return TogglePackFile(dir, fileName);
    }

    public bool DeleteResourcePack(InstanceConfig instance, string fileName)
    {
        string dir = Path.Combine(GetInstanceDirectory(instance.Id), "resourcepacks");
        return DeletePackFile(dir, fileName);
    }

    public List<LocalModEntry> GetInstalledShaderPacks(InstanceConfig instance) => ScanPacks(instance, "shaderpacks");

    public bool ToggleShaderPackEnabled(InstanceConfig instance, string fileName)
    {
        string dir = Path.Combine(GetInstanceDirectory(instance.Id), "shaderpacks");
        return TogglePackFile(dir, fileName);
    }

    public bool DeleteShaderPack(InstanceConfig instance, string fileName)
    {
        string dir = Path.Combine(GetInstanceDirectory(instance.Id), "shaderpacks");
        return DeletePackFile(dir, fileName);
    }

    private static string StripMinecraftFormatting(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string cleaned = Regex.Replace(raw, @"[§\u00A7][0-9a-fk-orA-FK-OR]", string.Empty);
        cleaned = Regex.Replace(cleaned, @"[\r\n\t]+", " ");
        return cleaned.Trim();
    }

    private static string CleanPackTitle(string rawFileName)
    {
        string name = Path.GetFileNameWithoutExtension(rawFileName);
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            name = Path.GetFileNameWithoutExtension(name);

        name = StripMinecraftFormatting(name);
        name = name.Replace('_', ' ').Replace('-', ' ');
        name = Regex.Replace(name, @"\s+", " ");
        return name.Trim();
    }

    private List<LocalModEntry> ScanPacks(InstanceConfig instance, string folder)
    {
        string instanceDir = GetInstanceDirectory(instance.Id);
        return ScanLocalPacks(Path.Combine(instanceDir, folder), instanceDir);
    }

    private static List<LocalModEntry> ScanLocalPacks(string targetDir, string instanceDir)
    {
        var result = new List<LocalModEntry>();
        if (!Directory.Exists(targetDir)) return result;

        foreach (string file in Directory.GetFiles(targetDir))
        {
            string name = Path.GetFileName(file);
            bool isZip = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            bool isDisabled = name.EndsWith(".zip.disabled", StringComparison.OrdinalIgnoreCase);
            if (!isZip && !isDisabled) continue;

            string baseName = isDisabled ? name[..^".disabled".Length] : name;
            long size = new FileInfo(file).Length;
            var (desc, version, iconBytes) = ExtractPackMetadata(file, isZip || isDisabled, instanceDir);

            string title = CleanPackTitle(baseName);
            string? versionText = !string.IsNullOrWhiteSpace(version) ? version : (desc != null && desc.Length <= 30 ? desc : null);

            result.Add(new LocalModEntry(name, file, isZip, false, size, title, versionText, iconBytes));
        }

        foreach (string subDir in Directory.GetDirectories(targetDir))
        {
            string name = Path.GetFileName(subDir);
            bool isDisabled = name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase);
            string baseName = isDisabled ? name[..^".disabled".Length] : name;
            long size = GetDirectorySize(subDir);
            var (desc, version, iconBytes) = ExtractDirectoryPackMetadata(subDir, instanceDir);

            string title = CleanPackTitle(baseName);
            string? versionText = !string.IsNullOrWhiteSpace(version) ? version : (desc != null && desc.Length <= 30 ? desc : null);

            result.Add(new LocalModEntry(name, subDir, !isDisabled, false, size, title, versionText, iconBytes));
        }

        return result.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static (string? Description, string? Version, byte[]? IconBytes) ExtractPackMetadata(string zipPath, bool isZip, string instanceDir)
    {
        if (!isZip || !File.Exists(zipPath) || new FileInfo(zipPath).Length < 64)
            return (null, null, null);

        try
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
            string? desc = null;
            string? version = null;
            byte[]? iconBytes = null;

            var mcmetaEntry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, "pack.mcmeta", StringComparison.OrdinalIgnoreCase));

            if (mcmetaEntry != null)
            {
                try
                {
                    using var s = mcmetaEntry.Open();
                    using var doc = JsonDocument.Parse(s);
                    if (doc.RootElement.TryGetProperty("pack", out var pack))
                    {
                        if (pack.TryGetProperty("description", out var dp))
                        {
                            string? rawDesc = dp.ValueKind switch
                            {
                                JsonValueKind.String => dp.GetString(),
                                JsonValueKind.Object when dp.TryGetProperty("text", out var tp) => tp.GetString(),
                                _ => null
                            };
                            if (!string.IsNullOrWhiteSpace(rawDesc))
                                desc = StripMinecraftFormatting(rawDesc);
                        }
                        if (pack.TryGetProperty("pack_format", out var pf))
                            version = $"v{pf}";
                    }
                }
                catch { }
            }

            var iconEntry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.FullName, "pack.png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.FullName, "icon.png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.FullName, "shaders/pack.png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(e.FullName, "shaders/icon.png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(e.FullName), "pack.png", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(e.FullName), "icon.png", StringComparison.OrdinalIgnoreCase));

            if (iconEntry != null && iconEntry.Length < 4 * 1024 * 1024)
            {
                using var ms = new MemoryStream();
                using var es = iconEntry.Open();
                es.CopyTo(ms);
                iconBytes = ms.ToArray();
            }

            if (iconBytes == null)
            {
                string fileName = Path.GetFileName(zipPath);
                if (fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                    fileName = fileName[..^".disabled".Length];
                string cachedIcon = Path.Combine(instanceDir, ".cache", "icons", $"{fileName}.png");
                if (File.Exists(cachedIcon))
                {
                    try { iconBytes = File.ReadAllBytes(cachedIcon); } catch { }
                }
            }

            return (desc, version, iconBytes);
        }
        catch
        {
            return (null, null, null);
        }
    }

    private static (string? Description, string? Version, byte[]? IconBytes) ExtractDirectoryPackMetadata(string dirPath, string instanceDir)
    {
        try
        {
            string mcmeta = Path.Combine(dirPath, "pack.mcmeta");
            string? desc = null;
            string? version = null;
            if (File.Exists(mcmeta))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(mcmeta));
                if (doc.RootElement.TryGetProperty("pack", out var pack))
                {
                    if (pack.TryGetProperty("description", out var dp))
                    {
                        string? rawDesc = dp.ValueKind switch
                        {
                            JsonValueKind.String => dp.GetString(),
                            JsonValueKind.Object when dp.TryGetProperty("text", out var tp) => tp.GetString(),
                            _ => null
                        };
                        if (!string.IsNullOrWhiteSpace(rawDesc))
                            desc = StripMinecraftFormatting(rawDesc);
                    }
                    if (pack.TryGetProperty("pack_format", out var pf))
                        version = $"v{pf}";
                }
            }

            string[] iconCandidates =
            {
                Path.Combine(dirPath, "pack.png"),
                Path.Combine(dirPath, "icon.png"),
                Path.Combine(dirPath, "shaders", "pack.png"),
                Path.Combine(dirPath, "shaders", "icon.png")
            };

            byte[]? iconBytes = null;
            foreach (string ic in iconCandidates)
            {
                if (File.Exists(ic))
                {
                    try { iconBytes = File.ReadAllBytes(ic); break; } catch { }
                }
            }

            if (iconBytes == null)
            {
                string dirName = Path.GetFileName(dirPath);
                if (dirName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                    dirName = dirName[..^".disabled".Length];
                string cachedIcon = Path.Combine(instanceDir, ".cache", "icons", $"{dirName}.png");
                if (File.Exists(cachedIcon))
                {
                    try { iconBytes = File.ReadAllBytes(cachedIcon); } catch { }
                }
            }

            return (desc, version, iconBytes);
        }
        catch
        {
            return (null, null, null);
        }
    }

    private static bool TogglePackFile(string targetDir, string fileName)
    {
        string currentPath = Path.Combine(targetDir, fileName);
        if (!File.Exists(currentPath) && !Directory.Exists(currentPath)) return false;

        string targetPath = fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(targetDir, fileName[..^".disabled".Length])
            : currentPath + ".disabled";

        if (File.Exists(currentPath))
            File.Move(currentPath, targetPath, overwrite: true);
        else if (Directory.Exists(currentPath))
            Directory.Move(currentPath, targetPath);

        return true;
    }

    private static bool DeletePackFile(string targetDir, string fileName)
    {
        string fullPath = Path.Combine(targetDir, fileName);
        if (File.Exists(fullPath))
        {
            TryDeleteFile(fullPath);
            return true;
        }
        if (Directory.Exists(fullPath))
        {
            try { Directory.Delete(fullPath, true); return true; } catch { }
        }
        return false;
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

        FileSystemUtil.DeleteDirectoryWithRetry(dir, "DeleteInstance");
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

    private static string? GetPreferredCslTag(ModLoaderType loaderType, string mcVersion)
    {
        if (loaderType == ModLoaderType.NeoForge && string.Equals(mcVersion, "1.20.1", StringComparison.OrdinalIgnoreCase))
            return "ForgeV2";

        if (loaderType != ModLoaderType.Forge) return null;

        string[] parts = mcVersion.Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[0], out int major) && major == 1 && int.TryParse(parts[1], out int minor))
        {
            int patch = parts.Length >= 3 && int.TryParse(parts[2], out int p) ? p : 0;
            if (minor is >= 8 and <= 16) return "ForgeV1";
            if ((minor is >= 17 and <= 19) || (minor == 20 && patch <= 4)) return "ForgeV2";
        }

        return null;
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

        string? preferredTag = GetPreferredCslTag(instance.LoaderType, instance.MinecraftVersion);
        if (!string.IsNullOrEmpty(preferredTag))
        {
            foreach (string file in Directory.GetFiles(modsDir, "CustomSkinLoader_Universal*"))
            {
                TryDeleteFile(file);
            }
        }

        bool hasCslJar = Directory.GetFiles(modsDir, "CustomSkinLoader*.jar").Length > 0 ||
                         Directory.GetFiles(modsDir, "CustomSkinLoader*.jar.disabled").Length > 0;
        if (hasCslJar || modrinthService == null) return;

        try
        {
            string loaderStr = instance.LoaderType.ToString().ToLowerInvariant();
            List<ModrinthVersionInfo> candidates = await modrinthService.GetCompatibleVersionsAsync(
                "customskinloader",
                instance.MinecraftVersion,
                loaderStr,
                ModrinthProjectType.Mod,
                cancellationToken);

            ModrinthVersionInfo? versionInfo = null;
            if (!string.IsNullOrEmpty(preferredTag))
            {
                versionInfo = candidates.FirstOrDefault(v =>
                                  string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase) &&
                                  (v.FileName.Contains(preferredTag, StringComparison.OrdinalIgnoreCase) ||
                                   v.VersionNumber.Contains(preferredTag, StringComparison.OrdinalIgnoreCase)))
                              ?? candidates.FirstOrDefault(v =>
                                  v.FileName.Contains(preferredTag, StringComparison.OrdinalIgnoreCase) ||
                                  v.VersionNumber.Contains(preferredTag, StringComparison.OrdinalIgnoreCase))
                              ?? candidates.FirstOrDefault(v =>
                                  !v.FileName.Contains("Universal", StringComparison.OrdinalIgnoreCase));
            }

            versionInfo ??= candidates.FirstOrDefault(v => string.Equals(v.VersionType, "release", StringComparison.OrdinalIgnoreCase))
                            ?? candidates.FirstOrDefault();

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

        string instanceDir = GetInstanceDirectory(instance.Id);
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

            var (displayName, version, iconBytes) = ExtractModJarInfo(file, instanceDir);
            result.Add(new LocalModEntry(name, file, isEnabled, isManaged, size, displayName, version, iconBytes));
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
    private static (string? Name, string? Version, byte[]? IconBytes) ExtractModJarInfo(string jarPath, string instanceDir)
    {
        try
        {
            if (!File.Exists(jarPath) || new FileInfo(jarPath).Length < 100)
                return (null, null, null);

            using var archive = System.IO.Compression.ZipFile.OpenRead(jarPath);
            string? name = null;
            string? version = null;
            byte[]? iconBytes = null;
            string? iconPath = null;

            var fabricEntry = archive.GetEntry("fabric.mod.json");
            if (fabricEntry != null)
            {
                try
                {
                    using var s = fabricEntry.Open();
                    using var doc = JsonDocument.Parse(s);
                    var r = doc.RootElement;
                    if (r.TryGetProperty("name", out var np) && np.ValueKind == JsonValueKind.String)
                        name = np.GetString();
                    if (r.TryGetProperty("version", out var vp) && vp.ValueKind == JsonValueKind.String)
                        version = vp.GetString();
                    if (r.TryGetProperty("icon", out var ip))
                    {
                        if (ip.ValueKind == JsonValueKind.String)
                            iconPath = ip.GetString();
                        else if (ip.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var p in ip.EnumerateObject())
                            {
                                if (p.Value.ValueKind == JsonValueKind.String)
                                {
                                    iconPath = p.Value.GetString();
                                    break;
                                }
                            }
                        }
                    }
                }
                catch { }
            }

            if (name == null)
            {
                var quiltEntry = archive.GetEntry("quilt.mod.json");
                if (quiltEntry != null)
                {
                    try
                    {
                        using var s = quiltEntry.Open();
                        using var doc = JsonDocument.Parse(s);
                        if (doc.RootElement.TryGetProperty("quilt_loader", out var ql) &&
                            ql.TryGetProperty("metadata", out var meta))
                        {
                            if (meta.TryGetProperty("name", out var np) && np.ValueKind == JsonValueKind.String)
                                name = np.GetString();
                            if (meta.TryGetProperty("version", out var vp) && vp.ValueKind == JsonValueKind.String)
                                version = vp.GetString();
                            if (meta.TryGetProperty("icon", out var ip) && ip.ValueKind == JsonValueKind.String)
                                iconPath = ip.GetString();
                        }
                    }
                    catch { }
                }
            }

            if (name == null)
            {
                var tomlEntry = archive.GetEntry("META-INF/mods.toml");
                if (tomlEntry != null)
                {
                    try
                    {
                        using var sr = new StreamReader(tomlEntry.Open(), Encoding.UTF8);
                        string? line;
                        while ((line = sr.ReadLine()) != null)
                        {
                            line = line.Trim();
                            if (name == null && line.StartsWith("displayName", StringComparison.OrdinalIgnoreCase))
                            {
                                int eq = line.IndexOf('=');
                                if (eq > 0) name = line[(eq + 1)..].Trim().Trim('"', '\'');
                            }
                            if (version == null && line.StartsWith("version", StringComparison.OrdinalIgnoreCase))
                            {
                                int eq = line.IndexOf('=');
                                if (eq > 0)
                                {
                                    string v = line[(eq + 1)..].Trim().Trim('"', '\'');
                                    if (!v.Contains("${")) version = v;
                                }
                            }
                            if (iconPath == null && line.StartsWith("logoFile", StringComparison.OrdinalIgnoreCase))
                            {
                                int eq = line.IndexOf('=');
                                if (eq > 0) iconPath = line[(eq + 1)..].Trim().Trim('"', '\'');
                            }
                            if (name != null && iconPath != null && version != null) break;
                        }
                    }
                    catch { }
                }
            }

            if (name == null)
            {
                var mcmodEntry = archive.GetEntry("mcmod.info");
                if (mcmodEntry != null)
                {
                    try
                    {
                        using var s = mcmodEntry.Open();
                        using var doc = JsonDocument.Parse(s);
                        JsonElement item = doc.RootElement;
                        if (item.ValueKind == JsonValueKind.Array && item.GetArrayLength() > 0)
                            item = item[0];
                        if (item.ValueKind == JsonValueKind.Object)
                        {
                            if (item.TryGetProperty("name", out var np) && np.ValueKind == JsonValueKind.String)
                                name = np.GetString();
                            if (item.TryGetProperty("version", out var vp) && vp.ValueKind == JsonValueKind.String)
                                version = vp.GetString();
                            if (item.TryGetProperty("logoFile", out var lp) && lp.ValueKind == JsonValueKind.String)
                                iconPath = lp.GetString();
                        }
                    }
                    catch { }
                }
            }

            if (!string.IsNullOrWhiteSpace(iconPath))
            {
                string normIcon = iconPath.Replace('\\', '/').TrimStart('/');
                var iconEntry = archive.GetEntry(normIcon) ?? archive.GetEntry(Path.GetFileName(normIcon));
                if (iconEntry != null && iconEntry.Length > 0 && iconEntry.Length < 2 * 1024 * 1024)
                {
                    using var ms = new MemoryStream();
                    using var es = iconEntry.Open();
                    es.CopyTo(ms);
                    iconBytes = ms.ToArray();
                }
            }

            if (iconBytes == null)
            {
                foreach (string fallback in new[] { "icon.png", "logo.png", "pack.png" })
                {
                    var e = archive.GetEntry(fallback);
                    if (e != null && e.Length > 0 && e.Length < 1024 * 1024)
                    {
                        using var ms = new MemoryStream();
                        using var es = e.Open();
                        es.CopyTo(ms);
                        iconBytes = ms.ToArray();
                        break;
                    }
                }
            }

            if (iconBytes == null)
            {
                string fileName = Path.GetFileName(jarPath);
                if (fileName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                    fileName = fileName[..^".disabled".Length];
                string cachedIcon = Path.Combine(instanceDir, ".cache", "icons", $"{fileName}.png");
                if (File.Exists(cachedIcon))
                {
                    try { iconBytes = File.ReadAllBytes(cachedIcon); } catch { }
                }
            }

            return (name, version, iconBytes);
        }
        catch
        {
            return (null, null, null);
        }
    }
    public async Task<string> ReadLatestLogAsync(InstanceConfig instance, int maxLines = 250)
    {
        string instanceDir = GetInstanceDirectory(instance.Id);
        string[] candidates =
        {
            Path.Combine(instanceDir, "launcher_crash.log"),
            Path.Combine(instanceDir, "launcher_game.log"),
            Path.Combine(instanceDir, "logs", "latest.log")
        };

        var ordered = candidates
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc);

        foreach (string path in ordered)
        {
            try
            {
                return await Task.Run(() =>
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    if (fs.Length == 0) return $"[Файл: {path}]\nЛог пуст.";

                    long maxBytesToRead = 1024 * 1024;
                    long startPos = Math.Max(0, fs.Length - maxBytesToRead);
                    fs.Seek(startPos, SeekOrigin.Begin);

                    using var reader = new StreamReader(fs, Encoding.UTF8);
                    string raw = reader.ReadToEnd();

                    var lines = raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    int effectiveMax = Math.Max(maxLines, 2000);
                    var tail = lines.TakeLast(effectiveMax);

                    string header = startPos > 0 || lines.Length > effectiveMax
                        ? $"[Файл: {path} | показаны последние {effectiveMax} строк]\n\n"
                        : $"[Файл: {path}]\n\n";

                    return header + string.Join(Environment.NewLine, tail);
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