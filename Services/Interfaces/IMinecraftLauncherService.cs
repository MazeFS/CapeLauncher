using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public interface IMinecraftLauncherService
{
    Task LaunchAsync(LaunchRequest request, Action<string, double>? onProgress = null, Action<Process>? onProcessStarted = null, CancellationToken cancellationToken = default);
    Task LaunchAsync(string username, string minecraftVersion, bool autoConnect, int? allocatedRamMb, Action<string, double>? onProgress, int requiredJavaMajor = 25, CancellationToken cancellationToken = default);
    bool HasRequiredJava(int requiredMajor);
}