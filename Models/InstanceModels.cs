using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CapeLandLauncher.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ModLoaderType
{
    Vanilla,
    Fabric,
    Quilt,
    NeoForge,
    Forge
}

public sealed class InstanceConfig
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Group { get; set; } = "Без группы";
    public bool IsPinned { get; set; }
    public bool IsHidden { get; set; }
    public string MinecraftVersion { get; set; } = "26.1.2";
    public ModLoaderType LoaderType { get; set; } = ModLoaderType.Fabric;
    public string? LoaderVersion { get; set; }
    public string IconKey { get; set; } = "default";
    public string? CustomIconPath { get; set; }
    public bool IsOfficialServer { get; set; }
    public bool IsSetupCompleted { get; set; } = true;
    public bool IncludeVisualMods { get; set; } = true;
    public bool IncludeShaders { get; set; } = true;
    public bool IncludeResourcePacks { get; set; } = true;
    public bool IncludeEmotes { get; set; } = true;
    public string? AutoConnectServer { get; set; }
    public bool EnableCapeLandSkins { get; set; } = true;
    public bool RequireCapeGuard { get; set; }
    public int? CustomRamMb { get; set; }
    public string? ExtraJvmArgs { get; set; }
    public long TotalPlayTimeSeconds { get; set; }
    public DateTimeOffset? LastPlayedUtc { get; set; }
    public Dictionary<string, string> InstalledManagedMods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record ManagedModInfo(
    string Key,
    string Version,
    string FileName,
    string[] DownloadUrls,
    string? Sha1 = null,
    string? SupportedMcPrefix = null
);

public sealed record LocalModEntry(
    string FileName,
    string FullPath,
    bool IsEnabled,
    bool IsManaged,
    long SizeBytes,
    string? DisplayName = null,
    string? Version = null,
    byte[]? IconBytes = null
);

public sealed record LocalWorldEntry(
    string FolderName,
    string FullPath,
    long SizeBytes,
    DateTimeOffset LastModified
);

public sealed record InstanceStatsSummary(
    long PlayTimeSeconds,
    long MobsKilled,
    long BlocksPlaced,
    long BlocksBroken
);