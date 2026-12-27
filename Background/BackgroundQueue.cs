using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>Creates queues by name on first use and drains them on shutdown.</summary>
internal sealed class BackgroundQueue : IBackgroundQueue, IHostedService
{
    // Each queue holds workers and a metric series forever, so names built from ids would leak both.
    internal const int MaxQueues = 100;

    private readonly ConcurrentDictionary<string, NamedQueue> queues = new();
    private readonly IReadOnlyDictionary<string, QueueSettings> settings;
    private readonly BackgroundQueueTelemetry telemetry;
    private readonly CancellationTokenSource abort = new();
    private readonly Lock gate = new();
    private bool stopping;

    public BackgroundQueue(IReadOnlyDictionary<string, QueueSettings> settings, BackgroundQueueTelemetry telemetry)
    {
        this.settings = settings;
        this.telemetry = telemetry;
        telemetry.ObserveDepth(() => queues.Values.Select(q => q.Depth));
    }

    public ValueTask EnqueueAsync(string queue, Func<CancellationToken, Task> job, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        return GetOrCreate(queue) is { } target ? target.EnqueueAsync(job, ct) : throw Stopped(queue);
    }

    public bool TryEnqueue(string queue, Func<CancellationToken, Task> job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return GetOrCreate(queue)?.TryEnqueue(job) ?? false;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Drains until <paramref name="cancellationToken"/> fires (the host shutdown window), then gives up.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        lock (gate)
        {
            stopping = true;
        }

        foreach (var queue in queues.Values)
        {
            queue.Close();
        }

        try
        {
            await Task.WhenAll(queues.Values.Select(q => q.Completion)).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            foreach (var queue in queues.Values.Where(q => !q.Completion.IsCompleted))
            {
                telemetry.Logger.LogWarning(
                    "⚠️ Shutdown window ended: background queue '{Queue}' dropped {Dropped} waiting jobs and cancelled {Cancelled} running jobs",
                    queue.Name, queue.Waiting, queue.Running);
            }

            // Not awaited: a job's cancellation callback must not hold up shutdown.
            _ = abort.CancelAsync();
        }
    }

    internal static InvalidOperationException Stopped(string queue) =>
        new($"Background queue '{queue}' no longer accepts jobs because the app is shutting down.");

    /// <summary>Returns null when the queue does not exist and the app is shutting down.</summary>
    private NamedQueue? GetOrCreate(string name)
    {
        if (queues.TryGetValue(name, out var queue))
        {
            return queue;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (gate)
        {
            if (stopping || queues.TryGetValue(name, out queue))
            {
                return queue;
            }

            if (queues.Count >= MaxQueues)
            {
                throw new InvalidOperationException(
                    $"Cannot create background queue '{name}': the limit is {MaxQueues} queues. Use fixed queue names, not names built from ids.");
            }

            var limits = settings.GetValueOrDefault(name, QueueSettings.Default);
            queue = queues[name] = new NamedQueue(name, limits, telemetry, abort.Token);
            telemetry.Logger.LogInformation(
                "✅ Started background queue '{Queue}' (concurrency {Concurrency}, capacity {Capacity})",
                name, limits.Concurrency, limits.Capacity);
            return queue;
        }
    }
}
