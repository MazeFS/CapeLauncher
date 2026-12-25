using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CapeLandLauncher.Models;

namespace CapeLandLauncher.Services;

public interface IVersionManifestService
{
    Task<List<McVersionEntry>> GetMinecraftVersionsAsync(bool releasesOnly = true, bool forceRefresh = false, CancellationToken cancellationToken = default);
    Task<List<LoaderVersionEntry>> GetLoaderVersionsAsync(ModLoaderType loaderType, string mcVersion, CancellationToken cancellationToken = default);
    Task<InstalledVersionInfo> InstallVersionAsync(McVersionEntry mcVersion, ModLoaderType loaderType = ModLoaderType.Vanilla, string? loaderVersion = null, Func<int, IProgress<(double Percent, string Status)>?, CancellationToken, Task<string>>? ensureJavaCallback = null, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default, bool verifyChecksums = false);
}