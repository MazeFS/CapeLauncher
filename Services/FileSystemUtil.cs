using System;
using System.IO;
using System.Threading;

namespace CapeLandLauncher.Services;

public static class FileSystemUtil
{
    private const int MaxFiles = 10000;

    public static bool DeleteDirectoryWithRetry(string targetDir, string context = "FileSystemUtil", int attempts = 3, int delayMs = 150)
    {
        if (!Directory.Exists(targetDir)) return false;

        int fileCount = 0;
        foreach (string file in Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories))
        {
            if (fileCount++ >= MaxFiles) break;
            try { File.SetAttributes(file, FileAttributes.Normal); }
            catch (Exception ex) { Log.Catch(ex, $"{context}:SetAttributes"); }
        }

        for (int i = 0; i < attempts; i++)
        {
            try
            {
                Directory.Delete(targetDir, true);
                return true;
            }
            catch (IOException)
            {
                Thread.Sleep(delayMs);
            }
        }

        return false;
    }
}