#nullable enable
using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public class ModManagerService
{
    private readonly HttpClient _httpClient;

    public ModManagerService()
    {
        var cookieContainer = new CookieContainer();
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            CookieContainer = cookieContainer,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        _httpClient = new HttpClient(handler)
        {
            // Общий таймаут бесконечный; зависания контролируются через таймаут чтения (30 сек без данных)
            Timeout = Timeout.InfiniteTimeSpan
        };

        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
    }

    private async Task<HttpResponseMessage> GetWithRetryAsync(
        string url,
        IProgress<(double Percent, string Status)>? progress = null)
    {
        const int maxAttempts = 3;
        HttpStatusCode? lastStatus = null;
        string? lastError = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            progress?.Report((0, attempt == 1
                ? "Подключение к серверу..."
                : $"Повторная попытка ({attempt}/{maxAttempts})..."));

            HttpResponseMessage? response = null;
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Get, url);
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);

                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                lastStatus = response.StatusCode;
                int code = (int)response.StatusCode;

                // Постоянные ошибки клиента — повторять бессмысленно
                if (code is 400 or 401 or 403 or 404 or 410)
                {
                    response.Dispose();
                    break;
                }

                int delaySeconds = attempt * 3;
                if (response.Headers.RetryAfter?.Delta.HasValue == true)
                {
                    delaySeconds = Math.Clamp((int)response.Headers.RetryAfter.Delta.Value.TotalSeconds + 1, 2, 20);
                }

                response.Dispose();
                progress?.Report((0, $"Сервер вернул {code}. Ожидание {delaySeconds} сек..."));

                if (attempt < maxAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds));
                }
            }
            catch (OperationCanceledException)
            {
                response?.Dispose();
                lastError = "превышено время ожидания ответа";
                progress?.Report((0, "Сервер долго не отвечает, переподключение..."));
                if (attempt < maxAttempts) await Task.Delay(2000);
            }
            catch (HttpRequestException ex)
            {
                response?.Dispose();
                lastError = ex.Message;
                progress?.Report((0, "Ошибка сети, повторное подключение..."));
                if (attempt < maxAttempts) await Task.Delay(2000);
            }
            catch
            {
                response?.Dispose();
                throw;
            }
        }

        string fileName = Path.GetFileName(url.Split('?')[0]);
        string reason = lastStatus.HasValue
            ? $"HTTP {(int)lastStatus.Value}"
            : (lastError ?? "нет ответа от сервера");

        throw new Exception($"Не удалось скачать '{fileName}' ({reason}). Проверьте интернет или ссылку.");
    }

    public async Task DownloadDirectFileAsync(
        string fileUrl,
        string destinationFolder,
        string outputFileName,
        IProgress<(double Percent, string Status)>? progress = null)
    {
        Directory.CreateDirectory(destinationFolder);
        string destinationPath = Path.Combine(destinationFolder, outputFileName);
        string tempPath = destinationPath + ".downloading";

        try
        {
            using var response = await GetWithRetryAsync(fileUrl, progress);
            await DownloadResponseToFileAsync(response, tempPath, progress);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public async Task DownloadAndExtractPackAsync(
        string[] archiveUrls,
        string destinationFolder,
        IProgress<(double Percent, string Status)>? progress = null)
    {
        Exception? lastException = null;

        foreach (var url in archiveUrls)
        {
            if (string.IsNullOrWhiteSpace(url)) continue;

            try
            {
                await DownloadAndExtractPackAsync(url, destinationFolder, progress);
                return;
            }
            catch (Exception ex)
            {
                lastException = ex;
            }
        }

        throw lastException ?? new Exception("Не удалось скачать архив ни по одной из доступных ссылок.");
    }

    public async Task DownloadAndExtractPackAsync(
        string archiveUrl,
        string destinationFolder,
        IProgress<(double Percent, string Status)>? progress = null)
    {
        Directory.CreateDirectory(destinationFolder);
        string tempArchivePath = Path.Combine(Path.GetTempPath(), $"capeland_{Guid.NewGuid():N}.tmp");

        try
        {
            using (var response = await GetWithRetryAsync(archiveUrl, progress))
            {
                await DownloadResponseToFileAsync(response, tempArchivePath, progress);
            }

            byte[] magicHeader = new byte[2];
            int bytesRead;
            using (var checkStream = File.OpenRead(tempArchivePath))
            {
                bytesRead = checkStream.Read(magicHeader, 0, 2);
            }

            if (bytesRead < 2)
            {
                throw new Exception("Скачанный архив пустой.");
            }

            bool isZip = magicHeader[0] == 0x50 && magicHeader[1] == 0x4B;       // PK
            bool isGzip = magicHeader[0] == 0x1F && magicHeader[1] == 0x8B;      // .tar.gz

            if (!isZip && !isGzip)
            {
                throw new Exception("Файл повреждён или не является архивом.");
            }

            progress?.Report((100, "Распаковка файлов архива..."));

            await Task.Run(() =>
            {
                if (isZip)
                {
                    ExtractZipSafely(tempArchivePath, destinationFolder, progress);
                }
                else
                {
                    ExtractTarGzSafely(tempArchivePath, destinationFolder, progress);
                }
            });
        }
        finally
        {
            TryDeleteFile(tempArchivePath);
        }
    }

    private static async Task DownloadResponseToFileAsync(
        HttpResponseMessage response,
        string targetPath,
        IProgress<(double Percent, string Status)>? progress)
    {
        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        using var contentStream = await response.Content.ReadAsStreamAsync();
        using var fileStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);

        var buffer = new byte[65536];
        long totalReadBytes = 0;
        long lastReportTick = 0;

        while (true)
        {
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            int readBytes = await contentStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token);
            if (readBytes == 0) break;

            await fileStream.WriteAsync(buffer.AsMemory(0, readBytes));
            totalReadBytes += readBytes;

            long now = Environment.TickCount64;
            if (now - lastReportTick >= 100 || (totalBytes > 0 && totalReadBytes >= totalBytes))
            {
                lastReportTick = now;
                double percent = totalBytes > 0 ? (double)totalReadBytes / totalBytes * 100 : 0;
                double currentMb = Math.Round(totalReadBytes / (1024.0 * 1024.0), 1);
                double totalMb = Math.Round(totalBytes / (1024.0 * 1024.0), 1);

                string statusText = totalBytes > 0
                    ? $"Скачано {currentMb} МБ из {totalMb} МБ ({Math.Round(percent)}%)"
                    : $"Скачано {currentMb} МБ";

                progress?.Report((percent, statusText));
            }
        }
    }

    private static void ExtractZipSafely(
        string zipPath,
        string destinationFolder,
        IProgress<(double Percent, string Status)>? progress)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        string targetBaseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationFolder));
        string targetBaseDirWithSep = targetBaseDir + Path.DirectorySeparatorChar;
        string targetFolderLeaf = Path.GetFileName(targetBaseDir);
        StringComparison pathComparison = OperatingSystem.IsLinux()
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        int totalEntries = archive.Entries.Count;
        int extractedCount = 0;
        long lastReportTick = 0;

        foreach (var entry in archive.Entries)
        {
            extractedCount++;
            long now = Environment.TickCount64;
            if (now - lastReportTick >= 100 || extractedCount == totalEntries)
            {
                lastReportTick = now;
                string entryDisplayName = string.IsNullOrEmpty(entry.Name) ? "Папка" : entry.Name;
                progress?.Report((100, $"Распаковка: {entryDisplayName} ({extractedCount}/{totalEntries})"));
            }

            string? fullDestinationPath = ResolveSafeDestinationPath(
                entry.FullName, targetBaseDir, targetBaseDirWithSep, targetFolderLeaf, pathComparison);

            if (fullDestinationPath == null) continue;

            if (string.IsNullOrEmpty(entry.Name) ||
                entry.FullName.EndsWith('/') ||
                entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(fullDestinationPath);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(fullDestinationPath)!);
            entry.ExtractToFile(fullDestinationPath, overwrite: true);

            // Восстанавливаем бит исполнения (+x) на macOS/Linux
            if (!OperatingSystem.IsWindows())
            {
                int unixMode = (entry.ExternalAttributes >> 16) & 0xFFFF;
                if ((unixMode & 0b001_000_000) != 0) // 0100 (owner execute)
                {
                    try
                    {
                        File.SetUnixFileMode(fullDestinationPath,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    }
                    catch { }
                }
            }
        }
    }

    private static void ExtractTarGzSafely(
        string tarGzPath,
        string destinationFolder,
        IProgress<(double Percent, string Status)>? progress)
    {
        using var fileStream = File.OpenRead(tarGzPath);
        using var gzipStream = new GZipStream(fileStream, CompressionMode.Decompress);
        using var tarReader = new TarReader(gzipStream);

        string targetBaseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationFolder));
        string targetBaseDirWithSep = targetBaseDir + Path.DirectorySeparatorChar;
        string targetFolderLeaf = Path.GetFileName(targetBaseDir);
        StringComparison pathComparison = OperatingSystem.IsLinux()
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        int extractedCount = 0;
        long lastReportTick = 0;

        TarEntry? entry;
        while ((entry = tarReader.GetNextEntry()) != null)
        {
            extractedCount++;
            long now = Environment.TickCount64;
            if (now - lastReportTick >= 100)
            {
                lastReportTick = now;
                string entryDisplayName = Path.GetFileName(entry.Name);
                if (string.IsNullOrEmpty(entryDisplayName)) entryDisplayName = "Папка";
                progress?.Report((100, $"Распаковка: {entryDisplayName} ({extractedCount})"));
            }

            string? fullDestinationPath = ResolveSafeDestinationPath(
                entry.Name, targetBaseDir, targetBaseDirWithSep, targetFolderLeaf, pathComparison);

            if (fullDestinationPath == null) continue;

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(fullDestinationPath);
                continue;
            }

            if (entry.EntryType == TarEntryType.SymbolicLink && !OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fullDestinationPath)!);
                string linkDestDir = Path.GetDirectoryName(fullDestinationPath)!;
                string resolvedLinkTarget = Path.GetFullPath(Path.Combine(linkDestDir, entry.LinkName));

                if (resolvedLinkTarget.StartsWith(targetBaseDirWithSep, pathComparison))
                {
                    if (File.Exists(fullDestinationPath)) File.Delete(fullDestinationPath);
                    File.CreateSymbolicLink(fullDestinationPath, entry.LinkName);
                }
                continue;
            }

            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fullDestinationPath)!);

                if (entry.DataStream != null)
                {
                    using var outStream = new FileStream(fullDestinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536);
                    entry.DataStream.CopyTo(outStream);
                }
                else
                {
                    File.WriteAllBytes(fullDestinationPath, Array.Empty<byte>());
                }

                if (!OperatingSystem.IsWindows() && entry.Mode != UnixFileMode.None)
                {
                    try { File.SetUnixFileMode(fullDestinationPath, entry.Mode); } catch { }
                }
            }
        }
    }

    private static string? ResolveSafeDestinationPath(
        string rawEntryName,
        string targetBaseDir,
        string targetBaseDirWithSep,
        string targetFolderLeaf,
        StringComparison pathComparison)
    {
        string cleanPath = rawEntryName
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar)
            .TrimStart(Path.DirectorySeparatorChar);

        if (cleanPath.StartsWith("." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            cleanPath = cleanPath[2..];
        }

        cleanPath = SanitizeRelativePath(cleanPath);

        if (!string.IsNullOrEmpty(targetFolderLeaf) &&
            cleanPath.StartsWith(targetFolderLeaf + Path.DirectorySeparatorChar, pathComparison))
        {
            cleanPath = cleanPath[(targetFolderLeaf.Length + 1)..];
        }

        if (string.IsNullOrWhiteSpace(cleanPath))
            return null;

        string fullDestinationPath = Path.GetFullPath(Path.Combine(targetBaseDir, cleanPath));

        // Защита от Zip Slip: путь обязан лежать строго внутри targetBaseDirWithSep
        if (!fullDestinationPath.StartsWith(targetBaseDirWithSep, pathComparison))
            return null;

        return fullDestinationPath;
    }

    private static string SanitizeRelativePath(string relativePath)
    {
        var parts = relativePath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            var sb = new StringBuilder(parts[i].Length);
            foreach (char c in parts[i])
            {
                if (c >= 32 && c != 127 && c != ':' && c != '*' && c != '?' && c != '"' && c != '<' && c != '>' && c != '|')
                {
                    sb.Append(c);
                }
            }
            parts[i] = sb.ToString().Trim();
        }

        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}