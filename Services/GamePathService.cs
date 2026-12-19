#nullable enable
using Avalonia.Platform;
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace CapeLandLauncher.Services;

public sealed class GamePathService : IGamePathService
{
    public string GetGameFolderPath()
    {
        string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, ".capeland");
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            return Path.Combine(userHome, "Library", "Application Support", ".capeland");
        }

        return Path.Combine(userHome, ".capeland");
    }

    public void EnsureLinuxDesktopIntegration()
    {
        if (!OperatingSystem.IsLinux()) return;

        try
        {
            string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");

            string iconDir = Path.Combine(dataHome, "icons", "hicolor", "256x256", "apps");
            string appsDir = Path.Combine(dataHome, "applications");
            Directory.CreateDirectory(iconDir);
            Directory.CreateDirectory(appsDir);

            string iconPath = Path.Combine(iconDir, "capeland-launcher.png");
            var logoUri = new Uri("avares://CapeLandLauncher/Assets/logo.png");
            if (AssetLoader.Exists(logoUri))
            {
                using var src = AssetLoader.Open(logoUri);
                using var dst = File.Create(iconPath);
                src.CopyTo(dst);
            }

            string? processPath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(processPath)) return;

            bool isDotnetHost = string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase);
            string execLine = isDotnetHost ? "dotnet" : $"\"{processPath}\"";
            string noDisplay = isDotnetHost ? "true" : "false";

            string desktopContent =
                "[Desktop Entry]\n" +
                "Type=Application\n" +
                "Name=CapeLand Launcher\n" +
                "Comment=CapeLand Minecraft Launcher\n" +
                $"Exec={execLine}\n" +
                "Icon=capeland-launcher\n" +
                "Terminal=false\n" +
                "Categories=Game;\n" +
                "StartupWMClass=capeland-launcher\n" +
                $"NoDisplay={noDisplay}\n";

            string desktopPath = Path.Combine(appsDir, "capeland-launcher.desktop");
            File.WriteAllText(desktopPath, desktopContent, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "EnsureLinuxDesktopIntegration");
        }
    }

    public void OpenFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            ProcessStartInfo startInfo;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                startInfo = new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    ArgumentList = { path },
                    UseShellExecute = false
                };
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                startInfo = new ProcessStartInfo
                {
                    FileName = "open",
                    ArgumentList = { path },
                    UseShellExecute = false
                };
            }
            else
            {
                startInfo = new ProcessStartInfo
                {
                    FileName = "xdg-open",
                    ArgumentList = { path },
                    UseShellExecute = false
                };
            }

            using var process = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "OpenFolder");
        }
    }
}