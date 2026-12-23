#nullable enable
using System;

namespace CapeLandLauncher.Services;

public interface IDiscordRpcService : IDisposable
{
    string ClientId { get; set; }
    void Start();
    void SetMenu(string subtitle);
    void SetPlaying(string instanceName, string subtitle, bool isOfficialServer);
    void Clear();
}