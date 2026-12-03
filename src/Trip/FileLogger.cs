using System.Text;

namespace Trip;

/// <summary>
/// Persists application logs on the sandbox disk next to Hermes logs, so they survive process restarts
/// and can be read with <c>aca sandbox exec</c>. Rotates at a fixed size to bound disk usage.
/// </summary>
public sealed class RotatingFileLoggerProvider(string directory, long maxBytes = 5 * 1024 * 1024, int backups = 3)
    : ILoggerProvider
{
    private readonly object gate = new();
    private readonly string path = Path.Combine(directory, "trip.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);
    public void Dispose() { }

    private void Write(string line)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var info = new FileInfo(path);
                if (info.Exists && info.Length + line.Length > maxBytes) Rotate();
                File.AppendAllText(path, line, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void Rotate()
    {
        for (var i = backups; i >= 1; i--)
        {
            var source = i == 1 ? path : $"{path}.{i - 1}";
            if (File.Exists(source)) File.Move(source, $"{path}.{i}", true);
        }
    }

    private sealed class FileLogger(RotatingFileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var line = new StringBuilder()
                .Append(DateTimeOffset.UtcNow.ToString("O")).Append(' ')
                .Append(logLevel.ToString().ToUpperInvariant()).Append(' ')
                .Append(category).Append(": ").Append(formatter(state, exception));
            if (exception is not null) line.Append('\n').Append(exception);
            provider.Write(line.Append('\n').ToString());
        }
    }
}
