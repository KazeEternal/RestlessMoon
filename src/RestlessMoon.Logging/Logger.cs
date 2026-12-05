// RestlessMoon - Copyright (C) 2026 Kyle A. Peplow (KazeEternal/Cruxics)
// SPDX-License-Identifier: AGPL-3.0-or-later
// See LICENSE and NOTICE.md (additional terms under AGPL-3.0 section 7).

using System;
using System.IO;
using System.Threading;

namespace RestlessMoon.Logging;

/// <summary>
/// Lightweight, thread-safe logger with file output, scopes, and progress tracking.
/// Based on the Logger from Scriptor (also by Kyle A. Peplow), with enhancements for server scenarios.
/// </summary>
public static class Logger
{
    /// <summary>
    /// Represents a single log entry with timestamp, level, message, and optional metadata.
    /// </summary>
    public sealed record LogEntry(
        DateTimeOffset Timestamp,
        LogLevel Level,
        string Message,
        string? ScopeKey,
        bool IsProgress,
        string? ProgressKey,
        double? ProgressValue);

    /// <summary>
    /// Log severity levels.
    /// </summary>
    public enum LogLevel
    {
        Debug,
        Info,
        Warning,
        Error,
        Critical
    }

    private static readonly AsyncLocal<string?> _scopeKey = new();
    private static readonly object _fileGate = new();
    private static StreamWriter? _fileWriter;
    private static string? _sessionLogPath;
    private static bool _sessionInitialized;
    private static LogLevel _minimumLogLevel = LogLevel.Info;

    /// <summary>
    /// Event fired when a log entry is written. Subscribe for custom log handling.
    /// </summary>
    public static event Action<LogEntry>? EntryWritten;

    static Logger()
    {
        InitializeSessionIfNeeded(null);

        // Capture unhandled exceptions
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            WriteCrashLine("UnhandledException", ex?.ToString() ?? e.ExceptionObject?.ToString() ?? "<unknown>");
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLine("UnobservedTaskException", e.Exception.ToString());
        };
    }

    /// <summary>
    /// Gets the path to the current session log file.
    /// </summary>
    public static string? SessionLogPath
    {
        get
        {
            lock (_fileGate)
            {
                return _sessionLogPath;
            }
        }
    }

    /// <summary>
    /// Gets or sets the minimum log level. Messages below this level are discarded.
    /// </summary>
    public static LogLevel MinimumLogLevel
    {
        get => _minimumLogLevel;
        set => _minimumLogLevel = value;
    }

    /// <summary>
    /// Configures file logging to write to the specified directory.
    /// </summary>
    /// <param name="rootDirectory">Root directory for log files. Logs will be in {rootDirectory}/logs/</param>
    public static void ConfigureFileLogging(string rootDirectory)
    {
        InitializeSessionIfNeeded(rootDirectory);
    }

    private static void InitializeSessionIfNeeded(string? rootDirectory)
    {
        lock (_fileGate)
        {
            if (_sessionInitialized)
            {
                return;
            }

            var baseDir = string.IsNullOrWhiteSpace(rootDirectory)
                ? Path.Combine(AppContext.BaseDirectory, "logs")
                : Path.Combine(rootDirectory, "logs");

            try
            {
                Directory.CreateDirectory(baseDir);
                var fileName = $"restlessmoon-{DateTime.Now:yyyyMMdd-HHmmss}.log";
                _sessionLogPath = Path.Combine(baseDir, fileName);
                var stream = new FileStream(_sessionLogPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                _fileWriter = new StreamWriter(stream) { AutoFlush = true };
                _fileWriter.WriteLine($"[{DateTimeOffset.Now:O}] [INFO] RestlessMoon logging session started.");
                _fileWriter.WriteLine($"[{DateTimeOffset.Now:O}] [INFO] Log file: {_sessionLogPath}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Failed to initialize file logging: {ex.Message}");
                _fileWriter = null;
            }

            _sessionInitialized = true;
        }
    }

    private static void WriteFileLine(LogEntry entry)
    {
        lock (_fileGate)
        {
            if (_fileWriter == null)
            {
                return;
            }

            var progressPart = entry.IsProgress
                ? $" progressKey={entry.ProgressKey} progress={entry.ProgressValue:0.##}%"
                : string.Empty;

            var scopePart = !string.IsNullOrEmpty(entry.ScopeKey) ? $" scope={entry.ScopeKey}" : "";

            _fileWriter.WriteLine($"[{entry.Timestamp:O}] [{entry.Level}]{scopePart}{progressPart} {entry.Message}");
        }
    }

    private static void WriteCrashLine(string source, string message)
    {
        lock (_fileGate)
        {
            _fileWriter?.WriteLine($"[{DateTimeOffset.Now:O}] [CRASH] [{source}] {message}");
            _fileWriter?.Flush();
        }

        // Also write to console for visibility
        Console.Error.WriteLine($"[CRASH] [{source}] {message}");
    }

    /// <summary>
    /// Begins a logging scope. All log messages within this scope will be tagged with the scope key.
    /// Useful for tracking requests, sessions, or operations.
    /// </summary>
    /// <param name="scopeKey">Identifier for this scope (e.g., request ID, session ID)</param>
    /// <returns>Disposable token - dispose to end the scope</returns>
    public static IDisposable BeginScope(string scopeKey)
    {
        var previous = _scopeKey.Value;
        _scopeKey.Value = scopeKey;
        return new ScopeToken(() => _scopeKey.Value = previous);
    }

    /// <summary>
    /// Writes a log message with the specified level.
    /// </summary>
    public static void Write(LogLevel level, string format, params object[] args)
    {
        if (level < _minimumLogLevel)
        {
            return;
        }

        var message = args != null && args.Length > 0 ? string.Format(format, args) : format;

        var entry = new LogEntry(
            DateTimeOffset.Now,
            level,
            message,
            _scopeKey.Value,
            false,
            null,
            null);

        EntryWritten?.Invoke(entry);
        WriteFileLine(entry);
    }

    /// <summary>
    /// Writes a progress update for long-running operations.
    /// </summary>
    /// <param name="progressKey">Unique key for this progress tracker</param>
    /// <param name="progressValue">Progress percentage (0-100)</param>
    /// <param name="message">Optional message describing current progress</param>
    public static void WriteProgress(string progressKey, double progressValue, string message = "")
    {
        var normalized = Math.Max(0, Math.Min(100, progressValue));
        var output = string.IsNullOrWhiteSpace(message) ? $"Progress {normalized:0.##}%" : message;

        var entry = new LogEntry(
            DateTimeOffset.Now,
            LogLevel.Info,
            output,
            _scopeKey.Value,
            true,
            progressKey,
            normalized);

        EntryWritten?.Invoke(entry);
        WriteFileLine(entry);
    }

    // Convenience methods
    public static void Debug(string format, params object[] args) => Write(LogLevel.Debug, format, args);
    public static void Info(string format, params object[] args) => Write(LogLevel.Info, format, args);
    public static void Warning(string format, params object[] args) => Write(LogLevel.Warning, format, args);
    public static void Error(string format, params object[] args) => Write(LogLevel.Error, format, args);
    public static void Critical(string format, params object[] args) => Write(LogLevel.Critical, format, args);

    private sealed class ScopeToken : IDisposable
    {
        private readonly Action _dispose;
        private bool _isDisposed;

        public ScopeToken(Action dispose)
        {
            _dispose = dispose;
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _dispose();
            _isDisposed = true;
        }
    }
}
