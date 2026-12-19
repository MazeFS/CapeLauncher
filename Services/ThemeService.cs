#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using CapeLandLauncher.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace CapeLandLauncher.Services;

public sealed class ThemeService : IThemeService
{
    public const string DarkThemeId = "dark";
    public const string LightThemeId = "light";
    public const string CustomThemeId = "custom";

    private const string PersistFileName = "launcher_theme.json";

    private readonly string _persistPath;
    private string _currentThemeId = DarkThemeId;

    public event EventHandler<ThemeChangedEventArgs>? ThemeChanged;

    public ThemeService(IGamePathService gamePathService)
    {
        _persistPath = Path.Combine(gamePathService.GetGameFolderPath(), PersistFileName);
    }

    public string CurrentThemeId => _currentThemeId;

    public IReadOnlyList<ThemeInfo> AvailableThemes { get; } = new ThemeInfo[]
    {
        new(DarkThemeId, "Тёмная"),
        new(LightThemeId, "Светлая"),
    };

    public void Initialize()
    {
        ApplyTheme(ReadPersistedThemeId(), persist: false, raiseEvent: false);
    }

    public bool SetTheme(string themeId)
    {
        if (!IsKnownThemeId(themeId) || string.Equals(themeId, _currentThemeId, StringComparison.Ordinal))
            return false;

        ApplyTheme(themeId, persist: true, raiseEvent: true);
        return true;
    }

    private void ApplyTheme(string themeId, bool persist, bool raiseEvent)
    {
        string oldThemeId = _currentThemeId;
        _currentThemeId = themeId;

        if (persist)
            PersistThemeId(themeId);

        ThemeVariant variant = ResolveVariant(themeId);
        RunOnUi(() =>
        {
            if (Application.Current is { } app)
            {
                app.RequestedThemeVariant = variant;

                // Just switching RequestedThemeVariant is enough when ThemeDictionaries are set up in XAML
                // The ResourceDictionary with ThemeDictionaries handles the rest automatically
            }

            if (raiseEvent)
                ThemeChanged?.Invoke(this, new ThemeChangedEventArgs(oldThemeId, themeId));
        });
    }

    private static ThemeVariant ResolveVariant(string themeId) => themeId switch
    {
        LightThemeId => ThemeVariant.Light,
        // Custom themes are not implemented yet; fall back to the dark base variant.
        _ => ThemeVariant.Dark
    };

    private static void RunOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    private static bool IsKnownThemeId(string themeId) =>
        string.Equals(themeId, DarkThemeId, StringComparison.Ordinal) ||
        string.Equals(themeId, LightThemeId, StringComparison.Ordinal) ||
        string.Equals(themeId, CustomThemeId, StringComparison.Ordinal);

    private string ReadPersistedThemeId()
    {
        try
        {
            if (!File.Exists(_persistPath)) return DarkThemeId;

            using var doc = JsonDocument.Parse(File.ReadAllText(_persistPath));
            if (doc.RootElement.TryGetProperty("Theme", out var value) && value.ValueKind == JsonValueKind.String)
            {
                string? id = value.GetString();
                if (!string.IsNullOrWhiteSpace(id) && IsKnownThemeId(id))
                    return id;
            }
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ThemeService:ReadPersistedThemeId");
        }

        return DarkThemeId;
    }

    private void PersistThemeId(string themeId)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_persistPath)!);
            string json = JsonSerializer.Serialize(new { Theme = themeId }, new JsonSerializerOptions { WriteIndented = true });
            string tmpPath = _persistPath + ".tmp";
            File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
            File.Move(tmpPath, _persistPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Catch(ex, "ThemeService:PersistThemeId");
        }
    }
}
