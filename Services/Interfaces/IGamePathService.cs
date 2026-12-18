using System;

namespace CapeLandLauncher.Services;

public interface IGamePathService
{
    string GetGameFolderPath();
    void EnsureLinuxDesktopIntegration();
    void OpenFolder(string path);
}