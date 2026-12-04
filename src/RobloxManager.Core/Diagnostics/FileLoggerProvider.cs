using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;

namespace RobloxManager.Core.Diagnostics;

/// <summary>
/// Minimal asynchronous file logger: one file per day under the logs folder, written by a background thread.
/// Callers must never log secrets (the app has none to log: no passwords/cookies are handled).
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _directory;
    private readonly BlockingCollection<string> _queue = new(boundedCapacity: 10_000);
    private readonly Thread _writer;
    private readonly LogLevel _minimum;

    public FileLoggerProvider(string directory, LogLevel minimum = LogLevel.Information, int retentionDays = 14)
    {
        _directory = directory;
        _minimum = minimum;
        Directory.CreateDirectory(directory);
        CleanOld(retentionDays);
        _writer = new Thread(WriteLoop) { IsBackground = true, Name = "FileLogger" };
        _writer.Start();
    }

    public string CurrentFile => Path.Combine(_directory, $"app-{DateTime.Now:yyyyMMdd}.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal void Enqueue(string line) => _queue.TryAdd(line);

    private void WriteLoop()
    {
        foreach (string line in _queue.GetConsumingEnumerable())
        {
            try
            {
                File.AppendAllText(CurrentFile, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException)
            {
                // logging must never crash the app
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private void CleanOld(int retentionDays)
    {
        try
        {
            foreach (var file in new DirectoryInfo(_directory).GetFiles("app-*.log"))
            {
                if (file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-retentionDays))
                {
                    file.Delete();
                }
            }
        }
        catch (IOException)
        {
        }
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(2));
        _queue.Dispose();
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        private readonly string _category = category[(category.LastIndexOf('.') + 1)..];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= provider._minimum && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(" [").Append(logLevel.ToString().ToUpperInvariant()[..4])
              .Append("] ").Append(_category).Append(": ").Append(formatter(state, exception));
            if (exception is not null)
            {
                sb.AppendLine().Append(exception);
            }

            provider.Enqueue(sb.ToString());
        }
    }
}
