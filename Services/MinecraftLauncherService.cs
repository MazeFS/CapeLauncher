#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public sealed class MinecraftLauncherService
{
    private readonly string _gamePath;
    private readonly ModManagerService _modManager;

    public MinecraftLauncherService(string gamePath, ModManagerService? modManager = null)
    {
        _gamePath = Path.GetFullPath(gamePath);
        _modManager = modManager ?? new ModManagerService();
    }

    public async Task LaunchAsync(
        string username,
        string minecraftVersion,
        bool autoConnect,
        int? allocatedRamMb,
        Action<string, double>? onProgress,
        int requiredJavaMajor = 25,
        CancellationToken cancellationToken = default)
    {
        onProgress?.Invoke("Поиск Java...", 10);
        string javaPath = await Task.Run(() => FindJavaPath(requiredJavaMajor), cancellationToken);

        await Task.Run(CleanUpOldFabricCache, cancellationToken);

        string librariesPath = Path.Combine(_gamePath, "libraries");
        string versionsPath = Path.Combine(_gamePath, "versions");
        string assetsPath = Path.Combine(_gamePath, "assets");
        string cleanVersion = minecraftVersion.Replace("-fabric", "", StringComparison.OrdinalIgnoreCase).Trim();

        onProgress?.Invoke("Проверка библиотек и нативных компонентов...", 25);
        await EnsurePlatformLibrariesAsync(versionsPath, librariesPath, cleanVersion, onProgress, cancellationToken);

        onProgress?.Invoke("Сборка classpath...", 55);
        List<string> jarFiles = await Task.Run(() => ResolveLibraries(librariesPath, cleanVersion), cancellationToken);

        bool hasFabricLoader = jarFiles.Any(j =>
            Path.GetFileName(j).StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase) &&
            new FileInfo(j).Length > 0);

        if (!hasFabricLoader && minecraftVersion.Contains("fabric", StringComparison.OrdinalIgnoreCase))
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

        onProgress?.Invoke("Подготовка нативных библиотек...", 70);
        string nativesFolderName = $"natives-{GetOsToken()}-{GetArchToken()}";
        string nativesFullPath = Path.Combine(_gamePath, "bin", nativesFolderName);
        await Task.Run(() => ExtractNativesFromJars(jarFiles, nativesFullPath), cancellationToken);

        char pathSeparator = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ';' : ':';
        var relativeJars = jarFiles
            .Select(j => ToRelativeUnixPath(_gamePath, j))
            .Distinct(StringComparer.Ordinal);

        string classPath = string.Join(pathSeparator, relativeJars);
        string mainClass = ResolveMainClass(versionsPath, cleanVersion, minecraftVersion, hasFabricLoader);
        string nativesRelPath = ToRelativeUnixPath(_gamePath, nativesFullPath);
        string assetIndexId = ResolveAssetIndex(versionsPath, assetsPath, cleanVersion);
        string offlineUuid = CreateOfflineUuid(username);

        string argsFilePath = Path.Combine(_gamePath, "java_args.txt");
        int ramMb = allocatedRamMb is > 512 ? allocatedRamMb.Value : CalculateSafeRamMb();

        var jvmArgs = new List<string>
        {
            $"-Xmx{ramMb}M",
            "-XX:+UseG1GC",
            "-Dfile.encoding=UTF-8"
        };

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            jvmArgs.Add("-XstartOnFirstThread");
        }

        jvmArgs.Add(EscapeArgFileToken($"-Djava.library.path={nativesRelPath}"));
        jvmArgs.Add("-cp");
        jvmArgs.Add(EscapeArgFileToken(classPath));

        await File.WriteAllLinesAsync(argsFilePath, jvmArgs, new UTF8Encoding(false), cancellationToken);

        onProgress?.Invoke("Запуск Minecraft...", 85);

        string gameLogPath = Path.Combine(_gamePath, "launcher_game.log");
        string crashLogPath = Path.Combine(_gamePath, "launcher_crash.log");
        TryDeleteFile(gameLogPath);
        TryDeleteFile(crashLogPath);

        var gameArgs = new List<string>
        {
            "@java_args.txt",
            mainClass,
            "--username", username,
            "--version", cleanVersion,
            "--gameDir", ".",
            "--assetsDir", "assets",
            "--assetIndex", assetIndexId,
            "--uuid", offlineUuid,
            "--accessToken", "0",
            "--userType", "legacy"
        };

        if (autoConnect)
        {
            gameArgs.Add("--server");
            gameArgs.Add("mc.capeland.ru");
            gameArgs.Add("--port");
            gameArgs.Add("25565");
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            await LaunchWindowsAsync(javaPath, gameArgs, gameLogPath, crashLogPath, onProgress, cancellationToken);
        }
        else
        {
            await LaunchUnixAsync(javaPath, gameArgs, gameLogPath, crashLogPath, onProgress, cancellationToken);
        }
    }

    private static string ResolveMainClass(string versionsPath, string cleanVersion, string fullVersion, bool hasFabricLoader)
    {
        bool isFabric = hasFabricLoader || fullVersion.Contains("fabric", StringComparison.OrdinalIgnoreCase);

        if (isFabric)
        {
            string fabricVersionJson = Path.Combine(versionsPath, fullVersion, $"{fullVersion}.json");
            string? customFabricMain = TryReadKnotMainClass(fabricVersionJson);
            if (!string.IsNullOrEmpty(customFabricMain))
            {
                return customFabricMain;
            }

            if (Directory.Exists(versionsPath))
            {
                foreach (string jsonFile in Directory.GetFiles(versionsPath, "*.json", SearchOption.AllDirectories))
                {
                    string? candidate = TryReadKnotMainClass(jsonFile);
                    if (!string.IsNullOrEmpty(candidate))
                    {
                        return candidate;
                    }
                }
            }

            return "net.fabricmc.loader.impl.launch.knot.KnotClient";
        }

        string vanillaJson = Path.Combine(versionsPath, cleanVersion, $"{cleanVersion}.json");
        return TryReadAnyMainClass(vanillaJson) ?? "net.minecraft.client.main.Main";
    }

    private static string? TryReadKnotMainClass(string jsonPath)
    {
        string? mc = TryReadAnyMainClass(jsonPath);
        return (!string.IsNullOrEmpty(mc) && mc.Contains("knot", StringComparison.OrdinalIgnoreCase)) ? mc : null;
    }

    private static string? TryReadAnyMainClass(string jsonPath)
    {
        try
        {
            if (!File.Exists(jsonPath)) return null;

            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            if (doc.RootElement.TryGetProperty("mainClass", out var mcProp) && mcProp.ValueKind == JsonValueKind.String)
            {
                string? val = mcProp.GetString();
                if (!string.IsNullOrWhiteSpace(val)) return val.Trim();
            }
        }
        catch
        {
        }

        return null;
    }

    private async Task LaunchUnixAsync(
        string javaPath,
        List<string> gameArgs,
        string gameLogPath,
        string crashLogPath,
        Action<string, double>? onProgress,
        CancellationToken cancellationToken)
    {
        if (Path.IsPathRooted(javaPath))
        {
            ModManagerService.EnsureUnixExecutable(javaPath);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "/bin/sh",
            WorkingDirectory = _gamePath,
            UseShellExecute = false,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            CreateNoWindow = true
        };

        startInfo.Environment["CAPELAND_LOG"] = gameLogPath;
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("j=\"$1\"; shift; exec \"$j\" \"$@\" > \"$CAPELAND_LOG\" 2>&1");
        startInfo.ArgumentList.Add("sh");
        startInfo.ArgumentList.Add(javaPath);
        foreach (string arg in gameArgs)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                throw new Exception("Операционная система не смогла запустить процесс Java.");
            }
        }
        catch (Exception ex)
        {
            throw new Exception($"Не удалось запустить Java ({javaPath}): {ex.Message}");
        }

        onProgress?.Invoke("Инициализация клиента...", 95);

        await WaitForGameStartupAsync(process, gameLogPath, crashLogPath, onProgress, cancellationToken);
    }

    private async Task LaunchWindowsAsync(
        string javaPath,
        List<string> gameArgs,
        string gameLogPath,
        string crashLogPath,
        Action<string, double>? onProgress,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = javaPath,
            WorkingDirectory = _gamePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (string arg in gameArgs)
        {
            startInfo.ArgumentList.Add(arg);
        }

        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        var logLock = new object();
        var logWriter = new StreamWriter(
            new FileStream(gameLogPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(false))
        {
            AutoFlush = true
        };
        bool writerDisposed = false;

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (logLock)
            {
                if (!writerDisposed) logWriter.WriteLine(e.Data);
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (logLock)
            {
                if (!writerDisposed) logWriter.WriteLine("[STDERR] " + e.Data);
            }
        };

        process.Exited += (_, _) =>
        {
            lock (logLock)
            {
                if (!writerDisposed)
                {
                    writerDisposed = true;
                    try { logWriter.Dispose(); } catch { }
                }
            }
            try { process.Dispose(); } catch { }
        };

        try
        {
            if (!process.Start())
            {
                lock (logLock)
                {
                    writerDisposed = true;
                    logWriter.Dispose();
                }
                process.Dispose();
                throw new Exception("Операционная система не смогла запустить процесс Java.");
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            lock (logLock)
            {
                if (!writerDisposed)
                {
                    writerDisposed = true;
                    try { logWriter.Dispose(); } catch { }
                }
            }
            try { process.Dispose(); } catch { }
            throw new Exception($"Не удалось запустить Java ({javaPath}): {ex.Message}");
        }

        onProgress?.Invoke("Инициализация клиента...", 95);

        try
        {
            await WaitForGameStartupAsync(process, gameLogPath, crashLogPath, onProgress, cancellationToken);
        }
        catch
        {
            lock (logLock)
            {
                if (!writerDisposed)
                {
                    writerDisposed = true;
                    try { logWriter.Dispose(); } catch { }
                }
            }
            try { process.Dispose(); } catch { }
            throw;
        }
    }

    private async Task WaitForGameStartupAsync(
        Process process,
        string gameLogPath,
        string crashLogPath,
        Action<string, double>? onProgress,
        CancellationToken cancellationToken)
    {
        const int maxWaitTicks = 30;
        for (int i = 0; i < maxWaitTicks; i++)
        {
            await Task.Delay(500, cancellationToken);

            if (process.HasExited)
            {
                await Task.Delay(200, cancellationToken);
                string logContent = ReadSharedLogTail(gameLogPath);

                if (process.ExitCode != 0 || ContainsFatalStartupError(logContent))
                {
                    SaveCrashLog(crashLogPath, logContent);
                    string hint = ExtractFirstErrorHint(logContent);
                    throw new Exception(
                        $"Игра аварийно закрылась с кодом {process.ExitCode}.{hint}\nЛог сохранён в: launcher_crash.log");
                }
                return;
            }

            if (i >= 4 && IsClientWindowInitialized(gameLogPath))
            {
                onProgress?.Invoke("Minecraft запущен!", 100);
                return;
            }
        }

        onProgress?.Invoke("Инициализация клиента...", 100);
    }

    private bool IsClientWindowInitialized(string gameLogPath)
    {
        string content = ReadSharedLogTail(gameLogPath);
        if (IsStartupMarkerPresent(content)) return true;

        string latestLog = Path.Combine(_gamePath, "logs", "latest.log");
        string mcLogContent = ReadSharedLogTail(latestLog);
        return IsStartupMarkerPresent(mcLogContent);
    }

    private static bool IsStartupMarkerPresent(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return text.Contains("Setting user:", StringComparison.Ordinal) ||
               text.Contains("Backend library: LWJGL", StringComparison.Ordinal) ||
               text.Contains("OpenAL initialized", StringComparison.Ordinal) ||
               text.Contains("Created: ", StringComparison.Ordinal);
    }

    private static bool ContainsFatalStartupError(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        return text.Contains("UnsatisfiedLinkError", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("UnsupportedClassVersionError", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Incompatible mods found", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Failed to launch", StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractFirstErrorHint(string fullLog)
    {
        if (string.IsNullOrWhiteSpace(fullLog)) return string.Empty;

        string? firstErrorLine = fullLog
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(l =>
                l.Contains("UnsatisfiedLinkError", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("UnsupportedClassVersionError", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("ClassNotFoundException", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("Exception", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("Error", StringComparison.OrdinalIgnoreCase));

        return firstErrorLine != null ? $"\nПричина: {firstErrorLine.Trim()}" : string.Empty;
    }

    private static string ReadSharedLogTail(string path)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void SaveCrashLog(string crashLogPath, string content)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(content))
            {
                File.WriteAllText(crashLogPath, content, new UTF8Encoding(false));
            }
        }
        catch
        {
        }
    }

    private async Task EnsurePlatformLibrariesAsync(
        string versionsPath,
        string librariesPath,
        string cleanVersion,
        Action<string, double>? onProgress,
        CancellationToken cancellationToken)
    {
        var missingArtifacts = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        CollectLibrariesFromVersionJsons(versionsPath, librariesPath, cleanVersion, missingArtifacts);
        CollectMissingLwjglNativesFallback(librariesPath, missingArtifacts);

        if (missingArtifacts.Count == 0) return;

        int total = missingArtifacts.Count;
        int current = 0;

        foreach (var kvp in missingArtifacts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            current++;
            string targetPath = kvp.Key;
            string fileName = Path.GetFileName(targetPath);

            onProgress?.Invoke($"Докачка библиотеки ({current}/{total}): {fileName}", 25 + (30.0 * current / total));

            bool downloaded = false;
            foreach (string url in kvp.Value)
            {
                try
                {
                    await _modManager.DownloadFileAsync(url, targetPath, null, cancellationToken);
                    if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
                    {
                        downloaded = true;
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                }
            }

            if (!downloaded && File.Exists(targetPath) && new FileInfo(targetPath).Length == 0)
            {
                TryDeleteFile(targetPath);
            }
        }
    }

    private void CollectLibrariesFromVersionJsons(
        string versionsPath,
        string librariesPath,
        string cleanVersion,
        Dictionary<string, List<string>> missingArtifacts)
    {
        if (!Directory.Exists(versionsPath)) return;

        var visitedJsons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        string primaryJson = Path.Combine(versionsPath, cleanVersion, $"{cleanVersion}.json");
        if (File.Exists(primaryJson))
        {
            queue.Enqueue(primaryJson);
        }

        foreach (string jsonFile in Directory.GetFiles(versionsPath, "*.json", SearchOption.AllDirectories))
        {
            queue.Enqueue(jsonFile);
        }

        string osName = GetMojangOsName();
        string nativeKey = $"natives-{osName}";

        while (queue.Count > 0)
        {
            string jsonPath = queue.Dequeue();
            if (!visitedJsons.Add(jsonPath) || !File.Exists(jsonPath)) continue;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                var root = doc.RootElement;

                if (root.TryGetProperty("inheritsFrom", out var inheritsProp) &&
                    inheritsProp.ValueKind == JsonValueKind.String)
                {
                    string? parentId = inheritsProp.GetString();
                    if (!string.IsNullOrWhiteSpace(parentId))
                    {
                        string parentJson = Path.Combine(versionsPath, parentId, $"{parentId}.json");
                        if (File.Exists(parentJson)) queue.Enqueue(parentJson);
                    }
                }

                if (!root.TryGetProperty("libraries", out var libsProp) || libsProp.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var lib in libsProp.EnumerateArray())
                {
                    if (!AreLibraryRulesAllowed(lib, osName)) continue;

                    if (lib.TryGetProperty("downloads", out var downloads))
                    {
                        if (downloads.TryGetProperty("artifact", out var artifact))
                        {
                            EnqueueArtifactIfMissing(artifact, librariesPath, missingArtifacts);
                        }

                        if (lib.TryGetProperty("natives", out var nativesObj) &&
                            nativesObj.TryGetProperty(osName, out var classifierTemplateProp) &&
                            classifierTemplateProp.ValueKind == JsonValueKind.String &&
                            downloads.TryGetProperty("classifiers", out var classifiers))
                        {
                            string? classifierKey = classifierTemplateProp.GetString()?
                                .Replace("${arch}", Environment.Is64BitOperatingSystem ? "64" : "32", StringComparison.Ordinal);

                            if (!string.IsNullOrEmpty(classifierKey) &&
                                classifiers.TryGetProperty(classifierKey, out var nativeArtifact))
                            {
                                EnqueueArtifactIfMissing(nativeArtifact, librariesPath, missingArtifacts);
                            }
                        }
                        else if (downloads.TryGetProperty("classifiers", out var classifiersFallback) &&
                                 classifiersFallback.TryGetProperty(nativeKey, out var directNativeArtifact))
                        {
                            EnqueueArtifactIfMissing(directNativeArtifact, librariesPath, missingArtifacts);
                        }
                    }
                    else if (lib.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
                    {
                        string? mavenCoord = nameProp.GetString();
                        string baseRepo = lib.TryGetProperty("url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                            ? (urlProp.GetString() ?? "https://libraries.minecraft.net/").TrimEnd('/') + "/"
                            : "https://libraries.minecraft.net/";

                        if (!string.IsNullOrWhiteSpace(mavenCoord) && TryMavenToRelativePath(mavenCoord, out string relPath))
                        {
                            string targetPath = Path.Combine(librariesPath, relPath.Replace('/', Path.DirectorySeparatorChar));
                            if (!File.Exists(targetPath) || new FileInfo(targetPath).Length == 0)
                            {
                                AddCandidateUrls(missingArtifacts, targetPath,
                                    baseRepo + relPath,
                                    "https://repo1.maven.org/maven2/" + relPath,
                                    "https://libraries.minecraft.net/" + relPath);
                            }
                        }
                    }
                }
            }
            catch
            {
            }
        }
    }

    private void CollectMissingLwjglNativesFallback(
        string librariesPath,
        Dictionary<string, List<string>> missingArtifacts)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;

        string lwjglRoot = Path.Combine(librariesPath, "org", "lwjgl");
        if (!Directory.Exists(lwjglRoot)) return;

        string classifier = GetLwjglNativeClassifier();

        foreach (string moduleDir in Directory.GetDirectories(lwjglRoot))
        {
            string moduleName = Path.GetFileName(moduleDir);
            if (moduleName.Contains("-natives-", StringComparison.OrdinalIgnoreCase)) continue;

            foreach (string versionDir in Directory.GetDirectories(moduleDir))
            {
                string version = Path.GetFileName(versionDir);
                string baseJar = Path.Combine(versionDir, $"{moduleName}-{version}.jar");
                if (!File.Exists(baseJar)) continue;

                bool moduleUsesNatives = Directory.GetFiles(versionDir, "*-natives-*.jar").Length > 0 ||
                                         IsCoreLwjglNativeModule(moduleName);
                if (!moduleUsesNatives) continue;

                string expectedNativeFileName = $"{moduleName}-{version}-{classifier}.jar";
                string expectedNativePath = Path.Combine(versionDir, expectedNativeFileName);

                if (File.Exists(expectedNativePath) && new FileInfo(expectedNativePath).Length > 0) continue;

                string relUrlPath = $"org/lwjgl/{moduleName}/{version}/{expectedNativeFileName}";
                AddCandidateUrls(missingArtifacts, expectedNativePath,
                    "https://libraries.minecraft.net/" + relUrlPath,
                    "https://repo1.maven.org/maven2/" + relUrlPath);
            }
        }
    }

    private static bool IsCoreLwjglNativeModule(string moduleName) =>
        moduleName is "lwjgl" or "lwjgl-glfw" or "lwjgl-jemalloc" or "lwjgl-openal" or
        "lwjgl-opengl" or "lwjgl-stb" or "lwjgl-tinyfd" or "lwjgl-freetype";

    private static void EnqueueArtifactIfMissing(
        JsonElement artifact,
        string librariesPath,
        Dictionary<string, List<string>> missingArtifacts)
    {
        if (!artifact.TryGetProperty("path", out var pathProp) ||
            !artifact.TryGetProperty("url", out var urlProp))
        {
            return;
        }

        string? relPath = pathProp.GetString();
        string? url = urlProp.GetString();
        if (string.IsNullOrWhiteSpace(relPath) || string.IsNullOrWhiteSpace(url)) return;

        string targetPath = Path.Combine(librariesPath, relPath.Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0) return;

        AddCandidateUrls(missingArtifacts, targetPath, url, "https://repo1.maven.org/maven2/" + relPath.TrimStart('/'));
    }

    private static void AddCandidateUrls(Dictionary<string, List<string>> map, string targetPath, params string[] urls)
    {
        if (!map.TryGetValue(targetPath, out var list))
        {
            list = new List<string>();
            map[targetPath] = list;
        }

        foreach (string u in urls)
        {
            if (!string.IsNullOrWhiteSpace(u) && !list.Contains(u, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(u);
            }
        }
    }

    private static bool AreLibraryRulesAllowed(JsonElement lib, string currentOs)
    {
        if (!lib.TryGetProperty("rules", out var rulesProp) || rulesProp.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        bool allowed = false;
        string currentArch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x86_64";

        foreach (var rule in rulesProp.EnumerateArray())
        {
            string action = rule.TryGetProperty("action", out var actProp) ? actProp.GetString() ?? "allow" : "allow";
            bool matches = true;

            if (rule.TryGetProperty("os", out var osProp) && osProp.ValueKind == JsonValueKind.Object)
            {
                if (osProp.TryGetProperty("name", out var osNameProp) && osNameProp.ValueKind == JsonValueKind.String)
                {
                    if (!string.Equals(osNameProp.GetString(), currentOs, StringComparison.OrdinalIgnoreCase))
                    {
                        matches = false;
                    }
                }

                if (matches && osProp.TryGetProperty("arch", out var archProp) && archProp.ValueKind == JsonValueKind.String)
                {
                    string reqArch = archProp.GetString() ?? string.Empty;
                    bool archMatch = reqArch switch
                    {
                        "x86" => !Environment.Is64BitOperatingSystem,
                        "arm64" or "aarch64" => currentArch == "arm64",
                        "x64" or "x86_64" or "amd64" => currentArch == "x86_64",
                        _ => true
                    };
                    if (!archMatch) matches = false;
                }
            }

            if (matches)
            {
                allowed = string.Equals(action, "allow", StringComparison.OrdinalIgnoreCase);
            }
        }

        return allowed;
    }

    private static bool TryMavenToRelativePath(string coordinate, out string relativePath)
    {
        relativePath = string.Empty;
        string[] mainParts = coordinate.Split('@');
        string ext = mainParts.Length > 1 ? mainParts[1] : "jar";
        string[] parts = mainParts[0].Split(':');

        if (parts.Length < 3) return false;

        string groupPath = parts[0].Replace('.', '/');
        string artifact = parts[1];
        string version = parts[2];
        string classifier = parts.Length > 3 ? "-" + parts[3] : string.Empty;

        relativePath = $"{groupPath}/{artifact}/{version}/{artifact}-{version}{classifier}.{ext}";
        return true;
    }

    private static void ExtractNativesFromJars(List<string> jarFiles, string nativesDestDir)
    {
        Directory.CreateDirectory(nativesDestDir);

        foreach (string jar in jarFiles)
        {
            string fileName = Path.GetFileName(jar);
            if (!fileName.Contains("-natives-", StringComparison.OrdinalIgnoreCase)) continue;
            if (!File.Exists(jar)) continue;

            try
            {
                using var archive = ZipFile.OpenRead(jar);
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    string entryName = entry.Name;

                    bool isNativeBinary =
                        entryName.EndsWith(".so", StringComparison.OrdinalIgnoreCase) ||
                        entryName.Contains(".so.", StringComparison.OrdinalIgnoreCase) ||
                        entryName.EndsWith(".dylib", StringComparison.OrdinalIgnoreCase) ||
                        entryName.EndsWith(".jnilib", StringComparison.OrdinalIgnoreCase) ||
                        entryName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

                    if (!isNativeBinary) continue;

                    string outPath = Path.Combine(nativesDestDir, entryName);
                    if (File.Exists(outPath) && new FileInfo(outPath).Length == entry.Length) continue;

                    entry.ExtractToFile(outPath, overwrite: true);
                    ModManagerService.EnsureUnixExecutable(outPath);
                }
            }
            catch
            {
            }
        }

        ModManagerService.RemoveMacQuarantine(nativesDestDir);
    }

    private static string EscapeArgFileToken(string arg)
    {
        if (string.IsNullOrEmpty(arg)) return "\"\"";

        bool needsQuotes = arg.Any(c => char.IsWhiteSpace(c) || c == '#' || c == '"' || c == '\'');
        if (!needsQuotes) return arg;

        return "\"" + arg.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private static string GetMojangOsName() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" :
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "osx" : "linux";

    private static string GetOsToken() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" :
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "macos" : "linux";

    private static string GetArchToken() =>
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    private static string GetLwjglNativeClassifier()
    {
        string os = GetOsToken();
        bool isArm64 = RuntimeInformation.OSArchitecture == Architecture.Arm64;
        return isArm64 ? $"natives-{os}-arm64" : $"natives-{os}";
    }

    private static string ToRelativeUnixPath(string basePath, string targetPath) =>
        Path.GetRelativePath(basePath, targetPath).Replace('\\', '/');

    private static string CreateOfflineUuid(string username)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes($"OfflinePlayer:{username}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);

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
                string[] jsonFiles = Directory.GetFiles(indexesDir, "*.json");
                if (jsonFiles.Length > 0)
                {
                    return Path.GetFileNameWithoutExtension(
                        jsonFiles.OrderByDescending(File.GetLastWriteTimeUtc).First());
                }
            }
        }
        catch
        {
        }

        return cleanVersion;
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
        catch
        {
        }
    }

    private List<string> ResolveLibraries(string librariesPath, string cleanVersion)
    {
        var result = new List<string>();
        if (!Directory.Exists(librariesPath)) return result;

        string[] allJars = Directory.GetFiles(librariesPath, "*.jar", SearchOption.AllDirectories);

        var filteredJars = allJars.Where(jar =>
        {
            if (new FileInfo(jar).Length == 0) return false;

            string path = jar.Replace('\\', '/').ToLowerInvariant();
            string fileName = Path.GetFileName(path);

            if (path.Contains("/com/mojang/minecraft/") && !path.Contains(cleanVersion.ToLowerInvariant()))
                return false;

            if (path.Contains("minecraftforge") ||
                path.Contains("forgeautorenamingtool") ||
                path.Contains("modlauncher") ||
                path.Contains("asm-debug-all"))
                return false;

            if (fileName.Contains("-natives-") && !IsNativeForCurrentPlatform(fileName))
                return false;

            return true;
        }).ToList();

        SelectNewestArtifactGroup(filteredJars, j => j.Replace('\\', '/').Contains("/org/ow2/asm/"),
            j => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(j)) ?? ""));

        SelectNewestSingle(filteredJars,
            j => Path.GetFileName(j).StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase));

        SelectNewestSingle(filteredJars,
            j => Path.GetFileName(j).StartsWith("intermediary-", StringComparison.OrdinalIgnoreCase),
            preferredFilter: j => j.Contains(cleanVersion, StringComparison.OrdinalIgnoreCase));

        var byArtifact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string jar in filteredJars)
        {
            string key = ExtractArtifactGroupKey(librariesPath, jar);
            if (!byArtifact.TryGetValue(key, out string? existing) || CompareJarVersion(jar, existing) > 0)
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
            return isArm64
                ? fileName.Contains("arm64")
                : !fileName.Contains("arm64") && !fileName.Contains("x86");
        }

        if (isMac)
        {
            if (!fileName.Contains("-natives-macos") && !fileName.Contains("-natives-osx")) return false;
            return isArm64
                ? fileName.Contains("arm64")
                : !fileName.Contains("arm64");
        }

        if (isLinux)
        {
            if (!fileName.Contains("-natives-linux")) return false;
            return isArm64
                ? fileName.Contains("arm64")
                : !fileName.Contains("arm64") && !fileName.Contains("arm32") && !fileName.Contains("x86");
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

    private static int CompareJarVersion(string a, string b) =>
        ExtractVersionFromPath(a).CompareTo(ExtractVersionFromPath(b));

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
                string[] exactJars = Directory.GetFiles(exactDir, "*.jar");
                if (exactJars.Length > 0) return exactJars[0];
            }

            foreach (string jar in Directory.GetFiles(versionsPath, "*.jar", SearchOption.AllDirectories))
            {
                string name = Path.GetFileName(jar).ToLowerInvariant();
                if (!name.Contains("fabric-loader"))
                    return jar;
            }
        }

        string mojangLibDir = Path.Combine(librariesPath, "com", "mojang", "minecraft", cleanVersion);
        if (Directory.Exists(mojangLibDir))
        {
            string[] jars = Directory.GetFiles(mojangLibDir, "*.jar");
            if (jars.Length > 0) return jars[0];
        }

        string rootClientJar = Path.Combine(_gamePath, "client.jar");
        return File.Exists(rootClientJar) ? rootClientJar : null;
    }

    private string FindJavaPath(int minJavaMajor)
    {
        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "javaw.exe" : "java";

        foreach (string baseDir in new[] { Path.Combine(_gamePath, "runtime"), Path.Combine(_gamePath, "java") })
        {
            if (!Directory.Exists(baseDir)) continue;

            var candidates = Directory.GetFiles(baseDir, exeName, SearchOption.AllDirectories)
                .OrderByDescending(GetJavaMajorFromReleaseFile)
                .ToList();

            if (candidates.Count > 0)
            {
                ModManagerService.EnsureRuntimeUnixPermissions(baseDir);
                return candidates[0];
            }
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string[] roots =
            {
                @"C:\Program Files\Java",
                @"C:\Program Files\Eclipse Adoptium",
                @"C:\Program Files\Microsoft"
            };

            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (string dir in Directory.GetDirectories(root).OrderByDescending(d => d))
                {
                    string exe = Path.Combine(dir, "bin", "javaw.exe");
                    if (File.Exists(exe) && GetJavaMajorFromReleaseFile(exe) >= minJavaMajor)
                        return exe;
                }
            }
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            const string jvmRoot = "/usr/lib/jvm";
            if (Directory.Exists(jvmRoot))
            {
                foreach (string dir in Directory.GetDirectories(jvmRoot).OrderByDescending(d => d))
                {
                    string exe = Path.Combine(dir, "bin", "java");
                    if (File.Exists(exe) && GetJavaMajorFromReleaseFile(exe) >= minJavaMajor)
                        return exe;
                }
            }
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            const string jvmRoot = "/Library/Java/JavaVirtualMachines";
            if (Directory.Exists(jvmRoot))
            {
                foreach (string dir in Directory.GetDirectories(jvmRoot).OrderByDescending(d => d))
                {
                    string exe = Path.Combine(dir, "Contents", "Home", "bin", "java");
                    if (File.Exists(exe) && GetJavaMajorFromReleaseFile(exe) >= minJavaMajor)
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
                foreach (string line in File.ReadAllLines(releaseFile))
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
        catch
        {
        }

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

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}