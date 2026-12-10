#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public class MinecraftLauncherService
{
    private readonly string _gamePath;

    public MinecraftLauncherService(string gamePath)
    {
        _gamePath = Path.GetFullPath(gamePath);
    }

    public async Task LaunchAsync(
            string username,
            string minecraftVersion,
            bool autoConnect,
            int? allocatedRamMb,
            Action<string, double>? onProgress)
    {
        await Task.Run(async () =>
        {
            onProgress?.Invoke("Поиск Java...", 20);
            string javaPath = FindJavaPath();

            CleanUpOldFabricCache();

            onProgress?.Invoke("Сборка библиотек игры...", 50);

            string librariesPath = Path.Combine(_gamePath, "libraries");
            string versionsPath = Path.Combine(_gamePath, "versions");
            string assetsPath = Path.Combine(_gamePath, "assets");
            string cleanVersion = minecraftVersion.Replace("-fabric", "", StringComparison.OrdinalIgnoreCase).Trim();

            var jarFiles = ResolveLibraries(librariesPath, cleanVersion);

            bool hasFabricLoader = jarFiles.Any(j =>
                Path.GetFileName(j).StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase) &&
                new FileInfo(j).Length > 0);

            if (!hasFabricLoader)
            {
                throw new Exception(
                    "Не найден fabric-loader-*.jar в папке libraries. " +
                    "Попробуйте перезапустить обновление или очистить игру в настройках.");
            }

            string? clientJar = FindClientJar(versionsPath, librariesPath, cleanVersion);
            if (string.IsNullOrEmpty(clientJar) || !File.Exists(clientJar))
            {
                throw new Exception($"Не найден .jar файл клиента для {minecraftVersion} в папке versions.");
            }

            if (!jarFiles.Contains(clientJar, StringComparer.OrdinalIgnoreCase))
            {
                jarFiles.Add(clientJar);
            }

            // Переводим все пути classpath в относительные от _gamePath с прямыми слэшами '/'
            // Это полностью решает проблему кириллицы, пробелов и экранирования '\' в @argfile!
            char pathSeparator = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ';' : ':';
            var relativeJars = jarFiles
                .Select(j => ToRelativeUnixPath(_gamePath, j))
                .Distinct(StringComparer.Ordinal);

            string classPath = string.Join(pathSeparator, relativeJars);
            string mainClass = "net.fabricmc.loader.impl.launch.knot.KnotClient";

            string nativesFullPath = ResolveNativesPath(Path.Combine(_gamePath, "bin"));
            string nativesRelPath = Directory.Exists(nativesFullPath)
                ? ToRelativeUnixPath(_gamePath, nativesFullPath)
                : "bin";

            string assetIndexId = ResolveAssetIndex(versionsPath, assetsPath, cleanVersion);
            string offlineUuid = CreateOfflineUuid(username);

            // В java_args.txt пишем только JVM-флаги и classpath с безопасными относительными путями
            string argsFilePath = Path.Combine(_gamePath, "java_args.txt");
            int ramMb = allocatedRamMb is > 512 ? allocatedRamMb.Value : CalculateSafeRamMb();
            var jvmArgs = new List<string>
            {
                $"-Xmx{ramMb}M",
                "-XX:+UseG1GC",
                "-Dfile.encoding=UTF-8",
                $"\"-Djava.library.path={nativesRelPath}\"",
                "-cp",
                $"\"{classPath}\""
            };

            File.WriteAllLines(argsFilePath, jvmArgs, new UTF8Encoding(false));

            onProgress?.Invoke("Запуск Minecraft...", 90);

            string crashLogPath = Path.Combine(_gamePath, "launcher_crash.log");
            try { if (File.Exists(crashLogPath)) File.Delete(crashLogPath); } catch { }

            var startInfo = new ProcessStartInfo
            {
                FileName = javaPath,
                WorkingDirectory = _gamePath,
                UseShellExecute = false,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };

            // Передаём параметры через ArgumentList (без ручного экранирования кавычек)
            startInfo.ArgumentList.Add("@java_args.txt");
            startInfo.ArgumentList.Add(mainClass);
            startInfo.ArgumentList.Add("--username");
            startInfo.ArgumentList.Add(username);
            startInfo.ArgumentList.Add("--version");
            startInfo.ArgumentList.Add(cleanVersion);
            startInfo.ArgumentList.Add("--gameDir");
            startInfo.ArgumentList.Add(".");
            startInfo.ArgumentList.Add("--assetsDir");
            startInfo.ArgumentList.Add("assets");
            startInfo.ArgumentList.Add("--assetIndex");
            startInfo.ArgumentList.Add(assetIndexId);
            startInfo.ArgumentList.Add("--uuid");
            startInfo.ArgumentList.Add(offlineUuid);
            startInfo.ArgumentList.Add("--accessToken");
            startInfo.ArgumentList.Add("0");
            startInfo.ArgumentList.Add("--userType");
            startInfo.ArgumentList.Add("legacy");

            if (autoConnect)
            {
                startInfo.ArgumentList.Add("--server");
                startInfo.ArgumentList.Add("mc.capeland.ru");
                startInfo.ArgumentList.Add("--port");
                startInfo.ArgumentList.Add("25565");
            }

            using var process = new Process { StartInfo = startInfo };
            var logBuilder = new StringBuilder();
            bool captureLogs = true;

            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null && captureLogs)
                    lock (logBuilder) logBuilder.AppendLine(e.Data);
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null && captureLogs)
                    lock (logBuilder) logBuilder.AppendLine("[STDERR] " + e.Data);
            };

            try
            {
                if (!process.Start())
                    throw new Exception("Операционная система не смогла запустить процесс Java.");

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            catch (Exception ex)
            {
                throw new Exception($"Не удалось запустить Java ({javaPath}): {ex.Message}");
            }

            onProgress?.Invoke("Инициализация клиента...", 100);

            // Ждём до 5 секунд, проверяя каждую секунду на ранний краш
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(500);
                if (process.HasExited) break;
            }

            if (process.HasExited && process.ExitCode != 0)
            {
                // Даём асинхронным потокам чтения дочитать хвост вывода
                try { process.WaitForExit(1000); } catch { }
                await Task.Delay(150);

                string fullLog;
                lock (logBuilder)
                {
                    fullLog = logBuilder.ToString();
                }

                File.WriteAllText(crashLogPath, fullLog, new UTF8Encoding(false));

                string? firstErrorLine = fullLog
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault(l =>
                        l.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
                        l.Contains("Error", StringComparison.OrdinalIgnoreCase) ||
                        l.Contains("UnsupportedClassVersionError", StringComparison.OrdinalIgnoreCase));

                string hint = firstErrorLine != null ? $"\nПричина: {firstErrorLine}" : "";
                throw new Exception(
                    $"Игра аварийно закрылась с кодом {process.ExitCode}.{hint}\nЛог сохранён в: launcher_crash.log");
            }

            // Игра успешно запустилась — перестаём копить логи в память и отпускаем обёртку Process
            captureLogs = false;
            try { process.CancelOutputRead(); } catch { }
            try { process.CancelErrorRead(); } catch { }
        });
    }

    private static string ToRelativeUnixPath(string basePath, string targetPath)
    {
        string rel = Path.GetRelativePath(basePath, targetPath);
        return rel.Replace('\\', '/');
    }

    private static string CreateOfflineUuid(string username)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes($"OfflinePlayer:{username}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30); // version 3
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80); // IETF variant

        string hex = Convert.ToHexString(hash).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    private static string ResolveAssetIndex(string versionsPath, string assetsPath, string cleanVersion)
    {
        try
        {
            string versionJson = Path.Combine(versionsPath, cleanVersion, $"{cleanVersion}.json");
            if (File.Exists(versionJson))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(versionJson));
                if (doc.RootElement.TryGetProperty("assetIndex", out var ai) &&
                    ai.TryGetProperty("id", out var idProp))
                {
                    string? id = idProp.GetString();
                    if (!string.IsNullOrWhiteSpace(id)) return id;
                }
            }

            string indexesDir = Path.Combine(assetsPath, "indexes");
            if (Directory.Exists(indexesDir))
            {
                var jsonFiles = Directory.GetFiles(indexesDir, "*.json");
                if (jsonFiles.Length > 0)
                {
                    return Path.GetFileNameWithoutExtension(
                        jsonFiles.OrderByDescending(File.GetLastWriteTimeUtc).First());
                }
            }
        }
        catch { }

        return cleanVersion;
    }

    private static string ResolveNativesPath(string binPath)
    {
        if (!Directory.Exists(binPath)) return binPath;

        string nativeExt = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "*.dll"
            : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "*.dylib"
            : "*.so";

        if (Directory.GetFiles(binPath, nativeExt).Length > 0)
            return binPath;

        foreach (var dir in Directory.GetDirectories(binPath))
        {
            if (Directory.GetFiles(dir, nativeExt).Length > 0)
                return dir;
        }

        return binPath;
    }

    private void CleanUpOldFabricCache()
    {
        try
        {
            string fabricCache = Path.Combine(_gamePath, ".fabric");
            if (Directory.Exists(fabricCache))
            {
                Directory.Delete(fabricCache, true);
            }
        }
        catch { }
    }

    private List<string> ResolveLibraries(string librariesPath, string cleanVersion)
    {
        var result = new List<string>();
        if (!Directory.Exists(librariesPath)) return result;

        var allJars = Directory.GetFiles(librariesPath, "*.jar", SearchOption.AllDirectories);

        var filteredJars = allJars.Where(jar =>
        {
            string path = jar.Replace('\\', '/').ToLowerInvariant();
            string fileName = Path.GetFileName(path);

            if (path.Contains("/com/mojang/minecraft/") && !path.Contains(cleanVersion.ToLowerInvariant()))
                return false;

            if (path.Contains("minecraftforge") ||
                path.Contains("forgeautorenamingtool") ||
                path.Contains("modlauncher") ||
                path.Contains("asm-debug-all"))
                return false;

            // Отсеиваем нативы чужих ОС/архитектур
            if (fileName.Contains("-natives-"))
            {
                if (!IsNativeForCurrentPlatform(fileName))
                    return false;
            }

            return true;
        }).ToList();

        // Для ASM, fabric-loader и intermediary выбираем строго одну (новейшую по semver) версию
        SelectNewestArtifactGroup(filteredJars, j => j.Replace('\\', '/').Contains("/org/ow2/asm/"),
            j => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(j)) ?? ""));

        SelectNewestSingle(filteredJars,
            j => Path.GetFileName(j).StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase));

        SelectNewestSingle(filteredJars,
            j => Path.GetFileName(j).StartsWith("intermediary-", StringComparison.OrdinalIgnoreCase),
            preferredFilter: j => j.Contains(cleanVersion, StringComparison.OrdinalIgnoreCase));

        // Дедупликация по имени артефакта без версии (чтобы не попадали например gson-2.10 и gson-2.11 вместе)
        var byArtifact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var jar in filteredJars)
        {
            string key = ExtractArtifactGroupKey(librariesPath, jar);
            if (!byArtifact.TryGetValue(key, out var existing) || CompareJarVersion(jar, existing) > 0)
            {
                byArtifact[key] = jar;
            }
        }

        return byArtifact.Values.ToList();
    }

    private static bool IsNativeForCurrentPlatform(string fileName)
    {
        bool isWin = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        bool isMac = RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
        bool isLinux = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
        bool isArm64 = RuntimeInformation.OSArchitecture == Architecture.Arm64;

        if (isWin)
        {
            if (!fileName.Contains("-natives-windows")) return false;
            return isArm64 ? fileName.Contains("arm64") : !fileName.Contains("arm64") && !fileName.Contains("x86");
        }

        if (isMac)
        {
            if (!fileName.Contains("-natives-macos") && !fileName.Contains("-natives-osx")) return false;
            return isArm64 ? fileName.Contains("arm64") : !fileName.Contains("arm64");
        }

        if (isLinux)
        {
            if (!fileName.Contains("-natives-linux")) return false;
            return isArm64 ? fileName.Contains("arm64") : !fileName.Contains("arm64");
        }

        return true;
    }

    private static void SelectNewestArtifactGroup(
        List<string> jars,
        Func<string, bool> predicate,
        Func<string, string> groupKeySelector)
    {
        var matching = jars.Where(predicate).ToList();
        if (matching.Count == 0) return;

        jars.RemoveAll(j => matching.Contains(j));
        foreach (var group in matching.GroupBy(groupKeySelector))
        {
            string newest = group.OrderByDescending(ExtractVersionFromPath).First();
            jars.Add(newest);
        }
    }

    private static void SelectNewestSingle(
        List<string> jars,
        Func<string, bool> predicate,
        Func<string, bool>? preferredFilter = null)
    {
        var matching = jars.Where(predicate).ToList();
        if (matching.Count <= 1) return;

        jars.RemoveAll(j => matching.Contains(j));

        string chosen = (preferredFilter != null ? matching.Where(preferredFilter).ToList() : matching)
            .OrderByDescending(ExtractVersionFromPath)
            .FirstOrDefault() ?? matching.OrderByDescending(ExtractVersionFromPath).First();

        jars.Add(chosen);
    }

    private static string ExtractArtifactGroupKey(string librariesPath, string jarPath)
    {
        // Для Maven-структуры libraries/<group>/<artifact>/<version>/<jar> ключ — "<artifact>|<classifier>"
        string rel = Path.GetRelativePath(librariesPath, jarPath).Replace('\\', '/');
        string[] parts = rel.Split('/');
        string fileName = Path.GetFileNameWithoutExtension(jarPath);
        string classifier = fileName.Contains("-natives-") ? "-natives" : "";

        if (parts.Length >= 4)
        {
            string artifact = parts[^3];
            string group = string.Join('.', parts[..^3]);
            return $"{group}:{artifact}{classifier}";
        }

        return fileName;
    }

    private static int CompareJarVersion(string a, string b)
    {
        return ExtractVersionFromPath(a).CompareTo(ExtractVersionFromPath(b));
    }

    private static Version ExtractVersionFromPath(string jarPath)
    {
        string? verFolder = Path.GetFileName(Path.GetDirectoryName(jarPath));
        if (TryParseLooseVersion(verFolder, out var v1)) return v1;

        string fileName = Path.GetFileNameWithoutExtension(jarPath);
        var match = Regex.Match(fileName, @"(\d+\.\d+(?:\.\d+)?(?:\.\d+)?)");
        if (match.Success && TryParseLooseVersion(match.Groups[1].Value, out var v2)) return v2;

        return new Version(0, 0, 0, 0);
    }

    private static bool TryParseLooseVersion(string? raw, out Version result)
    {
        result = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string clean = raw.Split('-', '+')[0].Trim();
        if (Version.TryParse(clean, out var parsed))
        {
            result = new Version(
                Math.Max(0, parsed.Major),
                Math.Max(0, parsed.Minor),
                Math.Max(0, parsed.Build),
                Math.Max(0, parsed.Revision));
            return true;
        }
        return false;
    }

    private string? FindClientJar(string versionsPath, string librariesPath, string cleanVersion)
    {
        string exactVersionJar = Path.Combine(versionsPath, cleanVersion, $"{cleanVersion}.jar");
        if (File.Exists(exactVersionJar)) return exactVersionJar;

        if (Directory.Exists(versionsPath))
        {
            string exactDir = Path.Combine(versionsPath, cleanVersion);
            if (Directory.Exists(exactDir))
            {
                var exactJars = Directory.GetFiles(exactDir, "*.jar");
                if (exactJars.Length > 0) return exactJars[0];
            }

            var jars = Directory.GetFiles(versionsPath, "*.jar", SearchOption.AllDirectories);
            foreach (var jar in jars)
            {
                string name = Path.GetFileName(jar).ToLowerInvariant();
                if (!name.Contains("fabric-loader"))
                    return jar;
            }
        }

        string mojangLibDir = Path.Combine(librariesPath, "com", "mojang", "minecraft", cleanVersion);
        if (Directory.Exists(mojangLibDir))
        {
            var jars = Directory.GetFiles(mojangLibDir, "*.jar");
            if (jars.Length > 0) return jars[0];
        }

        string rootClientJar = Path.Combine(_gamePath, "client.jar");
        return File.Exists(rootClientJar) ? rootClientJar : null;
    }

    private string FindJavaPath()
    {
        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "javaw.exe" : "java";

        foreach (string baseDir in new[] { Path.Combine(_gamePath, "runtime"), Path.Combine(_gamePath, "java") })
        {
            if (!Directory.Exists(baseDir)) continue;

            var candidates = Directory.GetFiles(baseDir, exeName, SearchOption.AllDirectories)
                .OrderByDescending(p => GetJavaMajorFromReleaseFile(p))
                .ToList();

            if (candidates.Count > 0) return candidates[0];
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string[] roots =
            {
                @"C:\Program Files\Java",
                @"C:\Program Files\Eclipse Adoptium",
                @"C:\Program Files\Microsoft"
            };

            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.GetDirectories(root).OrderByDescending(d => d))
                {
                    string exe = Path.Combine(dir, "bin", "javaw.exe");
                    if (File.Exists(exe) && GetJavaMajorFromReleaseFile(exe) >= 25)
                        return exe;
                }
            }
        }

        return exeName;
    }

    private static int GetJavaMajorFromReleaseFile(string javaExePath)
    {
        try
        {
            string? binDir = Path.GetDirectoryName(javaExePath);
            string? javaHome = binDir != null ? Path.GetDirectoryName(binDir) : null;
            if (javaHome == null) return 0;

            string releaseFile = Path.Combine(javaHome, "release");
            if (File.Exists(releaseFile))
            {
                foreach (var line in File.ReadAllLines(releaseFile))
                {
                    if (line.StartsWith("JAVA_VERSION=", StringComparison.Ordinal))
                    {
                        var m = Regex.Match(line, @"""(\d+)");
                        if (m.Success && int.TryParse(m.Groups[1].Value, out int major))
                            return major;
                    }
                }
            }
        }
        catch { }

        return 0;
    }

    private static int CalculateSafeRamMb()
    {
        try
        {
            long totalBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
            int totalMb = (int)(totalBytes / (1024 * 1024));
            if (totalMb <= 4096) return 2048;
            if (totalMb <= 8192) return 3072;
            return 4096;
        }
        catch
        {
            return 3072;
        }
    }
}