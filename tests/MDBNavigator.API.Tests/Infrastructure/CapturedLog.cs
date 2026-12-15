using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace MDBNavigator.API.Tests.Infrastructure
{
    // Everything the app logs, as a log file would have it: the message, and an exception with all its text.
    public sealed class CapturedLog : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _entries = new();

        // The entries with this text in them.
        public IReadOnlyList<string> With(string text) => [.. _entries.Where(entry => entry.Contains(text, StringComparison.Ordinal))];

        public ILogger CreateLogger(string categoryName) => new Logger(_entries);

        public void Dispose()
        {
        }

        private sealed class Logger : ILogger
        {
            private readonly ConcurrentQueue<string> _entries;

            public Logger(ConcurrentQueue<string> entries) => _entries = entries;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => _entries.Enqueue($"{logLevel} {formatter(state, exception)} {exception}");
        }
    }
}
