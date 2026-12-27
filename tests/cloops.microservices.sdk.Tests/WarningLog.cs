using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace cloops.microservices.sdk.Tests;

/// <summary>Collects the messages logged at warning level or above.</summary>
internal sealed class WarningLog : ILoggerProvider, ILogger
{
    internal ConcurrentQueue<string> Messages { get; } = new();

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;

    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> format)
    {
        if (IsEnabled(level))
        {
            Messages.Enqueue(format(state, ex));
        }
    }

    public void Dispose()
    {
    }
}
