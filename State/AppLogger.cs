using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenVantage.State;

public enum AppLogLevel { Debug, Info, Warning, Error }

public sealed class AppLogger
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly TimeSpan _suppressionWindow;
    private readonly Queue<string> _recent = new();
    private (AppLogLevel Level, string Component, string Message)? _lastError;
    private DateTimeOffset _lastErrorUtc;
    private int _suppressed;
    private const long MaxBytes = 1024 * 1024;
    private static readonly Regex ProfilePath = new(@"(?i)([A-Z]:\\Users\\)[^\\\s]+\\", RegexOptions.Compiled);
    private static readonly Regex UniqueId = new(@"(?i)\b(?:serial(?:\s*(?:number|no\.?))?\s*[:=]?\s*|(?:uuid|guid|device\s*id|machine\s*id)\s*[:=]\s*)[A-Z0-9-]{6,}\b", RegexOptions.Compiled);
    private static readonly Regex BareGuid = new(@"(?i)\b[0-9a-f]{8}-[0-9a-f]{4}-[1-5][0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}\b", RegexOptions.Compiled);

    public static AppLogger Default { get; } = new();
    public AppLogger(string? path = null, TimeSpan? suppressionWindow = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVantage", "app.log");
        _suppressionWindow = suppressionWindow ?? TimeSpan.FromSeconds(30);
    }

    public static string Sanitize(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return BareGuid.Replace(UniqueId.Replace(ProfilePath.Replace(text, "$1<user>\\"), "$1[redacted]"), "[redacted-id]");
    }

    public void Debug(string component, string message) => Write(AppLogLevel.Debug, component, message);
    public void Info(string component, string message) => Write(AppLogLevel.Info, component, message);
    public void Warning(string component, string message, Exception? exception = null) => Write(AppLogLevel.Warning, component, message, exception);
    public void Error(string component, string message, Exception? exception = null) => Write(AppLogLevel.Error, component, message, exception);

    public void Write(AppLogLevel level, string component, string message, Exception? exception = null)
    {
        lock (_gate)
        {
            try
            {
                DateTimeOffset now = DateTimeOffset.Now;
                string safeComponent = Sanitize(component);
                string safeMessage = Sanitize(message);
                if (level == AppLogLevel.Error)
                {
                    var key = (level, safeComponent, safeMessage);
                    if (_lastError == key && now - _lastErrorUtc < _suppressionWindow) { _suppressed++; return; }
                    FlushSuppressed(now);
                    _lastError = key;
                    _lastErrorUtc = now;
                }
                else FlushSuppressed(now);
                var line = new StringBuilder($"{now:O} [{level}] [{safeComponent}] {safeMessage}");
                if (exception is not null)
                    line.Append(" | ").Append(Sanitize(exception.GetType().Name)).Append(": ").Append(Sanitize(exception.Message)).Append(" | ").Append(Sanitize(exception.StackTrace ?? ""));
                AppendLine(line.ToString());
            }
            catch { }
        }
    }

    private void FlushSuppressed(DateTimeOffset now)
    {
        if (_suppressed == 0 || _lastError is null) return;
        AppendLine($"{now:O} [Error] [{_lastError.Value.Component}] {_lastError.Value.Message} (suppressed {_suppressed} duplicate entries)");
        _suppressed = 0;
    }

    private void AppendLine(string line)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(_path) && new FileInfo(_path).Length + Encoding.UTF8.GetByteCount(line) + 2 > MaxBytes) Rotate();
            File.AppendAllText(_path, line + Environment.NewLine, new UTF8Encoding(false));
            _recent.Enqueue(line);
            while (_recent.Count > 500) _recent.Dequeue();
        }
        catch { }
    }

    private void Rotate()
    {
        for (int i = 3; i >= 1; i--)
        {
            string source = i == 1 ? _path : $"{_path}.{i - 1}";
            string destination = $"{_path}.{i}";
            if (i == 3 && File.Exists(destination)) File.Delete(destination);
            if (File.Exists(source)) File.Move(source, destination, true);
        }
    }

    public void ExportDiagnostics(string destinationPath, string? extraSummary = null)
    {
        lock (_gate)
        {
            try
            {
                string version = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
                string os = Environment.OSVersion.VersionString;
                string[] tail = (_recent.Count > 0 ? _recent : ReadLogTail()).TakeLast(200).Select(Sanitize).ToArray();
                var report = new StringBuilder().AppendLine("OpenVantage diagnostics").AppendLine($"App version: {Sanitize(version)}").AppendLine($"OS: {Sanitize(os)}");
                if (!string.IsNullOrWhiteSpace(extraSummary)) report.AppendLine("State summary:").AppendLine(Sanitize(extraSummary));
                report.AppendLine("Recent log entries:").AppendJoin(Environment.NewLine, tail);
                string? dir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(destinationPath, report.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }
    }

    private IEnumerable<string> ReadLogTail()
    {
        try { return File.Exists(_path) ? File.ReadLines(_path).TakeLast(200).ToArray() : []; }
        catch { return []; }
    }
}
