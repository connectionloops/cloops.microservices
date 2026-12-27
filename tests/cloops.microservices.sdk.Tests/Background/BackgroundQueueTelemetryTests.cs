using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Xunit;

namespace cloops.microservices.sdk.Tests.Background;

public class BackgroundQueueTelemetryTests
{
    private static readonly AsyncLocal<string?> Ambient = new();

    [Fact]
    public async Task Job_ContinuesTheTraceOfItsOwnCaller()
    {
        await using var harness = new QueueHarness();
        var spans = new ConcurrentQueue<Activity>();
        using var listener = Listen(harness.SourceName, spans);
        using var source = new ActivitySource(harness.SourceName);

        ActivitySpanId first, second;
        using (var caller = source.StartActivity("caller-1")!)
        {
            first = caller.SpanId;
            await harness.Queue.EnqueueAsync("q", _ => Task.CompletedTask);
        }

        using (var caller = source.StartActivity("caller-2")!)
        {
            second = caller.SpanId;
            await harness.Queue.EnqueueAsync("q", _ => throw new InvalidOperationException("boom"));
        }

        await harness.Queue.EnqueueAsync("q", _ => Task.CompletedTask);
        await harness.DrainAsync();

        var jobs = spans.Where(s => s.OperationName == "queue q").ToArray();
        Assert.Equal([first, second, default], jobs.Select(s => s.ParentSpanId));
        Assert.Equal([ActivityStatusCode.Unset, ActivityStatusCode.Error, ActivityStatusCode.Unset], jobs.Select(s => s.Status));
    }

    [Fact]
    public async Task Job_DoesNotSeeAsyncLocalsOfTheCallerOrOfThePreviousJob()
    {
        await using var harness = new QueueHarness();
        var seen = new List<string?>();
        Ambient.Value = "caller";

        for (var i = 0; i < 2; i++)
        {
            await harness.Queue.EnqueueAsync("q", _ =>
            {
                seen.Add(Ambient.Value);
                Ambient.Value = "previous job";
                return Task.CompletedTask;
            });
        }

        await harness.DrainAsync();
        Assert.Equal([null, null], seen);
    }

    [Fact]
    public async Task FirstUse_WorksWhenTheCallerAlreadySuppressedItsContext()
    {
        await using var harness = new QueueHarness();
        using (ExecutionContext.SuppressFlow())
        {
            Assert.True(harness.Queue.TryEnqueue("q", _ => Task.CompletedTask));
        }
    }

    [Fact]
    public async Task Metrics_AreTaggedWithTheQueueOnly()
    {
        await using var harness = new QueueHarness();
        var measured = new ConcurrentQueue<(string Name, double Value, string Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == "AppMetrics" && instrument.Meter.Scope == harness.Meters) l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((i, v, tags, _) => measured.Enqueue((i.Name, v, Format(tags))));
        listener.SetMeasurementEventCallback<long>((i, v, tags, _) => measured.Enqueue((i.Name, v, Format(tags))));
        listener.SetMeasurementEventCallback<double>((i, v, tags, _) => measured.Enqueue((i.Name, v, Format(tags))));
        listener.Start();

        var gate = new Gate();
        await harness.Queue.EnqueueAsync("q", gate.RunAsync);
        await gate.Started;
        await harness.Queue.EnqueueAsync("q", _ => throw new InvalidOperationException("boom"));
        await harness.Queue.EnqueueAsync("q", _ => Task.CompletedTask);
        listener.RecordObservableInstruments();
        gate.Release();
        await harness.DrainAsync();

        Assert.Contains(("background_queue_depth", 2, "queue=q"), measured);
        Assert.Equal(("background_queue_failures", 1, "queue=q"), Assert.Single(measured, m => m.Name == "background_queue_failures"));
        Assert.Equal(3, measured.Count(m => m is { Name: "background_queue_job", Tags: "queue=q" }));
    }

    private static string Format(ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"));

    private static ActivityListener Listen(string source, ConcurrentQueue<Activity> spans)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
