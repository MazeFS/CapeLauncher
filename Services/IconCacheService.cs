using CapeLandLauncher.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public interface IIconCacheService
{
    void StartWarmupInBackground();
    Task WarmupAsync(CancellationToken cancellationToken = default);
}

public sealed class IconCacheService : IIconCacheService
{
    private const int MaxConcurrentDownloads = 4;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(10);

    private readonly IInstanceService _instanceService;
    private readonly IModrinthService _modrinthService;
    private readonly HttpClient _httpClient;
    private int _started;

    public IconCacheService(IInstanceService instanceService, IModrinthService modrinthService)
    {
        _instanceService = instanceService;
        _modrinthService = modrinthService;
        _httpClient = HttpClientPool.Shared;
    }

    public void StartWarmupInBackground()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _ = Task.Run(() => WarmupAsync());
    }

    public async Task WarmupAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            List<InstanceConfig> instances;
            try
            {
                instances = _instanceService.LoadAllInstances(includeHidden: true);
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "IconCacheService:LoadAllInstances");
                return;
            }

            using var gate = new SemaphoreSlim(MaxConcurrentDownloads);
            var tasks = new List<Task>();

            foreach (var instance in instances)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string instanceDir;
                try
                {
                    instanceDir = _instanceService.GetInstanceDirectory(instance.Id);
                }
                catch (Exception ex)
                {
                    Log.Catch(ex, "IconCacheService:GetInstanceDirectory");
                    continue;
                }

                var map = InstalledModrinthMap.Load(instanceDir);
                if (map.Count == 0) continue;

                string iconsDir = Path.Combine(instanceDir, ".cache", "icons");

                foreach (var (projectId, entry) in map)
                {
                    if (string.IsNullOrWhiteSpace(entry.FileName)) continue;

                    string cleanName = entry.FileName;
                    if (cleanName.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
                        cleanName = cleanName[..^".disabled".Length];

                    string iconPath = Path.Combine(iconsDir, $"{cleanName}.png");
                    if (File.Exists(iconPath)) continue;

                    tasks.Add(WarmOneAsync(projectId, entry.IconUrl, cleanName, iconsDir, gate, cancellationToken));
                }
            }

            if (tasks.Count > 0)
                await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "IconCacheService:Warmup");
        }
    }

    private async Task WarmOneAsync(string projectId, string? iconUrl, string fileName, string iconsDir, SemaphoreSlim gate, CancellationToken ct)
    {
        try { await gate.WaitAsync(ct); }
        catch (OperationCanceledException) { return; }

        try
        {
            if (string.IsNullOrWhiteSpace(iconUrl))
                iconUrl = await _modrinthService.GetProjectIconUrlAsync(projectId, ct);
            if (string.IsNullOrWhiteSpace(iconUrl)) return;

            using var reqCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            reqCts.CancelAfter(DownloadTimeout);
            byte[] bytes = await _httpClient.GetByteArrayAsync(iconUrl, reqCts.Token);
            if (bytes.Length == 0) return;

            Directory.CreateDirectory(iconsDir);
            string targetPath = Path.Combine(iconsDir, $"{fileName}.png");
            string tmpPath = targetPath + ".tmp";
            await File.WriteAllBytesAsync(tmpPath, bytes, ct);
            File.Move(tmpPath, targetPath, overwrite: true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "IconCacheService:WarmOne");
        }
        finally
        {
            gate.Release();
        }
    }
}