using Microsoft.Extensions.Logging;

namespace FiapX.Tests.Unit.Mocks;

public sealed class LoggerMock<TCategory> : ILogger<TCategory>
{
    public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_entries)
                return [.. _entries];
        }
    }

    public IReadOnlyList<LogEntry> EntriesOf(LogLevel level) =>
        Entries.Where(entry => entry.Level == level).ToList();

    public bool HasEntry(LogLevel level, string messageFragment) =>
        Entries.Any(entry =>
            entry.Level == level &&
            entry.Message.Contains(messageFragment, StringComparison.Ordinal));

    IDisposable? ILogger.BeginScope<TState>(TState state) => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (_entries)
            _entries.Add(new LogEntry(logLevel, formatter(state, exception), exception));
    }
}
