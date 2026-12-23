#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace CapeLandLauncher.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AccountType
{
    CapeLand,
    Microsoft,
    Offline,
    ElyBy
}

public sealed record LauncherAccount
{
    public string Id { get; init; } = string.Empty;
    public AccountType Type { get; init; } = AccountType.Offline;
    public string Username { get; init; } = string.Empty;
    public string Uuid { get; init; } = string.Empty;
    public string AccessToken { get; init; } = "0";
    public string? RefreshToken { get; init; }
    public DateTimeOffset? TokenExpiresAtUtc { get; init; }
    public int CapeLandUserId { get; init; }
    public int ElyByUserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public string Rank { get; init; } = "Игрок";
    public string Bio { get; init; } = string.Empty;
    public string? SkinUrl { get; init; }
    public string? CapeUrl { get; init; }
}

public sealed class AccountStoreData
{
    public string? ActiveAccountId { get; set; }
    public List<LauncherAccount> Accounts { get; set; } = new();
}

public sealed record MicrosoftDeviceCodeInfo(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    int ExpiresInSeconds,
    int IntervalSeconds
);