using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace cloops.microservices.sdk.Tests.Background;

/// <summary>A BackgroundQueue with captured logs. Every wait is bounded so a bug fails the test instead of hanging it.</summary>
internal sealed class QueueHarness : ILogger<BackgroundQueue>, IAsyncDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    public QueueHarness(string? configure = null, int concurrency = 1, int capacity = 1000)
    {
        var settings = new Dictionary<string, QueueSettings>();
        if (configure is not null)
        {
            settings[configure] = new QueueSettings(concurrency, capacity);
        }

        Queue = new BackgroundQueue(settings, new BackgroundQueueTelemetry(this, new BaseAppSettings { AssemblyName = SourceName }, Meters));
    }

    public string SourceName { get; } = $"test-{Guid.NewGuid():N}";
    public IMeterFactory Meters => services.GetRequiredService<IMeterFactory>();
    public BackgroundQueue Queue { get; }
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Error)> Logs { get; } = new();

    /// <summary>Stops the queue and lets it finish everything that was accepted.</summary>
    public Task DrainAsync() => Queue.StopAsync(CancellationToken.None).WaitAsync(Timeout);

    /// <summary>Stops the queue with a shutdown window that is already over.</summary>
    public Task StopNowAsync() => Queue.StopAsync(new CancellationToken(canceled: true)).WaitAsync(Timeout);

    public async ValueTask DisposeAsync()
    {
        await StopNowAsync();
        await services.DisposeAsync();
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;
    public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format) =>
        Logs.Enqueue((level, format(state, error), error));
}

/// <summary>A job that blocks until released.</summary>
internal sealed class Gate
{
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Started => started.Task.WaitAsync(QueueHarness.Timeout);
    public void Release() => released.TrySetResult();

    public Task RunAsync(CancellationToken ct)
    {
        started.TrySetResult();
        return released.Task.WaitAsync(ct);
    }
}
