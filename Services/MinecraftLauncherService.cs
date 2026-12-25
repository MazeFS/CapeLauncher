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

public sealed record LaunchRequest(
    string Username,
    string VersionId,
    string VanillaVersionId,
    string GameDirectory,
    string? MainClass = null,
    string? AutoConnectServer = null,
    int? AllocatedRamMb = null,
    int RequiredJavaMajor = 25,
    string? ExtraJvmArgs = null,
    string? Uuid = null,
    string? AccessToken = null,
    string UserType = "legacy"
);

public sealed class MinecraftLauncherService : IMinecraftLauncherService
{
    private readonly string _sharedPath;
    private readonly IModManagerService _modManager;

    public MinecraftLauncherService(string sharedPath, IModManagerService? modManager = null)
    {
        _sharedPath = Path.GetFullPath(sharedPath);
        _modManager = modManager ?? new ModManagerService();
    }

    public Task LaunchAsync(
        string username,
        string minecraftVersion,
        bool autoConnect,
        int? allocatedRamMb,
        Action<string, double>? onProgress,
        int requiredJavaMajor = 25,
        CancellationToken cancellationToken = default)
    {
        string cleanVersion = minecraftVersion.Replace("-fabric", "", StringComparison.OrdinalIgnoreCase).Trim();
        var request = new LaunchRequest(
            Username: username,
            VersionId: minecraftVersion,
            VanillaVersionId: cleanVersion,
            GameDirectory: _sharedPath,
            AutoConnectServer: autoConnect ? "mc.capeland.ru:25565" : null,
            AllocatedRamMb: allocatedRamMb,
            RequiredJavaMajor: requiredJavaMajor);

        return LaunchAsync(request, onProgress, null, cancellationToken);
    }
    
    public async Task LaunchAsync(
        LaunchRequest request,
        Action<string, double>? onProgress = null,
        Action<Process>? onProcessStarted = null,
        CancellationToken cancellationToken = default)
    {
        string gameDir = Path.GetFullPath(request.GameDirectory);
        Directory.CreateDirectory(gameDir);

        onProgress?.Invoke("Поиск Java...", 10);
        string javaPath = await Task.Run(() => FindJavaPath(request.RequiredJavaMajor), cancellationToken);


        string librariesPath = Path.Combine(_sharedPath, "libraries");
        string versionsPath = Path.Combine(_sharedPath, "versions");
        string assetsPath = Path.Combine(_sharedPath, "assets");

        onProgress?.Invoke("Проверка библиотек и нативных компонентов...", 25);
        await EnsurePlatformLibrariesAsync(versionsPath, librariesPath, request.VersionId, request.VanillaVersionId, onProgress, cancellationToken);

        onProgress?.Invoke("Сборка classpath...", 55);
        List<string> jarFiles = await Task.Run(
            () => ResolveLibrariesForVersion(versionsPath, librariesPath, request.VersionId, request.VanillaVersionId),
            cancellationToken);
        
        string mainClass = ResolveMainClass(versionsPath, request, jarFiles);
        bool needsFabric = mainClass.Contains("knot", StringComparison.OrdinalIgnoreCase) ||
                           request.VersionId.Contains("fabric", StringComparison.OrdinalIgnoreCase);

        if (needsFabric && !jarFiles.Any(j => Path.GetFileName(j).StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase)))
        {
            await Task.Run(() => AppendFabricLibrariesForVanilla(librariesPath, request.VanillaVersionId, jarFiles), cancellationToken);
        }

        bool isBootstrapLauncher = mainClass.Contains("bootstraplauncher", StringComparison.OrdinalIgnoreCase) ||
                                   mainClass.Contains("modlauncher", StringComparison.OrdinalIgnoreCase);

        string? clientJar = FindClientJar(versionsPath, librariesPath, request.VanillaVersionId, request.VersionId);
        if (!isBootstrapLauncher)
        {
            if (string.IsNullOrEmpty(clientJar) || !File.Exists(clientJar))
            {
                throw new Exception($"Не найден .jar файл клиента для версии {request.VanillaVersionId}. Попробуйте проверить/переустановить ядро в настройках сборки.");
            }

            if (!jarFiles.Contains(clientJar, StringComparer.OrdinalIgnoreCase))
            {
                jarFiles.Add(clientJar);
            }
        }

        onProgress?.Invoke("Подготовка нативных библиотек...", 70);
        string nativesFolderName = $"natives-{GetOsToken()}-{GetArchToken()}";
        string nativesFullPath = Path.Combine(_sharedPath, "bin", nativesFolderName, SanitizeFolderName(request.VanillaVersionId));
        await Task.Run(() => ExtractNativesFromJars(jarFiles, nativesFullPath), cancellationToken);

        char pathSeparator = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ';' : ':';
        bool useAbsolutePaths = IsAsciiPath(_sharedPath);

        var formattedJars = jarFiles
            .Select(j => useAbsolutePaths ? j.Replace('\\', '/') : ToRelativeUnixPath(gameDir, j))
            .Distinct(StringComparer.Ordinal);

        string classPath = string.Join(pathSeparator, formattedJars);
        string nativesArgPath = useAbsolutePaths ? nativesFullPath.Replace('\\', '/') : ToRelativeUnixPath(gameDir, nativesFullPath);
        string librariesArgPath = useAbsolutePaths ? librariesPath.Replace('\\', '/') : ToRelativeUnixPath(gameDir, librariesPath);
        string assetsRelPath = ToRelativeUnixPath(gameDir, assetsPath);
        string assetIndexId = ResolveAssetIndex(versionsPath, assetsPath, request.VersionId, request.VanillaVersionId);
        string effectiveUuid = !string.IsNullOrWhiteSpace(request.Uuid) ? request.Uuid : CreateOfflineUuid(request.Username);
        string effectiveAccessToken = !string.IsNullOrWhiteSpace(request.AccessToken) ? request.AccessToken : "0";
        string effectiveUserType = !string.IsNullOrWhiteSpace(request.UserType) ? request.UserType : "legacy";
        string virtualAssetsPath = Path.Combine(assetsPath, "virtual", assetIndexId);
        string legacyAssetsRelPath = Directory.Exists(virtualAssetsPath)
            ? ToRelativeUnixPath(gameDir, virtualAssetsPath)
            : assetsRelPath;

        int ramMb = request.AllocatedRamMb is > 512 ? request.AllocatedRamMb.Value : CalculateSafeRamMb();

        var jsonChain = LoadVersionJsonChain(versionsPath, request.VersionId, request.VanillaVersionId);
        var (jsonJvmArgs, jsonGameArgs, usedLegacyMcArgs) = ExtractJsonArguments(
            jsonChain,
            nativesArgPath,
            librariesArgPath,
            classPath,
            pathSeparator.ToString(),
            request,
            assetsRelPath,
            legacyAssetsRelPath,
            assetIndexId,
            effectiveUuid,
            effectiveAccessToken,
            effectiveUserType);

        var rawJvmArgs = new List<string>
        {
            $"-Xmx{ramMb}M",
            "-XX:+UseG1GC",
            "-Dfile.encoding=UTF-8"
        };

        if (!string.IsNullOrWhiteSpace(request.ExtraJvmArgs))
        {
            rawJvmArgs.AddRange(SplitCommandLineArgs(request.ExtraJvmArgs));
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            rawJvmArgs.Add("-XstartOnFirstThread");
        }

        bool hasLibraryPath = false;
        bool hasClasspath = false;

        foreach (string jArg in jsonJvmArgs)
        {
            if (jArg.StartsWith("-Djava.library.path=", StringComparison.Ordinal)) hasLibraryPath = true;
            if (jArg == "-cp" || jArg == "-classpath") hasClasspath = true;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && jArg == "-XstartOnFirstThread") continue;
            rawJvmArgs.Add(jArg);
        }

        if (!hasLibraryPath)
        {
            rawJvmArgs.Add($"-Djava.library.path={nativesArgPath}");
        }

        if (!hasClasspath)
        {
            rawJvmArgs.Add("-cp");
            rawJvmArgs.Add(classPath);
        }

        int detectedJavaMajor = GetJavaMajorFromReleaseFile(javaPath);
        int effectiveJavaMajor = detectedJavaMajor > 0 ? detectedJavaMajor : request.RequiredJavaMajor;
        bool supportsArgFile = effectiveJavaMajor >= 9;

        onProgress?.Invoke("Запуск Minecraft...", 85);

        string gameLogPath = Path.Combine(gameDir, "launcher_game.log");
        string crashLogPath = Path.Combine(gameDir, "launcher_crash.log");
        TryDeleteFile(gameLogPath);
        TryDeleteFile(crashLogPath);

        var launchArgs = new List<string>();
        if (supportsArgFile)
        {
            string argsFilePath = Path.Combine(gameDir, "java_args.txt");
            await File.WriteAllLinesAsync(argsFilePath, rawJvmArgs.Select(EscapeArgFileToken), new UTF8Encoding(false), cancellationToken);
            launchArgs.Add("@java_args.txt");
        }
        else
        {
            launchArgs.AddRange(rawJvmArgs);
        }

        launchArgs.Add(mainClass);
        launchArgs.AddRange(jsonGameArgs);

        if (!usedLegacyMcArgs)
        {
            launchArgs.AddRange(new[]
            {
                "--username", request.Username,
                "--version", request.VanillaVersionId,
                "--gameDir", ".",
                "--assetsDir", assetsRelPath,
                "--assetIndex", assetIndexId,
                "--uuid", effectiveUuid,
                "--accessToken", effectiveAccessToken,
                "--userType", effectiveUserType
            });
        }

        if (!string.IsNullOrWhiteSpace(request.AutoConnectServer))
        {
            string[] hostPort = request.AutoConnectServer.Trim().Split(':');
            string host = hostPort[0];
            string port = hostPort.Length > 1 && int.TryParse(hostPort[1], out _) ? hostPort[1] : "25565";

            if (!string.IsNullOrWhiteSpace(host))
            {
                launchArgs.Add("--server");
                launchArgs.Add(host);
                launchArgs.Add("--port");
                launchArgs.Add(port);
            }
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            await LaunchWindowsAsync(javaPath, gameDir, launchArgs, gameLogPath, crashLogPath, onProgress, onProcessStarted, cancellationToken);
        }
        else
        {
            await LaunchUnixAsync(javaPath, gameDir, launchArgs, gameLogPath, crashLogPath, onProgress, onProcessStarted, cancellationToken);
        }
    }

    public bool HasRequiredJava(int requiredMajor)
    {
        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "javaw.exe" : "java";
        string runtimeDir = Path.Combine(_sharedPath, "runtime");
        if (!Directory.Exists(runtimeDir)) return false;

        int fileCount = 0;
        const int MaxFiles = 100;
        foreach (string file in Directory.EnumerateFiles(runtimeDir, exeName, SearchOption.AllDirectories))
        {
            if (fileCount++ >= MaxFiles) break;
            if (GetJavaMajorFromReleaseFile(file) == requiredMajor && IsJavaRuntimeIntact(file, requiredMajor))
                return true;
        }
        return false;
    }

    private static bool IsJavaRuntimeIntact(string javaExePath, int major)
    {
        try
        {
            string? binDir = Path.GetDirectoryName(javaExePath);
            string? jreHome = binDir != null ? Path.GetDirectoryName(binDir) : null;
            if (string.IsNullOrEmpty(jreHome)) return false;

            if (File.Exists(Path.Combine(jreHome, ".jre_ready"))) return true;

            if (major >= 9)
                return File.Exists(Path.Combine(jreHome, "lib", "modules"));

            return File.Exists(Path.Combine(jreHome, "lib", "rt.jar")) ||
                   File.Exists(Path.Combine(jreHome, "jre", "lib", "rt.jar"));
        }
        catch
        {
            return false;
        }
    }

    private static bool IsAsciiPath(string path)
    {
        foreach (char c in path)
        {
            if (c > 127) return false;
        }
        return true;
    }

    private static void AppendFabricLibrariesForVanilla(string librariesPath, string vanillaVersionId, List<string> jarFiles)
    {
        if (!Directory.Exists(librariesPath)) return;

        string[] allJars = Directory.GetFiles(librariesPath, "*.jar", SearchOption.AllDirectories);
        var fabricCandidates = new List<string>();

        foreach (string jar in allJars)
        {
            if (new FileInfo(jar).Length == 0) continue;
            string rel = Path.GetRelativePath(librariesPath, jar).Replace('\\', '/').ToLowerInvariant();

            bool isFabricTree =
                rel.StartsWith("net/fabricmc/", StringComparison.Ordinal) ||
                rel.StartsWith("org/ow2/asm/", StringComparison.Ordinal) ||
                rel.StartsWith("io/github/llamalad7/mixinextras-fabric/", StringComparison.Ordinal);

            if (!isFabricTree) continue;

            if (rel.StartsWith("net/fabricmc/intermediary/", StringComparison.Ordinal) &&
                !rel.Contains($"/{vanillaVersionId.ToLowerInvariant()}/", StringComparison.Ordinal))
            {
                continue;
            }

            fabricCandidates.Add(jar);
        }

        SelectNewestArtifactGroup(fabricCandidates, j => j.Replace('\\', '/').Contains("/org/ow2/asm/"),
            j => Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(j)) ?? ""));

        SelectNewestSingle(fabricCandidates,
            j => Path.GetFileName(j).StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase));

        SelectNewestSingle(fabricCandidates,
            j => Path.GetFileName(j).StartsWith("intermediary-", StringComparison.OrdinalIgnoreCase),
            preferredFilter: j => j.Contains(vanillaVersionId, StringComparison.OrdinalIgnoreCase));

        var byArtifact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string jar in fabricCandidates)
        {
            string key = ExtractArtifactGroupKey(librariesPath, jar);
            if (!byArtifact.TryGetValue(key, out string? existing) || CompareJarVersion(jar, existing) > 0)
            {
                byArtifact[key] = jar;
            }
        }

        var existingKeys = new HashSet<string>(
            jarFiles.Select(j => ExtractArtifactGroupKey(librariesPath, j)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var kvp in byArtifact)
        {
            if (existingKeys.Contains(kvp.Key))
            {
                jarFiles.RemoveAll(j => string.Equals(ExtractArtifactGroupKey(librariesPath, j), kvp.Key, StringComparison.OrdinalIgnoreCase));
            }
            jarFiles.Add(kvp.Value);
        }
    }

    private static string SanitizeFolderName(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_');
        }
        return sb.Length > 0 ? sb.ToString() : "default";
    }

    private static (List<string> JvmArgs, List<string> GameArgs, bool UsedLegacyMcArgs) ExtractJsonArguments(
        List<string> jsonChain,
        string nativesArgPath,
        string librariesArgPath,
        string classPath,
        string cpSep,
        LaunchRequest request,
        string assetsRelPath,
        string legacyAssetsRelPath,
        string assetIndexId,
        string uuid,
        string accessToken,
        string userType)
    {
        var jvmArgs = new List<string>();
        var gameArgs = new List<string>();
        bool usedLegacyMcArgs = false;
        string osName = GetMojangOsName();

        for (int i = 0; i < jsonChain.Count; i++)
        {
            try
            {
                using var doc = JsonDocument.Parse(jsonChain[i]);
                var root = doc.RootElement;

                if (root.TryGetProperty("arguments", out var argsObj))
                {
                    if (argsObj.TryGetProperty("jvm", out var jvmProp) && jvmProp.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var elem in jvmProp.EnumerateArray())
                        {
                            foreach (string raw in ExtractArgTokens(elem, osName))
                            {
                                string replaced = ReplacePlaceholders(raw, nativesArgPath, librariesArgPath, classPath, cpSep, request.VersionId);
                                if (!string.IsNullOrEmpty(replaced)) jvmArgs.Add(replaced);
                            }
                        }
                    }

                    if (i == 0 && argsObj.TryGetProperty("game", out var gameProp) && gameProp.ValueKind == JsonValueKind.Array)
                    {
                        var rawList = new List<string>();
                        foreach (var elem in gameProp.EnumerateArray())
                        {
                            rawList.AddRange(ExtractArgTokens(elem, osName));
                        }

                        FilterLoaderGameArgs(rawList, gameArgs);
                    }
                }
                else if (i == 0 && root.TryGetProperty("minecraftArguments", out var mcArgsProp) && mcArgsProp.ValueKind == JsonValueKind.String)
                {
                    string? legacy = mcArgsProp.GetString();
                    if (!string.IsNullOrWhiteSpace(legacy))
                    {
                        usedLegacyMcArgs = true;
                        foreach (string token in SplitCommandLineArgs(legacy))
                        {
                            gameArgs.Add(ReplaceLegacyGamePlaceholders(
                                token,
                                request.Username,
                                request.VanillaVersionId,
                                assetsRelPath,
                                legacyAssetsRelPath,
                                assetIndexId,
                                uuid,
                                accessToken,
                                userType));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "ExtractJsonArguments:ParseJson");
            }
        }

        return (jvmArgs, gameArgs, usedLegacyMcArgs);
    }

    private static string ReplaceLegacyGamePlaceholders(
        string raw,
        string username,
        string vanillaVersionId,
        string assetsRelPath,
        string legacyAssetsRelPath,
        string assetIndexId,
        string uuid,
        string accessToken,
        string userType)
    {
        return raw
            .Replace("${auth_player_name}", username, StringComparison.Ordinal)
            .Replace("${version_name}", vanillaVersionId, StringComparison.Ordinal)
            .Replace("${game_directory}", ".", StringComparison.Ordinal)
            .Replace("${assets_root}", assetsRelPath, StringComparison.Ordinal)
            .Replace("${game_assets}", legacyAssetsRelPath, StringComparison.Ordinal)
            .Replace("${assets_index_name}", assetIndexId, StringComparison.Ordinal)
            .Replace("${auth_uuid}", uuid, StringComparison.Ordinal)
            .Replace("${auth_access_token}", accessToken, StringComparison.Ordinal)
            .Replace("${auth_session}", accessToken, StringComparison.Ordinal)
            .Replace("${user_type}", userType, StringComparison.Ordinal)
            .Replace("${user_properties}", "{}", StringComparison.Ordinal)
            .Replace("${version_type}", "release", StringComparison.Ordinal);
    }

    private static void FilterLoaderGameArgs(List<string> rawList, List<string> output)
    {
        for (int k = 0; k < rawList.Count; k++)
        {
            string t = rawList[k];
            if (IsStandardMojangGameArg(t))
            {
                if (k + 1 < rawList.Count && !rawList[k + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    k++;
                }
                continue;
            }

            output.Add(t);
        }
    }

    private static bool IsStandardMojangGameArg(string arg) => arg is
        "--username" or "--version" or "--gameDir" or "--assetsDir" or
        "--assetIndex" or "--uuid" or "--accessToken" or "--userType" or
        "--versionType" or "--clientId" or "--xuid" or "--demo" or
        "--width" or "--height" or "--quickPlayPath" or
        "--quickPlaySingleplayer" or "--quickPlayMultiplayer" or "--quickPlayRealms";

    private static IEnumerable<string> ExtractArgTokens(JsonElement elem, string osName)
    {
        if (elem.ValueKind == JsonValueKind.String)
        {
            string? s = elem.GetString();
            if (!string.IsNullOrEmpty(s)) yield return s;
            yield break;
        }

        if (elem.ValueKind == JsonValueKind.Object)
        {
            if (!AreLibraryRulesAllowed(elem, osName)) yield break;

            if (elem.TryGetProperty("value", out var valProp))
            {
                if (valProp.ValueKind == JsonValueKind.String)
                {
                    string? s = valProp.GetString();
                    if (!string.IsNullOrEmpty(s)) yield return s;
                }
                else if (valProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var v in valProp.EnumerateArray())
                    {
                        string? s = v.GetString();
                        if (!string.IsNullOrEmpty(s)) yield return s;
                    }
                }
            }
        }
    }
    
    private static string ReplacePlaceholders(
        string raw,
        string nativesArgPath,
        string librariesArgPath,
        string classPath,
        string cpSep,
        string versionName)
    {
        return raw
            .Replace("${natives_directory}", nativesArgPath, StringComparison.Ordinal)
            .Replace("${library_directory}", librariesArgPath, StringComparison.Ordinal)
            .Replace("${classpath_separator}", cpSep, StringComparison.Ordinal)
            .Replace("${classpath}", classPath, StringComparison.Ordinal)
            .Replace("${version_name}", versionName, StringComparison.Ordinal)
            .Replace("${game_directory}", ".", StringComparison.Ordinal)
            .Replace("${launcher_name}", "CapeLand", StringComparison.Ordinal)
            .Replace("${launcher_version}", "2.0", StringComparison.Ordinal);
    }

    private static string ResolveMainClass(string versionsPath, LaunchRequest request, List<string> jarFiles)
    {
        if (!string.IsNullOrWhiteSpace(request.MainClass))
        {
            return request.MainClass;
        }

        string versionJson = Path.Combine(versionsPath, request.VersionId, $"{request.VersionId}.json");
        string? fromJson = TryReadAnyMainClass(versionJson);
        if (!string.IsNullOrEmpty(fromJson))
        {
            return fromJson;
        }

        bool hasFabricLoader = jarFiles.Any(j =>
            Path.GetFileName(j).StartsWith("fabric-loader-", StringComparison.OrdinalIgnoreCase));

        if (hasFabricLoader || request.VersionId.Contains("fabric", StringComparison.OrdinalIgnoreCase))
        {
            string fabricJson = Path.Combine(versionsPath, $"{request.VanillaVersionId}-fabric", $"{request.VanillaVersionId}-fabric.json");
            string? knotClass = TryReadKnotMainClass(fabricJson);
            if (!string.IsNullOrEmpty(knotClass)) return knotClass;

            return "net.fabricmc.loader.impl.launch.knot.KnotClient";
        }

        string vanillaJson = Path.Combine(versionsPath, request.VanillaVersionId, $"{request.VanillaVersionId}.json");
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
        catch (Exception ex)
        {
            Log.Catch(ex, "TryReadAnyMainClass");
        }

        return null;
    }

    private List<string> ResolveLibrariesForVersion(
        string versionsPath,
        string librariesPath,
        string versionId,
        string vanillaVersionId)
    {
        var chain = LoadVersionJsonChain(versionsPath, versionId, vanillaVersionId);
        if (chain.Count == 0)
        {
            return ResolveLibrariesLegacyScan(librariesPath, vanillaVersionId);
        }

        string osName = GetMojangOsName();
        var byArtifact = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (int i = chain.Count - 1; i >= 0; i--)
        {
            using var doc = JsonDocument.Parse(chain[i]);
            if (!doc.RootElement.TryGetProperty("libraries", out var libsProp) ||
                libsProp.ValueKind != JsonValueKind.Array)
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
                        AddLibraryByRelPath(artifact, librariesPath, byArtifact);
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
                            AddLibraryByRelPath(nativeArtifact, librariesPath, byArtifact);
                        }
                    }
                    else if (downloads.TryGetProperty("classifiers", out var classifiersFallback) &&
                             classifiersFallback.TryGetProperty($"natives-{osName}", out var directNative))
                    {
                        AddLibraryByRelPath(directNative, librariesPath, byArtifact);
                    }
                }
                else if (lib.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
                {
                    string? coord = nameProp.GetString();
                    if (!string.IsNullOrWhiteSpace(coord) && TryMavenToRelativePath(coord, out string relPath))
                    {
                        string fullPath = Path.Combine(librariesPath, relPath.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(fullPath) && new FileInfo(fullPath).Length > 0)
                        {
                            string key = ExtractArtifactGroupKey(librariesPath, fullPath);
                            byArtifact[key] = fullPath;
                        }
                    }
                }
            }
        }

        if (byArtifact.Count == 0)
        {
            return ResolveLibrariesLegacyScan(librariesPath, vanillaVersionId);
        }

        return byArtifact.Values.ToList();
    }

    private static void AddLibraryByRelPath(
        JsonElement artifact,
        string librariesPath,
        Dictionary<string, string> byArtifact)
    {
        if (!artifact.TryGetProperty("path", out var pathProp)) return;
        string? relPath = pathProp.GetString();
        if (string.IsNullOrWhiteSpace(relPath)) return;

        string fullPath = Path.Combine(librariesPath, relPath.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(fullPath) || new FileInfo(fullPath).Length == 0) return;

        string fileName = Path.GetFileName(fullPath).ToLowerInvariant();
        if (fileName.Contains("-natives-") && !IsNativeForCurrentPlatform(fileName)) return;

        string key = ExtractArtifactGroupKey(librariesPath, fullPath);
        byArtifact[key] = fullPath;
    }

    private static List<string> LoadVersionJsonChain(string versionsPath, string versionId, string vanillaVersionId)
    {
        var chain = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? currentId = versionId;
        while (!string.IsNullOrWhiteSpace(currentId) && visited.Add(currentId))
        {
            string jsonPath = Path.Combine(versionsPath, currentId, $"{currentId}.json");
            if (!File.Exists(jsonPath)) break;

            try
            {
                string content = File.ReadAllText(jsonPath, Encoding.UTF8);
                using var doc = JsonDocument.Parse(content);
                chain.Add(content);
                currentId = doc.RootElement.TryGetProperty("inheritsFrom", out var inh) && inh.ValueKind == JsonValueKind.String
                    ? inh.GetString()
                    : null;
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "LoadVersionJsonChain:ParseInheritsFrom");
                currentId = null;
            }
        }

        if (chain.Count == 0 && !string.Equals(versionId, vanillaVersionId, StringComparison.OrdinalIgnoreCase))
        {
            string vanillaPath = Path.Combine(versionsPath, vanillaVersionId, $"{vanillaVersionId}.json");
            if (File.Exists(vanillaPath))
            {
                try
                {
                    string content = File.ReadAllText(vanillaPath, Encoding.UTF8);
                    using var _ = JsonDocument.Parse(content);
                    chain.Add(content);
                }
                catch (Exception ex)
                {
                    Log.Catch(ex, "LoadVersionJsonChain:VanillaFallback");
                }
            }
        }

        return chain;
    }

    private async Task LaunchUnixAsync(
        string javaPath,
        string gameDir,
        List<string> gameArgs,
        string gameLogPath,
        string crashLogPath,
        Action<string, double>? onProgress,
        Action<Process>? onProcessStarted,
        CancellationToken cancellationToken)
    {
        if (Path.IsPathRooted(javaPath))
        {
            ModManagerService.EnsureUnixExecutable(javaPath);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "/bin/sh",
            WorkingDirectory = gameDir,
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

        var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                process.Dispose();
                throw new Exception("Операционная система не смогла запустить процесс Java.");
            }
        }
        catch (Exception ex)
        {
            process.Dispose();
            throw new Exception($"Не удалось запустить Java ({javaPath}): {ex.Message}");
        }

        onProcessStarted?.Invoke(process);
        onProgress?.Invoke("Инициализация клиента...", 95);

        try
        {
            await WaitForGameStartupAsync(process, gameDir, gameLogPath, crashLogPath, onProgress, cancellationToken);
        }
        catch (Exception ex)
        {
            try { process.Dispose(); } catch (Exception disposeEx) { Log.Catch(disposeEx, "LaunchUnixAsync:Dispose"); }
            Log.Catch(ex, "LaunchUnixAsync:WaitForGameStartupAsync");
            throw;
        }
    }

    private async Task LaunchWindowsAsync(
        string javaPath,
        string gameDir,
        List<string> gameArgs,
        string gameLogPath,
        string crashLogPath,
        Action<string, double>? onProgress,
        Action<Process>? onProcessStarted,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = javaPath,
            WorkingDirectory = gameDir,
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
                    try { logWriter.Dispose(); } catch (Exception wEx) { Log.Catch(wEx, "LaunchWindowsAsync:LogWriterDispose"); }
                }
            }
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

            onProcessStarted?.Invoke(process);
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
                    try { logWriter.Dispose(); } catch (Exception writerEx) { Log.Catch(writerEx, "MinecraftLauncherService:DisposeLogWriter"); }
                }
            }
            try { process.Dispose(); } catch (Exception disposeEx) { Log.Catch(disposeEx, "LaunchWindowsAsync:Start:Dispose"); }
            throw new Exception($"Не удалось запустить Java ({javaPath}): {ex.Message}");
        }

        onProgress?.Invoke("Инициализация клиента...", 95);

        try
        {
            await WaitForGameStartupAsync(process, gameDir, gameLogPath, crashLogPath, onProgress, cancellationToken);
        }
        catch (Exception ex)
        {
            lock (logLock)
            {
                if (!writerDisposed)
                {
                    writerDisposed = true;
                    try { logWriter.Dispose(); } catch (Exception disposeEx) { Log.Catch(disposeEx, "LaunchWindowsAsync:Wait:LogWriterDispose"); }
                }
            }
            try { process.Dispose(); } catch (Exception disposeEx) { Log.Catch(disposeEx, "LaunchWindowsAsync:Wait:ProcessDispose"); }
            Log.Catch(ex, "LaunchWindowsAsync:WaitForGameStartupAsync");
            throw;
        }
    }

    private async Task WaitForGameStartupAsync(
        Process process,
        string gameDir,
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
                        SaveCrashLog(crashLogPath, gameLogPath, logContent);
                        string hint = ExtractFirstErrorHint(logContent);
                        throw new Exception(
                            $"Игра аварийно закрылась с кодом {process.ExitCode}.{hint}\nПолный лог: {crashLogPath}");
                    }
                return;
            }

            if (i >= 4 && IsClientWindowInitialized(gameDir, gameLogPath))
            {
                onProgress?.Invoke("Minecraft запущен!", 100);
                return;
            }
        }

        onProgress?.Invoke("Инициализация клиента...", 100);
    }

    private static bool IsClientWindowInitialized(string gameDir, string gameLogPath)
    {
        string content = ReadSharedLogTail(gameLogPath);
        if (IsStartupMarkerPresent(content)) return true;

        string latestLog = Path.Combine(gameDir, "logs", "latest.log");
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

        string[] lines = fullLog.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        var tail = lines.TakeLast(12).ToArray();
        return "\n" + string.Join(Environment.NewLine, tail);
    }

    private static string ReadSharedLogTail(string path)
    {
        try
        {
            if (!File.Exists(path)) return string.Empty;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length == 0) return string.Empty;
            const long maxTailBytes = 64 * 1024;
            if (fs.Length > maxTailBytes)
                fs.Seek(fs.Length - maxTailBytes, SeekOrigin.Begin);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ReadSharedLogTail");
            return string.Empty;
        }
    }

    private static void SaveCrashLog(string crashLogPath, string gameLogPath, string fallbackContent)
    {
        try
        {
            if (File.Exists(gameLogPath) && new FileInfo(gameLogPath).Length > 0)
            {
                using var src = new FileStream(gameLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var dst = new FileStream(crashLogPath, FileMode.Create, FileAccess.Write, FileShare.None);
                src.CopyTo(dst);
                return;
            }

            if (!string.IsNullOrWhiteSpace(fallbackContent))
            {
                File.WriteAllText(crashLogPath, fallbackContent, new UTF8Encoding(false));
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "SaveCrashLog");
        }
    }

    private async Task EnsurePlatformLibrariesAsync(
        string versionsPath,
        string librariesPath,
        string versionId,
        string vanillaVersionId,
        Action<string, double>? onProgress,
        CancellationToken cancellationToken)
    {
        var missingArtifacts = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        CollectLibrariesFromVersionChain(versionsPath, librariesPath, versionId, vanillaVersionId, missingArtifacts);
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
                catch (Exception ex)
                {
                    Log.Catch(ex, "EnsurePlatformLibrariesAsync:DownloadFile");
                }
            }

            if (!downloaded && File.Exists(targetPath) && new FileInfo(targetPath).Length == 0)
            {
                TryDeleteFile(targetPath);
            }
        }
    }

    private static void CollectLibrariesFromVersionChain(
        string versionsPath,
        string librariesPath,
        string versionId,
        string vanillaVersionId,
        Dictionary<string, List<string>> missingArtifacts)
    {
        var chain = LoadVersionJsonChain(versionsPath, versionId, vanillaVersionId);
        if (chain.Count == 0) return;

        string osName = GetMojangOsName();
        string nativeKey = $"natives-{osName}";

        foreach (string content in chain)
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                if (!doc.RootElement.TryGetProperty("libraries", out var libsProp) ||
                    libsProp.ValueKind != JsonValueKind.Array)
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
                                 classifiersFallback.TryGetProperty($"natives-{osName}", out var directNativeArtifact))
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
                                    "https://libraries.minecraft.net/" + relPath,
                                    "https://maven.fabricmc.net/" + relPath,
                                    "https://maven.quiltmc.org/repository/release/" + relPath,
                                    "https://repo1.maven.org/maven2/" + relPath,
                                    "https://bmclapi2.bangbang93.com/maven/" + relPath);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "CollectLibrariesFromVersionChain");
            }
        }
    }

    private static void CollectMissingLwjglNativesFallback(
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
                    "https://repo1.maven.org/maven2/" + relUrlPath,
                    "https://bmclapi2.bangbang93.com/maven/" + relUrlPath);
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

        string cleanRel = relPath.TrimStart('/');
        AddCandidateUrls(missingArtifacts, targetPath,
            url,
            "https://repo1.maven.org/maven2/" + cleanRel,
            "https://bmclapi2.bangbang93.com/maven/" + cleanRel);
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
            return true;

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
                        matches = false;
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
                allowed = string.Equals(action, "allow", StringComparison.OrdinalIgnoreCase);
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
        bool extractedAny = false;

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
                    var outFi = new FileInfo(outPath);
                    if (outFi.Exists && outFi.Length == entry.Length) continue;

                    entry.ExtractToFile(outPath, overwrite: true);
                    ModManagerService.EnsureUnixExecutable(outPath);
                    extractedAny = true;
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "ExtractNativesFromJars");
            }
        }

        if (extractedAny)
            ModManagerService.RemoveMacQuarantine(nativesDestDir);
    }

    private static List<string> SplitCommandLineArgs(string argsText)
    {
        var list = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;

        foreach (char c in argsText)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    list.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0) list.Add(current.ToString());
        return list;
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

    private static string ResolveAssetIndex(string versionsPath, string assetsPath, string versionId, string vanillaVersionId)
    {
        foreach (string content in LoadVersionJsonChain(versionsPath, versionId, vanillaVersionId))
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.TryGetProperty("assetIndex", out var ai) &&
                    ai.TryGetProperty("id", out var idProp))
                {
                    string? id = idProp.GetString();
                    if (!string.IsNullOrWhiteSpace(id)) return id;
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "ResolveAssetIndex:ParseJson");
            }
        }

        try
        {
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
        catch (Exception ex)
        {
            Log.Catch(ex, "ResolveAssetIndex:Fallback");
        }

        return vanillaVersionId;
    }

    private static void CleanUpOldFabricCache(string gameDir)
    {
        try
        {
            string fabricCache = Path.Combine(gameDir, ".fabric");
            if (Directory.Exists(fabricCache))
            {
                Directory.Delete(fabricCache, true);
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "CleanUpOldFabricCache");
        }
    }

    private static List<string> ResolveLibrariesLegacyScan(string librariesPath, string cleanVersion)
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
                path.Contains("neoforged") ||
                path.Contains("cpw/mods") ||
                path.Contains("org/spongepowered/mixin") ||
                path.Contains("org/quiltmc") ||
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

        if (parts.Length >= 4)
        {
            string version = parts[^2];
            string artifact = parts[^3];
            string group = string.Join('.', parts[..^3]);

            string prefix = $"{artifact}-{version}";
            string classifier = fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? fileName[prefix.Length..]
                : (fileName.Contains("-natives-", StringComparison.OrdinalIgnoreCase) ? "-natives" : string.Empty);

            if (classifier.StartsWith("-natives-", StringComparison.OrdinalIgnoreCase))
            {
                classifier = "-natives";
            }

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

    private string? FindClientJar(string versionsPath, string librariesPath, string vanillaVersionId, string versionId)
    {
        string exactVanillaJar = Path.Combine(versionsPath, vanillaVersionId, $"{vanillaVersionId}.jar");
        if (File.Exists(exactVanillaJar)) return exactVanillaJar;

        string exactVersionJar = Path.Combine(versionsPath, versionId, $"{versionId}.jar");
        if (File.Exists(exactVersionJar)) return exactVersionJar;

        string exactVanillaDir = Path.Combine(versionsPath, vanillaVersionId);
        if (Directory.Exists(exactVanillaDir))
        {
            string[] exactJars = Directory.GetFiles(exactVanillaDir, "*.jar");
            if (exactJars.Length > 0) return exactJars[0];
        }

        string exactVersionDir = Path.Combine(versionsPath, versionId);
        if (Directory.Exists(exactVersionDir))
        {
            foreach (string jar in Directory.GetFiles(exactVersionDir, "*.jar"))
            {
                string name = Path.GetFileName(jar).ToLowerInvariant();
                if (!name.Contains("fabric-loader") && !name.Contains("quilt-loader"))
                    return jar;
            }
        }

        string mojangLibDir = Path.Combine(librariesPath, "com", "mojang", "minecraft", vanillaVersionId);
        if (Directory.Exists(mojangLibDir))
        {
            string[] jars = Directory.GetFiles(mojangLibDir, "*.jar");
            if (jars.Length > 0) return jars[0];
        }

        return null;
    }

    private string FindJavaPath(int requiredJavaMajor)
    {
        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "javaw.exe" : "java";

        foreach (string baseDir in new[] { Path.Combine(_sharedPath, "runtime"), Path.Combine(_sharedPath, "java") })
        {
            if (!Directory.Exists(baseDir)) continue;

            var candidates = Directory.EnumerateFiles(baseDir, exeName, SearchOption.AllDirectories)
                .Select(p => (Path: p, Major: GetJavaMajorFromReleaseFile(p)))
                .OrderByDescending(x => x.Major == requiredJavaMajor)
                .ThenBy(x => x.Major >= requiredJavaMajor ? x.Major - requiredJavaMajor : 1000 - x.Major)
                .ToList();

            if (candidates.Count > 0)
            {
                string chosen = candidates[0].Path;
                string? jreHome = Directory.GetParent(Path.GetDirectoryName(chosen) ?? string.Empty)?.FullName;
                _modManager.EnsureRuntimeUnixPermissions(jreHome ?? baseDir);
                return chosen;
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
                    if (File.Exists(exe) && GetJavaMajorFromReleaseFile(exe) >= requiredJavaMajor)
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
                    if (File.Exists(exe) && GetJavaMajorFromReleaseFile(exe) >= requiredJavaMajor)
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
                    if (File.Exists(exe) && GetJavaMajorFromReleaseFile(exe) >= requiredJavaMajor)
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
                        var m = Regex.Match(line, @"""(?:1\.)?(\d+)");
                        if (m.Success && int.TryParse(m.Groups[1].Value, out int major))
                            return major;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "GetJavaMajorFromReleaseFile");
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
        catch (Exception ex)
        {
            Log.Catch(ex, "CalculateSafeRamMb");
            return 3072;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { Log.Catch(ex, "TryDeleteFile"); }
    }
}