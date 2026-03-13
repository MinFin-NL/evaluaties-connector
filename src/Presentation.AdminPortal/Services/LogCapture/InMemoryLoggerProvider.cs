using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace EvaluatiesConnector.Presentation.AdminPortal.Services.LogCapture;

/// <summary>
/// In-memory logger provider that captures logs to a circular buffer for terminal display.
/// Thread-safe and supports polling for new logs.
/// </summary>
public class InMemoryLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _logs = new();
    private readonly int _maxLogCount;
    private int _nextId = 0;

    public InMemoryLoggerProvider(int maxLogCount = 1000)
    {
        _maxLogCount = maxLogCount;
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new InMemoryLogger(this, categoryName);
    }

    internal void AddLog(LogEntry entry)
    {
        entry.Id = Interlocked.Increment(ref _nextId);
        _logs.Enqueue(entry);

        // Maintain circular buffer
        while (_logs.Count > _maxLogCount)
        {
            _logs.TryDequeue(out _);
        }
    }

    /// <summary>
    /// Gets all logs in the buffer.
    /// </summary>
    public List<LogEntry> GetAllLogs()
    {
        return _logs.ToList();
    }

    /// <summary>
    /// Gets logs since a specific ID (for polling).
    /// </summary>
    public List<LogEntry> GetLogsSince(int lastLogId)
    {
        return _logs.Where(log => log.Id > lastLogId).ToList();
    }

    /// <summary>
    /// Gets the most recent N logs.
    /// </summary>
    public List<LogEntry> GetRecentLogs(int count)
    {
        return _logs.TakeLast(count).ToList();
    }

    /// <summary>
    /// Clears all logs from the buffer.
    /// </summary>
    public void Clear()
    {
        _logs.Clear();
        _nextId = 0;
    }

    public void Dispose()
    {
        // No resources to dispose
    }

    private class InMemoryLogger : ILogger
    {
        private readonly InMemoryLoggerProvider _provider;
        private readonly string _categoryName;

        public InMemoryLogger(InMemoryLoggerProvider provider, string categoryName)
        {
            _provider = provider;
            _categoryName = categoryName;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel != LogLevel.None;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;

            var entry = new LogEntry
            {
                Timestamp = DateTime.Now,
                Level = logLevel.ToString(),
                Category = _categoryName,
                Message = formatter(state, exception),
                Exception = exception?.ToString()
            };

            _provider.AddLog(entry);
        }
    }
}
