#nullable enable
using System;

namespace CapeLandLauncher.Models;

/// <summary>
/// Metadata describing a theme available in the launcher.
/// </summary>
public sealed record ThemeInfo(string Id, string DisplayName);

/// <summary>
/// Event arguments raised after the active theme has changed.
/// </summary>
public sealed class ThemeChangedEventArgs : EventArgs
{
    public string OldThemeId { get; }
    public string NewThemeId { get; }

    public ThemeChangedEventArgs(string oldThemeId, string newThemeId)
    {
        OldThemeId = oldThemeId;
        NewThemeId = newThemeId;
    }
}
