using System;
using System.Threading;
using System.Threading.Tasks;
using CapeLandLauncher.Models;

namespace CapeLandLauncher.Services;

public interface IModpackService
{
    Task<InstanceConfig> ImportFromMrpackAsync(
        string mrpackPath,
        string? customName = null,
        string group = "Мои сборки",
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default);

    Task<InstanceConfig> ImportFromModrinthAsync(
        string projectId,
        string? customName = null,
        string group = "Мои сборки",
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default);

    Task ExportToMrpackAsync(
        InstanceConfig instance,
        string outputMrpackPath,
        bool includeResourcePacks = true,
        bool includeShaderPacks = true,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default);
}