using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace CapeLandLauncher.Services;

public interface IAuthService
{
    Task<UserProfile> LoginAsync(string login, string password);
    Task<UserProfile?> TryRestoreSessionAsync();
    byte[]? LoadCachedSkinBytes();
    byte[]? LoadCachedCapeBytes();
    void SaveCachedSkinBytes(byte[] pngBytes);
    void SaveCachedCapeBytes(byte[] pngBytes);
    Task<(byte[]? Skin, byte[]? Cape)> RefreshAndCacheTexturesAsync(UserProfile profile);
    Task<string> UpdateBioAsync(UserProfile profile, string bio);
    Task<string> UploadSkinAsync(UserProfile profile, byte[] pngBytes);
    Task<string> UploadCapeAsync(UserProfile profile, byte[] pngBytes);
    Task<Bitmap?> FetchPlayerHeadBitmapAsync(string username);
    void Logout();
    void UpdateStoredProfile(UserProfile profile);
}