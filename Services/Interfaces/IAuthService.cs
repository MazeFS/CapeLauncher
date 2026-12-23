#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using CapeLandLauncher.Models;

namespace CapeLandLauncher.Services;

public interface IAuthService
{
    string MicrosoftClientId { get; set; }
    string ElyByClientId { get; set; }
    string ElyByClientSecret { get; set; }

    IReadOnlyList<LauncherAccount> GetAccounts();
    LauncherAccount? GetActiveAccount();
    void SetActiveAccount(string accountId);
    void RemoveAccount(string accountId);
    void UpdateStoredAccount(LauncherAccount account);

    Task<LauncherAccount> LoginCapeLandAsync(string login, string password, CancellationToken cancellationToken = default);
    LauncherAccount AddOrSelectOfflineAccount(string username);
    Task<MicrosoftDeviceCodeInfo> StartMicrosoftDeviceCodeAsync(CancellationToken cancellationToken = default);
    Task<LauncherAccount> PollMicrosoftDeviceCodeAsync(MicrosoftDeviceCodeInfo deviceCode, CancellationToken cancellationToken = default);
    Task<LauncherAccount> LoginElyByAsync(CancellationToken cancellationToken = default);
    Task<LauncherAccount> EnsureValidAccountForLaunchAsync(LauncherAccount account, CancellationToken cancellationToken = default);
    Task<LauncherAccount?> RefreshActiveAccountAsync(CancellationToken cancellationToken = default);

    byte[]? LoadCachedSkinBytes(string accountId);
    byte[]? LoadCachedCapeBytes(string accountId);
    void SaveCachedSkinBytes(string accountId, byte[] pngBytes);
    void SaveCachedCapeBytes(string accountId, byte[] pngBytes);
    Task<(byte[]? Skin, byte[]? Cape)> RefreshAndCacheTexturesAsync(LauncherAccount account, CancellationToken cancellationToken = default);

    Task<string> UpdateBioAsync(LauncherAccount account, string bio, CancellationToken cancellationToken = default);
    Task<string> UploadSkinAsync(LauncherAccount account, byte[] pngBytes, CancellationToken cancellationToken = default);
    Task<string> UploadCapeAsync(LauncherAccount account, byte[] pngBytes, CancellationToken cancellationToken = default);
    Task<Bitmap?> FetchPlayerHeadBitmapAsync(string username, CancellationToken cancellationToken = default);
    void LogoutActiveAccount();
}