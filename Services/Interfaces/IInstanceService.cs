using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CapeLandLauncher.Models;

namespace CapeLandLauncher.Services;

public interface IInstanceService
{
    IReadOnlyList<Uri> GetBuiltInIconAssets();
    Stream? OpenInstanceIconStream(InstanceConfig instance);
    string RootPath { get; }
    string SharedPath { get; }
    string InstancesPath { get; }
    string IconsPath { get; }
    string ManagedModsCachePath { get; }
    string GetInstanceDirectory(string instanceId);
    string GetModsDirectory(string instanceId);
    string? ResolveCustomIconFullPath(InstanceConfig instance);
    List<string> GetSavedIconFiles();
    List<InstanceConfig> LoadAllInstances(bool includeHidden = false);
    List<string> GetAllGroups();
    InstanceConfig EnsureDefaultOfficialInstance(string mcVersion, string? fabricLoaderVersion);
    InstanceConfig CreateInstance(string name, string minecraftVersion, ModLoaderType loaderType, string? loaderVersion, string group = "Без группы", bool enableCapeLandSkins = true, string iconKey = "default", byte[]? customIconBytes = null);
    string SaveIconToCentralFolder(byte[] imageBytes);
    void SetCustomIcon(InstanceConfig config, byte[]? imageBytes);
    void SetCustomIconFileName(InstanceConfig config, string? fileName);
    void SetPinned(InstanceConfig config, bool isPinned);
    void SetHidden(InstanceConfig config, bool isHidden);
    void SaveInstance(InstanceConfig config);
    void DeleteInstance(InstanceConfig config);
    void RecordPlayTime(InstanceConfig config, TimeSpan elapsed);
    Task SyncManagedModsAsync(InstanceConfig instance, IReadOnlyList<ManagedModInfo> availableMods, IModrinthService? modrinthService = null, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default);
    List<LocalModEntry> GetInstalledMods(InstanceConfig instance);
    bool ToggleModEnabled(InstanceConfig instance, string fileName);
    bool DeleteMod(InstanceConfig instance, string fileName);
    List<LocalWorldEntry> GetInstalledWorlds(InstanceConfig instance);
    void DeleteWorld(InstanceConfig instance, string folderName);
    Task<string> ReadLatestLogAsync(InstanceConfig instance, int maxLines = 250);
    InstanceStatsSummary GetInstanceStats(InstanceConfig instance);
    List<LocalModEntry> GetInstalledResourcePacks(InstanceConfig instance);
    bool ToggleResourcePackEnabled(InstanceConfig instance, string fileName);
    bool DeleteResourcePack(InstanceConfig instance, string fileName);
    List<LocalModEntry> GetInstalledShaderPacks(InstanceConfig instance);
    bool ToggleShaderPackEnabled(InstanceConfig instance, string fileName);
    bool DeleteShaderPack(InstanceConfig instance, string fileName);
}