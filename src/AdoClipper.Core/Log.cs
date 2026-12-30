using System.Collections.Concurrent;
using System.Text;

namespace AdoClipper.Core;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>Small rotating file logger (1 MB per file, keeps 3 old files). Never throws.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _dir;
    private static long _size;
    private static string? _currentFile;
    private const long MaxBytes = 1_000_000;
    private const int KeepFiles = 3;

    public static event Action<LogLevel, string>? Written;

    public static void Init(string logsDir)
    {
        lock (Gate)
        {
            _dir = logsDir;
            Directory.CreateDirectory(logsDir);
            _currentFile = Path.Combine(logsDir, "adoclipper.log");
            _size = File.Exists(_currentFile) ? new FileInfo(_currentFile).Length : 0;
            if (_size > MaxBytes) Rotate();
        }
    }

    public static void Debug(string msg) => Write(LogLevel.Debug, msg);
    public static void Info(string msg) => Write(LogLevel.Info, msg);
    public static void Warn(string msg) => Write(LogLevel.Warn, msg);
    public static void Error(string msg, Exception? ex = null) => Write(LogLevel.Error, ex == null ? msg : $"{msg} :: {ex.GetType().Name}: {ex.Message}");

    private static void Write(LogLevel level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}";
        try { Written?.Invoke(level, msg); } catch { /* listener must never break logging */ }
        try
        {
            lock (Gate)
            {
                if (_dir == null) return;
                if (_size > MaxBytes) Rotate();
                File.AppendAllText(_currentFile!, line + Environment.NewLine, Encoding.UTF8);
                _size += line.Length + Environment.NewLine.Length;
            }
        }
        catch
        {
            // Logging is best effort. The app must keep running if the disk is full or read-only.
        }
    }

    private static void Rotate()
    {
        try
        {
            for (int i = KeepFiles - 1; i >= 1; i--)
            {
                var older = Path.Combine(_dir!, $"adoclipper.{i}.log");
                var newer = Path.Combine(_dir!, i == 1 ? "adoclipper.log" : $"adoclipper.{i - 1}.log");
                if (File.Exists(older)) File.Delete(older);
                if (File.Exists(newer)) File.Move(newer, older, true);
            }
            _size = 0;
        }
        catch { /* best effort */ }
    }

    /// <summary>Files to include in an exported diagnostics package.</summary>
    public static IEnumerable<string> Files(string logsDir)
        => Directory.Exists(logsDir) ? Directory.GetFiles(logsDir, "*.log").OrderBy(f => f) : Enumerable.Empty<string>();
}
