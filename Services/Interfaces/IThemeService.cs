using System;
using System.Collections.Generic;
using CapeLandLauncher.Models;

namespace CapeLandLauncher.Services;

public interface IThemeService
{
    string CurrentThemeId { get; }

    IReadOnlyList<ThemeInfo> AvailableThemes { get; }

    event EventHandler<ThemeChangedEventArgs>? ThemeChanged;

    void Initialize();

    bool SetTheme(string themeId);
}
