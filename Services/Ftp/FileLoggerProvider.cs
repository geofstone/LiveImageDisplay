using System.IO;
using Microsoft.Extensions.Logging;

namespace LiveImageDisplay.Services.Ftp;

/// <summary>
/// A minimal file-based <see cref="ILoggerProvider"/> so the FubarDev FTP
/// server's command/response trace (USER, PASS, PASV, STOR, errors, …) lands
/// in a readable log. Invaluable for diagnosing camera connectivity, since the
/// server is otherwise silent.
///
/// Writes to <c>%APPDATA%\LiveImageDisplay\ftp.log</c>.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _path;
    private readonly LogLevel _min;
    private readonly object _gate = new();

    public FileLoggerProvider(string path, LogLevel min = LogLevel.Debug)
    {
        _path = path;
        _min = min;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName, this);

    public void Dispose() { }

    private void Append(string line)
    {
        try
        {
            lock (_gate)
                File.AppendAllText(_path, line + "\n");
        }
        catch
        {
            // logging must never throw
        }
    }

    private sealed class FileLogger : ILogger
    {
        private readonly string _category;
        private readonly FileLoggerProvider _owner;

        public FileLogger(string category, FileLoggerProvider owner)
        {
            // Trim the namespace for readability.
            var i = category.LastIndexOf('.');
            _category = i >= 0 ? category[(i + 1)..] : category;
            _owner = owner;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= _owner._min;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var msg = formatter(state, exception);
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {logLevel,-5} {_category}: {msg}";
            if (exception is not null) line += $"\n    {exception}";
            _owner.Append(line);
        }
    }
}
