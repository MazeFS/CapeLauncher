using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CapeLandLauncher.Models;

namespace CapeLandLauncher.Services;

public interface IModrinthService
{
    Task<List<ModrinthSearchResult>> SearchAsync(string query, ModrinthProjectType projectType, string? mcVersion = null, string? loader = null, string sortBy = "relevance", int limit = 20, int offset = 0, CancellationToken cancellationToken = default);
    Task<ModrinthVersionInfo?> GetCompatibleVersionAsync(string projectId, string mcVersion, string? loader = null, ModrinthProjectType projectType = ModrinthProjectType.Mod, CancellationToken cancellationToken = default);
    Task<ModrinthVersionInfo?> GetVersionByIdAsync(string versionId, CancellationToken cancellationToken = default);
    Task<List<string>> InstallProjectWithDependenciesAsync(string projectId, string instanceDirectory, string mcVersion, string? loader, ModrinthProjectType projectType, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default);
}