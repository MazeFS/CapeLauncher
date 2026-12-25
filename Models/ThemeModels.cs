using System;

namespace CapeLandLauncher.Models;

public sealed record ThemeInfo(string Id, string DisplayName);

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
