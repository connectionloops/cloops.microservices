using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>One bounded channel and its fixed set of workers.</summary>
internal sealed class NamedQueue
{
    private readonly record struct Job(Func<CancellationToken, Task> Run, ActivityContext Caller);

    private readonly string name;
    private readonly string spanName;
    private readonly KeyValuePair<string, object?> tag;
    private readonly BackgroundQueueTelemetry telemetry;
    private readonly CancellationToken abort;
    private readonly Channel<Job> channel;
    private int running;

    public NamedQueue(string name, QueueSettings settings, BackgroundQueueTelemetry telemetry, CancellationToken abort)
    {
        this.name = name;
        this.telemetry = telemetry;
        this.abort = abort;
        spanName = $"queue {name}";
        tag = new("queue", name);
        channel = Channel.CreateBounded<Job>(settings.Capacity);

        // Workers outlive the request that happens to start them, so they must not inherit its AsyncLocals (HttpContext, Activity).
        using (ExecutionContext.SuppressFlow())
        {
            Completion = Task.WhenAll(Enumerable.Range(0, settings.Concurrency).Select(_ => Task.Run(WorkAsync)));
        }
    }

    public string Name => name;

    /// <summary>Completes when the queue is closed and its workers have stopped.</summary>
    public Task Completion { get; }

    public int Running => Volatile.Read(ref running);

    public int Waiting => channel.Reader.Count;

    public Measurement<int> Depth => new(Waiting, tag);

    public async ValueTask EnqueueAsync(Func<CancellationToken, Task> run, CancellationToken ct)
    {
        try
        {
            await channel.Writer.WriteAsync(NewJob(run), ct).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            throw BackgroundQueue.Stopped(name);
        }
    }

    public bool TryEnqueue(Func<CancellationToken, Task> run) => channel.Writer.TryWrite(NewJob(run));

    /// <summary>Refuses new jobs, including callers waiting for space. Accepted jobs still run.</summary>
    public void Close() => channel.Writer.TryComplete();

    private static Job NewJob(Func<CancellationToken, Task> run) => new(run, Activity.Current?.Context ?? default);

    private async Task WorkAsync()
    {
        while (!abort.IsCancellationRequested && await channel.Reader.WaitToReadAsync())
        {
            if (channel.Reader.TryRead(out var job))
            {
                await RunAsync(job);
            }
        }
    }

    // Must stay an async method: that is what keeps AsyncLocals set by one job from reaching the next.
    private async Task RunAsync(Job job)
    {
        Interlocked.Increment(ref running);
        using var activity = telemetry.Source.StartActivity(spanName, ActivityKind.Internal, job.Caller);
        var start = Stopwatch.GetTimestamp();
        try
        {
            await job.Run(abort);
        }
        catch (OperationCanceledException) when (abort.IsCancellationRequested)
        {
            // Already reported as cancelled by the shutdown log.
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            telemetry.Failures.Add(1, tag);
            telemetry.Logger.LogError(ex, "❌ Job failed in background queue '{Queue}'", name);
        }
        finally
        {
            telemetry.Duration.Record(Stopwatch.GetElapsedTime(start).TotalMilliseconds, tag);
            Interlocked.Decrement(ref running);
        }
    }
}
