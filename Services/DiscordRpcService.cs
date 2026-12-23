#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CapeLandLauncher.Services;

public sealed class DiscordRpcService : IDiscordRpcService
{
    private const int OpHandshake = 0;
    private const int OpFrame = 1;
    private const int OpClose = 2;
    private const int OpPing = 3;
    private const int OpPong = 4;

    private readonly object _stateLock = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _cts = new();

    private Stream? _stream;
    private Socket? _unixSocket;
    private Task? _workerTask;
    private bool _started;
    private bool _disposed;

    private string _clientId;
    private RpcActivity? _pendingActivity;
    private bool _hasActivityUpdate;

    private sealed record RpcActivity(string Details, string State, long StartTimestamp);

    public string ClientId
    {
        get
        {
            lock (_stateLock) return _clientId;
        }
        set
        {
            string normalized = (value ?? string.Empty).Trim();
            bool changed;
            lock (_stateLock)
            {
                changed = !string.Equals(_clientId, normalized, StringComparison.Ordinal);
                _clientId = normalized;
            }
            if (changed)
                PulseSignal();
        }
    }

    public DiscordRpcService()
    {
        _clientId = (Environment.GetEnvironmentVariable("CAPELAND_DISCORD_APP_ID") ?? string.Empty).Trim();
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (_disposed || _started) return;
            _started = true;
            _workerTask = Task.Run(() => WorkerLoopAsync(_cts.Token));
        }
    }

    public void SetMenu(string subtitle)
    {
        UpdateActivity("В меню лаунчера", subtitle);
    }

    public void SetPlaying(string instanceName, string subtitle, bool isOfficialServer)
    {
        string details = isOfficialServer
            ? "Играет на CapeLand"
            : $"Сборка: {instanceName}";
        UpdateActivity(details, subtitle);
    }

    public void Clear()
    {
        lock (_stateLock)
        {
            _pendingActivity = null;
            _hasActivityUpdate = true;
        }
        PulseSignal();
    }

    private void UpdateActivity(string details, string state)
    {
        string safeDetails = NormalizeText(details, "CapeLand Launcher");
        string safeState = NormalizeText(state, "Minecraft");
        long startTs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        lock (_stateLock)
        {
            if (_pendingActivity != null &&
                string.Equals(_pendingActivity.Details, safeDetails, StringComparison.Ordinal) &&
                string.Equals(_pendingActivity.State, safeState, StringComparison.Ordinal))
            {
                return;
            }

            _pendingActivity = new RpcActivity(safeDetails, safeState, startTs);
            _hasActivityUpdate = true;
        }
        PulseSignal();
    }

    private void PulseSignal()
    {
        try
        {
            if (_signal.CurrentCount == 0)
                _signal.Release();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (SemaphoreFullException)
        {
        }
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            string appId = ClientId;
            if (string.IsNullOrWhiteSpace(appId))
            {
                await WaitSignalOrDelayAsync(TimeSpan.FromSeconds(5), ct);
                continue;
            }

            try
            {
                bool connected = await TryConnectAndHandshakeAsync(appId, ct);
                if (!connected)
                {
                    await WaitSignalOrDelayAsync(TimeSpan.FromSeconds(15), ct);
                    continue;
                }

                await SendCurrentActivityAsync(ct);

                using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Task readTask = ReceiveLoopAsync(sessionCts.Token);
                Task sendLoopTask = SendLoopAsync(sessionCts.Token);

                await Task.WhenAny(readTask, sendLoopTask);
                sessionCts.Cancel();
                await Task.WhenAll(IgnoreErrorsAsync(readTask), IgnoreErrorsAsync(sendLoopTask));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Catch(ex, "DiscordRpcService:WorkerLoop");
            }
            finally
            {
                DisconnectConnection();
            }

            await WaitSignalOrDelayAsync(TimeSpan.FromSeconds(15), ct);
        }
    }

    private async Task<bool> TryConnectAndHandshakeAsync(string appId, CancellationToken ct)
    {
        Stream? stream = OperatingSystem.IsWindows()
            ? await TryConnectWindowsPipeAsync(ct)
            : await TryConnectUnixSocketAsync(ct);

        if (stream == null) return false;

        _stream = stream;

        string handshakeJson = JsonSerializer.Serialize(new { v = 1, client_id = appId });
        await WriteFrameAsync(OpHandshake, handshakeJson, ct);

        using var readyCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readyCts.CancelAfter(TimeSpan.FromSeconds(4));
        var (op, _) = await ReadFrameAsync(stream, readyCts.Token);
        if (op != OpFrame)
        {
            DisconnectConnection();
            return false;
        }

        return true;
    }

    private async Task<Stream?> TryConnectWindowsPipeAsync(CancellationToken ct)
    {
        for (int i = 0; i < 10; i++)
        {
            ct.ThrowIfCancellationRequested();
            NamedPipeClientStream? pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(250, ct);
                return pipe;
            }
            catch
            {
                pipe?.Dispose();
            }
        }
        return null;
    }

    private async Task<Stream?> TryConnectUnixSocketAsync(CancellationToken ct)
    {
        foreach (string path in EnumerateUnixSocketCandidates())
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(path)) continue;

            Socket? socket = null;
            try
            {
                socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(250);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), connectCts.Token);
                _unixSocket = socket;
                return new NetworkStream(socket, ownsSocket: false);
            }
            catch
            {
                socket?.Dispose();
                _unixSocket = null;
            }
        }
        return null;
    }

    private static IEnumerable<string> EnumerateUnixSocketCandidates()
    {
        string[] baseDirs =
        {
            Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? string.Empty,
            Environment.GetEnvironmentVariable("TMPDIR") ?? string.Empty,
            Environment.GetEnvironmentVariable("TMP") ?? string.Empty,
            Environment.GetEnvironmentVariable("TEMP") ?? string.Empty,
            "/tmp"
        };

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string rawDir in baseDirs)
        {
            if (string.IsNullOrWhiteSpace(rawDir)) continue;
            string dir = rawDir.TrimEnd('/');
            if (!seen.Add(dir)) continue;

            for (int i = 0; i < 10; i++)
            {
                yield return $"{dir}/discord-ipc-{i}";
                yield return $"{dir}/app/com.discordapp.Discord/discord-ipc-{i}";
                yield return $"{dir}/snap.discord/discord-ipc-{i}";
            }
        }
    }

    private async Task SendLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _signal.WaitAsync(ct);

            bool shouldSend;
            lock (_stateLock)
            {
                shouldSend = _hasActivityUpdate;
                _hasActivityUpdate = false;
            }

            if (shouldSend)
                await SendCurrentActivityAsync(ct);
        }
    }

    private async Task SendCurrentActivityAsync(CancellationToken ct)
    {
        RpcActivity? activity;
        lock (_stateLock)
        {
            activity = _pendingActivity;
            _hasActivityUpdate = false;
        }

        object? activityPayload = activity == null
            ? null
            : new
            {
                details = activity.Details,
                state = activity.State,
                timestamps = new { start = activity.StartTimestamp },
                assets = new
                {
                    large_image = "logo",
                    large_text = "CapeLand Launcher"
                }
            };

        string json = JsonSerializer.Serialize(new
        {
            cmd = "SET_ACTIVITY",
            args = new
            {
                pid = Environment.ProcessId,
                activity = activityPayload
            },
            nonce = Guid.NewGuid().ToString("N")
        });

        await WriteFrameAsync(OpFrame, json, ct);
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        Stream? stream = _stream;
        if (stream == null) return;

        while (!ct.IsCancellationRequested)
        {
            var (op, payload) = await ReadFrameAsync(stream, ct);
            if (op == OpClose) break;
            if (op == OpPing)
                await WriteFrameAsync(OpPong, payload, ct);
        }
    }

    private async Task WriteFrameAsync(int opCode, string jsonPayload, CancellationToken ct)
    {
        Stream? stream = _stream;
        if (stream == null) return;

        byte[] payloadBytes = Encoding.UTF8.GetBytes(jsonPayload);
        byte[] header = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), opCode);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4, 4), payloadBytes.Length);

        await _writeLock.WaitAsync(ct);
        try
        {
            stream = _stream;
            if (stream == null) return;
            await stream.WriteAsync(header, ct);
            if (payloadBytes.Length > 0)
                await stream.WriteAsync(payloadBytes, ct);
            await stream.FlushAsync(ct);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static async Task<(int OpCode, string Payload)> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[8];
        await stream.ReadExactlyAsync(header, ct);

        int opCode = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
        if (length < 0 || length > 1024 * 1024)
            throw new IOException("Invalid Discord IPC payload length.");

        if (length == 0)
            return (opCode, string.Empty);

        byte[] buffer = new byte[length];
        await stream.ReadExactlyAsync(buffer, ct);
        return (opCode, Encoding.UTF8.GetString(buffer));
    }

    private async Task WaitSignalOrDelayAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await _signal.WaitAsync(delay, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }
    }

    private void DisconnectConnection()
    {
        try { _stream?.Dispose(); } catch { }
        _stream = null;

        try { _unixSocket?.Dispose(); } catch { }
        _unixSocket = null;
    }

    private static async Task IgnoreErrorsAsync(Task task)
    {
        try { await task; }
        catch { }
    }

    private static string NormalizeText(string text, string fallback)
    {
        string clean = (text ?? string.Empty).Trim();
        if (clean.Length < 2) clean = fallback;
        if (clean.Length > 128) clean = clean[..128];
        return clean;
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _cts.Cancel();

        try
        {
            Stream? stream = _stream;
            if (stream != null)
            {
                byte[] closeHeader = new byte[8];
                BinaryPrimitives.WriteInt32LittleEndian(closeHeader.AsSpan(0, 4), OpClose);
                BinaryPrimitives.WriteInt32LittleEndian(closeHeader.AsSpan(4, 4), 0);
                stream.Write(closeHeader);
                stream.Flush();
            }
        }
        catch
        {
        }

        DisconnectConnection();
        _cts.Dispose();
        _writeLock.Dispose();
        _signal.Dispose();
    }
}