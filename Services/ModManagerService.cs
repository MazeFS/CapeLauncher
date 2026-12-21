#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public sealed class ModManagerService : IModManagerService
{
    private readonly HttpClient _httpClient;

    public ModManagerService()
    {
        _httpClient = HttpClientPool.Downloads;
    }

    private async Task<HttpResponseMessage> GetWithRetryAsync(
        string url,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        HttpStatusCode? lastStatus = null;
        string? lastError = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            connectCts.CancelAfter(TimeSpan.FromSeconds(25));

            progress?.Report((0, attempt == 1
                ? "Подключение к серверу..."
                : $"Повторная попытка ({attempt}/{maxAttempts})..."));

            HttpResponseMessage? response = null;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connectCts.Token);

                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

                lastStatus = response.StatusCode;
                int code = (int)response.StatusCode;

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
                    await Task.Delay(TimeSpan.FromSeconds(delaySeconds), cancellationToken);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                response?.Dispose();
                lastError = "превышено время ожидания ответа";
                progress?.Report((0, "Сервер долго не отвечает, переподключение..."));
                if (attempt < maxAttempts)
                {
                    await Task.Delay(2000, cancellationToken);
                }
            }
            catch (HttpRequestException ex)
            {
                response?.Dispose();
                lastError = ex.Message;
                progress?.Report((0, "Ошибка сети, повторное подключение..."));
                if (attempt < maxAttempts)
                {
                    await Task.Delay(2000, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                response?.Dispose();
                Log.Catch(ex, "GetWithRetryAsync:Unexpected");
                throw;
            }
        }

        string fileName = Path.GetFileName(url.Split('?')[0]);
        string reason = lastStatus.HasValue
            ? $"HTTP {(int)lastStatus.Value}"
            : (lastError ?? "нет ответа от сервера");

        throw new Exception($"Не удалось скачать '{fileName}' ({reason}). Проверьте интернет или ссылку.");
    }

    public Task DownloadDirectFileAsync(
        string fileUrl,
        string destinationFolder,
        string outputFileName,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return DownloadFileAsync(fileUrl, Path.Combine(destinationFolder, outputFileName), progress, cancellationToken);
    }

    public async Task DownloadFileAsync(
        string fileUrl,
        string destinationPath,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = destinationPath + ".downloading";

        try
        {
            using var response = await GetWithRetryAsync(fileUrl, progress, cancellationToken);
            await DownloadResponseToFileAsync(response, tempPath, progress, cancellationToken);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch (Exception ex)
        {
            TryDeleteFile(tempPath);
            Log.Catch(ex, "DownloadFileAsync");
            throw;
        }
    }

    public async Task DownloadAndExtractPackAsync(
        string[] archiveUrls,
        string destinationFolder,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Exception? lastException = null;

        foreach (var url in archiveUrls)
        {
            if (string.IsNullOrWhiteSpace(url)) continue;

            try
            {
                await DownloadAndExtractPackAsync(url, destinationFolder, progress, cancellationToken);
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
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
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationFolder);
        string tempArchivePath = Path.Combine(Path.GetTempPath(), $"capeland_{Guid.NewGuid():N}.tmp");

        try
        {
            using (var response = await GetWithRetryAsync(archiveUrl, progress, cancellationToken))
            {
                await DownloadResponseToFileAsync(response, tempArchivePath, progress, cancellationToken);
            }

            byte[] magicHeader = new byte[2];
            int bytesRead;
            await using (var checkStream = File.OpenRead(tempArchivePath))
            {
                bytesRead = await checkStream.ReadAsync(magicHeader.AsMemory(0, 2), cancellationToken);
            }

            if (bytesRead < 2)
            {
                throw new Exception("Скачанный архив пустой.");
            }

            bool isZip = magicHeader[0] == 0x50 && magicHeader[1] == 0x4B;
            bool isGzip = magicHeader[0] == 0x1F && magicHeader[1] == 0x8B;

            if (!isZip && !isGzip)
            {
                throw new Exception("Файл повреждён или не является архивом.");
            }

            progress?.Report((100, "Распаковка файлов архива..."));

            await Task.Run(() =>
            {
                if (isZip)
                {
                    ExtractZipSafely(tempArchivePath, destinationFolder, progress, cancellationToken);
                }
                else
                {
                    ExtractTarGzSafely(tempArchivePath, destinationFolder, progress, cancellationToken);
                }
            }, cancellationToken);

            RemoveMacQuarantine(destinationFolder);
        }
        finally
        {
            TryDeleteFile(tempArchivePath);
        }
    }

    public static void EnsureUnixExecutable(string filePath)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(filePath)) return;

        try
        {
            UnixFileMode mode = File.GetUnixFileMode(filePath);
            UnixFileMode required = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

            if ((mode & UnixFileMode.UserExecute) == 0)
            {
                File.SetUnixFileMode(filePath, mode | required);
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "EnsureUnixExecutable");
        }
    }

    public void EnsureRuntimeUnixPermissions(string runtimeDirectory)
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(runtimeDirectory)) return;

        try
        {
            foreach (string file in Directory.EnumerateFiles(runtimeDirectory, "*", SearchOption.AllDirectories))
            {
                string fileName = Path.GetFileName(file);
                string? parentName = Path.GetFileName(Path.GetDirectoryName(file));

                if (string.Equals(parentName, "bin", StringComparison.Ordinal) ||
                    string.Equals(fileName, "jspawnhelper", StringComparison.Ordinal) ||
                    fileName.EndsWith(".so", StringComparison.Ordinal) ||
                    fileName.Contains(".so.", StringComparison.Ordinal) ||
                    fileName.EndsWith(".dylib", StringComparison.Ordinal))
                {
                    EnsureUnixExecutable(file);
                }
            }

            RemoveMacQuarantine(runtimeDirectory);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "EnsureRuntimeUnixPermissions");
        }
    }

    public static void RemoveMacQuarantine(string targetPath)
    {
        if (!OperatingSystem.IsMacOS()) return;

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "/usr/bin/xattr",
                ArgumentList = { "-dr", "com.apple.quarantine", targetPath },
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            proc?.WaitForExit(5000);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "RemoveMacQuarantine");
        }
    }

    private static async Task DownloadResponseToFileAsync(
        HttpResponseMessage response,
        string targetPath,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken cancellationToken)
    {
        long totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);

        byte[] buffer = new byte[65536];
        long totalReadBytes = 0;
        long lastReportTick = 0;

        while (true)
        {
            using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readCts.CancelAfter(TimeSpan.FromSeconds(30));

            int readBytes = await contentStream.ReadAsync(buffer.AsMemory(0, buffer.Length), readCts.Token);
            if (readBytes == 0) break;

            await fileStream.WriteAsync(buffer.AsMemory(0, readBytes), cancellationToken);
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
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken cancellationToken)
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
            cancellationToken.ThrowIfCancellationRequested();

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

            if (!OperatingSystem.IsWindows())
            {
                int unixMode = (entry.ExternalAttributes >> 16) & 0xFFFF;
                if ((unixMode & 0b001_000_000) != 0)
                {
                    EnsureUnixExecutable(fullDestinationPath);
                }
            }
        }
    }

    private static void ExtractTarGzSafely(
        string tarGzPath,
        string destinationFolder,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken cancellationToken)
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

        var pendingHardLinks = new List<(string DestPath, string TargetPath, UnixFileMode Mode)>();
        int extractedCount = 0;
        long lastReportTick = 0;

        TarEntry? entry;
        while ((entry = tarReader.GetNextEntry()) != null)
        {
            cancellationToken.ThrowIfCancellationRequested();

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
                string linkDestDir = Path.GetDirectoryName(fullDestinationPath)!;
                Directory.CreateDirectory(linkDestDir);

                string resolvedLinkTarget = Path.GetFullPath(Path.Combine(linkDestDir, entry.LinkName));
                if (resolvedLinkTarget.StartsWith(targetBaseDirWithSep, pathComparison) ||
                    string.Equals(resolvedLinkTarget, targetBaseDir, pathComparison))
                {
                    DeleteExistingPathOrSymlink(fullDestinationPath);
                    File.CreateSymbolicLink(fullDestinationPath, entry.LinkName);
                }
                continue;
            }

            if (entry.EntryType == TarEntryType.HardLink)
            {
                string? resolvedHardTarget = ResolveSafeDestinationPath(
                    entry.LinkName, targetBaseDir, targetBaseDirWithSep, targetFolderLeaf, pathComparison);

                if (resolvedHardTarget != null)
                {
                    if (File.Exists(resolvedHardTarget))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(fullDestinationPath)!);
                        DeleteExistingPathOrSymlink(fullDestinationPath);
                        File.Copy(resolvedHardTarget, fullDestinationPath, overwrite: true);
                        if (!OperatingSystem.IsWindows() && entry.Mode != UnixFileMode.None)
                        {
                            try { File.SetUnixFileMode(fullDestinationPath, entry.Mode); }
                            catch (Exception ex) { Log.Catch(ex, "ExtractTarGzSafely:HardLinkMode"); }
                        }
                    }
                    else
                    {
                        pendingHardLinks.Add((fullDestinationPath, resolvedHardTarget, entry.Mode));
                    }
                }
                continue;
            }

            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(fullDestinationPath)!);
                DeleteExistingPathOrSymlink(fullDestinationPath);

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
                    try { File.SetUnixFileMode(fullDestinationPath, entry.Mode); }
                    catch (Exception ex) { Log.Catch(ex, "ExtractTarGzSafely:SetUnixFileMode"); }
                }
            }
        }

        foreach (var (destPath, targetPath, mode) in pendingHardLinks)
        {
            if (!File.Exists(targetPath)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            DeleteExistingPathOrSymlink(destPath);
            File.Copy(targetPath, destPath, overwrite: true);
            if (!OperatingSystem.IsWindows() && mode != UnixFileMode.None)
            {
                try { File.SetUnixFileMode(destPath, mode); }
                catch (Exception ex) { Log.Catch(ex, "ExtractTarGzSafely:DeferredHardLinkMode"); }
            }
        }
    }

    private static void DeleteExistingPathOrSymlink(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                var dirInfo = new DirectoryInfo(path);
                if (dirInfo.LinkTarget != null)
                {
                    dirInfo.Delete();
                }
                else
                {
                    Directory.Delete(path, true);
                }
                return;
            }

            var fileInfo = new FileInfo(path);
            if (fileInfo.Exists || fileInfo.LinkTarget != null)
            {
                fileInfo.Delete();
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "DeleteExistingPathOrSymlink");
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
            cleanPath.StartsWith(targetFolderLeaf + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            cleanPath = cleanPath[(targetFolderLeaf.Length + 1)..];
        }

        if (string.IsNullOrWhiteSpace(cleanPath))
        {
            return null;
        }

        string fullDestinationPath = Path.GetFullPath(Path.Combine(targetBaseDir, cleanPath));

        if (!fullDestinationPath.StartsWith(targetBaseDirWithSep, pathComparison))
        {
            return null;
        }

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
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Catch(ex, "TryDeleteFile"); }
    }
}