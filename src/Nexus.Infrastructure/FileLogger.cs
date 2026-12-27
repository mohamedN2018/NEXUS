using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Nexus.Infrastructure;

/// <summary>Structured JSON-lines log with a hard size bound (files × size).</summary>
public sealed class FileLoggerProvider(string directory, long maxBytes = 2 * 1024 * 1024, int maxFiles = 5) : ILoggerProvider
{
    static readonly JsonSerializerOptions Options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    readonly ConcurrentDictionary<string, ILogger> _loggers = new();
    readonly object _gate = new();
    StreamWriter? _writer;
    string Current => Path.Combine(directory, "nexus.log");

    public ILogger CreateLogger(string category) => _loggers.GetOrAdd(category, c => new Logger(this, c));

    void Write(string category, LogLevel level, string message, Exception? ex)
    {
        var line = JsonSerializer.Serialize(new { t = DateTimeOffset.UtcNow, l = level.ToString(), c = category, m = message, e = ex?.ToString() }, Options);
        lock (_gate)
        {
            try
            {
                if (_writer is null || _writer.BaseStream.Length > maxBytes) Roll();
                _writer!.WriteLine(line);
            }
            catch (IOException) { _writer = null; } // Logging must never take the service down.
        }
    }

    void Roll()
    {
        bool full = _writer is not null;
        _writer?.Dispose();
        if (full || (File.Exists(Current) && new FileInfo(Current).Length > maxBytes))
        {
            for (int i = maxFiles - 1; i >= 1; i--)
            {
                var from = i == 1 ? Current : Path.Combine(directory, $"nexus.{i - 1}.log");
                if (File.Exists(from)) File.Move(from, Path.Combine(directory, $"nexus.{i}.log"), overwrite: true);
            }
        }
        _writer = new StreamWriter(new FileStream(Current, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
    }

    public void Dispose() { lock (_gate) { _writer?.Dispose(); _writer = null; } }

    sealed class Logger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level != LogLevel.None; // The host decides the level.
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
        {
            if (IsEnabled(level)) owner.Write(category, level, format(state, ex), ex);
        }
    }
}
