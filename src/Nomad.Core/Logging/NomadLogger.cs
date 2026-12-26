using System.Globalization;
using System.Text;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Security;

namespace Nomad.Core.Logging;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3
}

public interface INomadLog : IDisposable
{
    void Debug(string source, string message, IReadOnlyDictionary<string, string>? context = null);
    void Info(string source, string message, IReadOnlyDictionary<string, string>? context = null);
    void Warn(string source, string message, IReadOnlyDictionary<string, string>? context = null);
    void Error(string source, string message, IReadOnlyDictionary<string, string>? context = null, Exception? exception = null);
    void LogError(NomadError error, Exception? exception = null);
    void Flush();
}

/// <summary>
/// Runtime-журнал NOMAD: data/logs/nomad-YYYYMMDD.log з ротацією за добою та розміром,
/// маскуванням секретів і придушенням однакових повторів у часовому вікні.
/// </summary>
public sealed class NomadLogger : INomadLog
{
    private readonly string _logsDir;
    private readonly LogLevel _minLevel;
    private readonly int _retentionDays;
    private readonly long _maxBytes;
    private readonly TimeSpan _dedupeWindow;
    private readonly SecretRedactor _redactor;
    private readonly object _sync = new();
    private readonly Dictionary<string, (DateTimeOffset FirstSeen, int Suppressed)> _dedupe = new(StringComparer.Ordinal);

    private string _currentDate = "";
    private int _currentPart;
    private long _currentSize;
    private string _currentPath = "";
    private DateTime _lastCleanupDate = DateTime.MinValue;
    private bool _disposed;
    // Відкритий потік журналу (відкривається один раз і перевідкривається лише під час ротації).
    private FileStream? _stream;
    private string _streamPath = "";

    public string LogsDir => _logsDir;
    public string CurrentLogPath { get { lock (_sync) return _currentPath; } }

    public NomadLogger(NomadPaths paths, LoggingConfig config, SecretRedactor? redactor = null)
    {
        _logsDir = paths.LogsDir;
        _minLevel = ParseLevel(config.Level);
        _retentionDays = config.RetentionDays;
        _maxBytes = Math.Max(1, config.MaxFileSizeMb) * 1024L * 1024L;
        _dedupeWindow = TimeSpan.FromSeconds(Math.Max(0, config.DedupeSeconds));
        _redactor = redactor ?? new SecretRedactor();
        Directory.CreateDirectory(_logsDir);
        CleanupOldLogs();
        RollIfNeeded(DateTimeOffset.Now);
    }

    public static LogLevel ParseLevel(string? level) => (level ?? "info").Trim().ToLowerInvariant() switch
    {
        "debug" => LogLevel.Debug,
        "warn" => LogLevel.Warn,
        "error" => LogLevel.Error,
        _ => LogLevel.Info
    };

    public void Debug(string source, string message, IReadOnlyDictionary<string, string>? context = null) =>
        Write(LogLevel.Debug, source, message, context, null);

    public void Info(string source, string message, IReadOnlyDictionary<string, string>? context = null) =>
        Write(LogLevel.Info, source, message, context, null);

    public void Warn(string source, string message, IReadOnlyDictionary<string, string>? context = null) =>
        Write(LogLevel.Warn, source, message, context, null);

    public void Error(string source, string message, IReadOnlyDictionary<string, string>? context = null, Exception? exception = null) =>
        Write(LogLevel.Error, source, message, context, exception);

    public void LogError(NomadError error, Exception? exception = null)
    {
        var context = new Dictionary<string, string>(error.Context)
        {
            ["code"] = error.Code,
            ["category"] = error.Category.ToString(),
            ["severity"] = error.Severity.ToString(),
            ["recoverable"] = error.Recoverable ? "true" : "false"
        };
        Write(LogLevel.Error, error.Category.ToString().ToLowerInvariant(), error.Message, context, exception);
    }

    private void Write(LogLevel level, string source, string message, IReadOnlyDictionary<string, string>? context, Exception? exception)
    {
        if (level < _minLevel || _disposed) return;

        var now = DateTimeOffset.Now;
        var cleanSource = string.IsNullOrWhiteSpace(source) ? "nomad" : source.Trim();
        var cleanMessage = _redactor.Redact(message ?? "");
        var contextText = FormatContext(context);
        var exceptionText = exception is null ? "" : " | exception=" + _redactor.Redact(exception.GetType().Name + ": " + exception.Message);
        var line = $"{now:yyyy-MM-ddTHH:mm:ss.fffzzz} [{LevelLabel(level)}] [{cleanSource}] {cleanMessage}{contextText}{exceptionText}";

        lock (_sync)
        {
            if (_disposed) return;
            var dedupeKey = $"{level}|{cleanSource}|{cleanMessage}";
            if (_dedupeWindow > TimeSpan.Zero)
            {
                if (_dedupe.TryGetValue(dedupeKey, out var state) && now - state.FirstSeen < _dedupeWindow)
                {
                    _dedupe[dedupeKey] = (state.FirstSeen, state.Suppressed + 1);
                    return;
                }
                if (state.Suppressed > 0)
                    line += $" (повторено {state.Suppressed} разів)";
                _dedupe[dedupeKey] = (now, 0);
            }

            try
            {
                RollIfNeeded(now);
                var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
                var stream = EnsureStream();
                if (stream is not null)
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                }
                _currentSize += bytes.Length;
            }
            catch
            {
                // Журналювання не повинно валити основний сценарій.
                CloseStream();
            }
        }
    }

    /// <summary>Повертає відкритий потік поточного файлу журналу; перевідкриває його після ротації або збою.</summary>
    private FileStream? EnsureStream()
    {
        if (_stream is not null && _streamPath == _currentPath) return _stream;
        CloseStream();
        _stream = new FileStream(_currentPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 4096, FileOptions.None);
        _streamPath = _currentPath;
        return _stream;
    }

    private void CloseStream()
    {
        try { _stream?.Dispose(); } catch { /* закриття журналу не повинно валити застосунок */ }
        _stream = null;
        _streamPath = "";
    }

    private static string FormatContext(IReadOnlyDictionary<string, string>? context)
    {
        if (context is null || context.Count == 0) return "";
        return " | " + string.Join(" ", context.Select(kv => $"{kv.Key}={kv.Value.Replace(' ', '_')}"));
    }

    private static string LevelLabel(LogLevel level) => level switch
    {
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO ",
        LogLevel.Warn => "WARN ",
        _ => "ERROR"
    };

    private void RollIfNeeded(DateTimeOffset now)
    {
        var date = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        if (_currentDate != date)
        {
            _currentDate = date;
            _currentPart = 0;
            _currentPath = Path.Combine(_logsDir, $"nomad-{date}.log");
            _currentSize = File.Exists(_currentPath) ? new FileInfo(_currentPath).Length : 0;
            if (now.Date != _lastCleanupDate) CleanupOldLogs();
        }

        while (_currentSize >= _maxBytes)
        {
            _currentPart++;
            _currentPath = Path.Combine(_logsDir, $"nomad-{date}.{_currentPart}.log");
            _currentSize = File.Exists(_currentPath) ? new FileInfo(_currentPath).Length : 0;
        }
    }

    private void CleanupOldLogs()
    {
        try
        {
            _lastCleanupDate = DateTime.Today;
            var cutoff = DateTime.UtcNow.AddDays(-_retentionDays);
            foreach (var file in Directory.EnumerateFiles(_logsDir, "nomad-*.log"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch
                {
                    // Файл може бути зайнятий іншим процесом — не критично.
                }
            }
        }
        catch
        {
            // Прибирання журналів не повинно блокувати запуск.
        }
    }

    public void Flush()
    {
        lock (_sync)
        {
            _dedupe.Clear();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            _dedupe.Clear();
            CloseStream();
        }
    }
}
