using System;
using System.Collections.Generic;
using CapeLandLauncher.Models;

namespace CapeLandLauncher.Services;

/// <summary>
/// Provides runtime theme switching for the launcher UI.
/// </summary>
public interface IThemeService
{
    /// <summary>Identifier of the currently active theme.</summary>
    string CurrentThemeId { get; }

    /// <summary>Themes that can be selected by the user.</summary>
    IReadOnlyList<ThemeInfo> AvailableThemes { get; }

    /// <summary>Raised on the UI thread after the active theme changes.</summary>
    event EventHandler<ThemeChangedEventArgs>? ThemeChanged;

    /// <summary>Applies the persisted theme. Must be called on the UI thread during startup, before windows are created.</summary>
    void Initialize();

    /// <summary>
    /// Switches the active theme, persists the choice and raises <see cref="ThemeChanged"/>.
    /// Returns false when the theme id is unknown or already active.
    /// </summary>
    bool SetTheme(string themeId);
}
