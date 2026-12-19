using System;
using System.Diagnostics;
using System.IO;

namespace CapeLandLauncher.Services;

public static class Log
{
    private static readonly object _lock = new();
    private static string? _logPath;
    private static readonly TraceSource _trace = new("CapeLandLauncher") { Switch = { Level = SourceLevels.All } };

    static Log()
    {
        _trace.Listeners.Add(new DefaultTraceListener());
#if DEBUG
        _trace.Listeners.Add(new ConsoleTraceListener());
#endif
    }

    public static void Init(string? customLogPath = null)
    {
        _logPath = customLogPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CapeLand", "logs", $"launcher_{DateTime.Now:yyyyMMdd}.log");
        Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
    }

    public static void Info(string message, Exception? ex = null) => Write(TraceEventType.Information, message, ex);
    public static void Warn(string message, Exception? ex = null) => Write(TraceEventType.Warning, message, ex);
    public static void Error(string message, Exception? ex = null) => Write(TraceEventType.Error, message, ex);
    public static void Debug(string message, Exception? ex = null) => Write(TraceEventType.Verbose, message, ex);

    private static void Write(TraceEventType type, string message, Exception? ex)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] [{type}] {message}";
        if (ex != null) line += $"\n{ex}";

        _trace.TraceEvent(type, 0, line);
        _trace.Flush();

        if (!string.IsNullOrEmpty(_logPath))
        {
            lock (_lock)
            {
                try { File.AppendAllText(_logPath, line + Environment.NewLine); }
                catch (Exception logEx) { System.Diagnostics.Debug.WriteLine($"Log write failed: {logEx.Message}"); }
            }
        }
    }

    public static void Catch(Exception ex, string context) => Error($"[{context}] {ex.Message}", ex);
}