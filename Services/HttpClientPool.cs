using System;
using System.Net;
using System.Net.Http;

namespace CapeLandLauncher.Services;

/// <summary>
/// Shared HttpClient pool to avoid socket exhaustion and enable connection reuse.
/// Use this instead of creating new HttpClient instances.
/// </summary>
public static class HttpClientPool
{
    private static readonly Lazy<HttpClient> _sharedClient = new(() =>
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 16,
            UseCookies = false
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CapeLandLauncher/2.0");
        return client;
    }, true);

    private static readonly Lazy<HttpClient> _longTimeoutClient = new(() =>
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            MaxConnectionsPerServer = 8,
            UseCookies = false
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromMilliseconds(-1)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CapeLandLauncher/2.0 (downloads)");
        return client;
    }, true);

    /// <summary>
    /// Shared client for general API calls (15s timeout)
    /// </summary>
    public static HttpClient Shared => _sharedClient.Value;

    /// <summary>
    /// Shared client for long-running downloads (no timeout)
    /// </summary>
    public static HttpClient Downloads => _longTimeoutClient.Value;
}