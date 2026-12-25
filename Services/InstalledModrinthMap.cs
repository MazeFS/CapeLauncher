using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace CapeLandLauncher.Services;

public sealed record InstalledModrinthEntry(string FileName, string? IconUrl = null);

public static class InstalledModrinthMap
{
    public const string FileName = "modrinth_installed.json";
    private static readonly object IoLock = new();

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static string GetPath(string instanceDir) => Path.Combine(instanceDir, FileName);

    public static Dictionary<string, InstalledModrinthEntry> Load(string instanceDir)
    {
        lock (IoLock)
        {
            var result = new Dictionary<string, InstalledModrinthEntry>(StringComparer.OrdinalIgnoreCase);
            string path = GetPath(instanceDir);
            if (!File.Exists(path)) return result;

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    switch (prop.Value.ValueKind)
                    {
                        case JsonValueKind.String:
                            string? legacyName = prop.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(legacyName))
                                result[prop.Name] = new InstalledModrinthEntry(legacyName);
                            break;

                        case JsonValueKind.Object:
                            if (!TryGetString(prop.Value, "fileName", out string? fileName) || string.IsNullOrWhiteSpace(fileName))
                                break;
                            TryGetString(prop.Value, "iconUrl", out string? iconUrl);
                            result[prop.Name] = new InstalledModrinthEntry(fileName, iconUrl);
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "InstalledModrinthMap:Load");
            }

            return result;
        }
    }

    public static void Save(string instanceDir, string projectId, string fileName, string? iconUrl = null)
    {
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(fileName)) return;

        lock (IoLock)
        {
            try
            {
                var map = Load(instanceDir);
                map[projectId] = new InstalledModrinthEntry(fileName, iconUrl);

                var payload = new Dictionary<string, InstalledModrinthEntry>(map.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var kv in map) payload[kv.Key] = kv.Value;

                string path = GetPath(instanceDir);
                string tmpPath = path + ".tmp";
                File.WriteAllText(tmpPath, JsonSerializer.Serialize(payload, WriteOptions), new UTF8Encoding(false));
                File.Move(tmpPath, path, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "InstalledModrinthMap:Save");
            }
        }
    }

    private static bool TryGetString(JsonElement obj, string name, out string? value)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
            {
                value = p.Value.GetString();
                return true;
            }
        }

        value = null;
        return false;
    }
}