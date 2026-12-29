using CLOOPS.NATS;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CLOOPS.microservices;

/// <summary>
/// Gives the NATS client the app's log for what cloops.nats itself writes, such as retried publishes and locks.
/// NATS.Net's own log stays off: it writes several lines and a stack trace for every connection attempt, and
/// <see cref="NatsLifecycleService"/> already logs the connection.
/// </summary>
internal sealed class NatsClientLoggerFactory(ILoggerFactory app) : ILoggerFactory
{
    private static readonly string sdkCategories = $"{typeof(CloopsNatsClient).Namespace}.";

    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith(sdkCategories, StringComparison.Ordinal) ? app.CreateLogger(categoryName) : NullLogger.Instance;

    public void AddProvider(ILoggerProvider provider) => app.AddProvider(provider);

    public void Dispose()
    {
        // The container owns the app's factory.
    }
}
