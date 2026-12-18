using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public interface IModManagerService
{
    Task DownloadFileAsync(string fileUrl, string destinationPath, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default);
    Task DownloadAndExtractPackAsync(string[] archiveUrls, string destinationFolder, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default);
    Task DownloadAndExtractPackAsync(string archiveUrl, string destinationFolder, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default);
    Task DownloadDirectFileAsync(string fileUrl, string destinationFolder, string outputFileName, IProgress<(double Percent, string Status)>? progress = null, CancellationToken cancellationToken = default);
    void EnsureRuntimeUnixPermissions(string runtimeDirectory);
}