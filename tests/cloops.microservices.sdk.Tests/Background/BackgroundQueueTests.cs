using Microsoft.Extensions.Logging;
using Xunit;

namespace cloops.microservices.sdk.Tests.Background;

public class BackgroundQueueTests
{
    [Fact]
    public async Task DefaultQueue_RunsJobsOneAtATimeInOrder()
    {
        await using var harness = new QueueHarness();
        var seen = new List<int>();

        for (var i = 0; i < 200; i++)
        {
            var n = i;
            await harness.Queue.EnqueueAsync("q", async _ =>
            {
                await Task.Yield();
                seen.Add(n);
            });
        }

        await harness.DrainAsync();
        Assert.Equal(Enumerable.Range(0, 200), seen);
    }

    [Fact]
    public async Task Concurrency_IsReachedButNeverExceeded()
    {
        await using var harness = new QueueHarness("q", concurrency: 3);
        var allBusy = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = 0;
        var peak = 0;

        for (var i = 0; i < 30; i++)
        {
            await harness.Queue.EnqueueAsync("q", async ct =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref peak, now);
                if (now >= 3) allBusy.TrySetResult();
                await allBusy.Task.WaitAsync(ct);
                await Task.Delay(1, ct);
                Interlocked.Decrement(ref running);
            });
        }

        await harness.DrainAsync();
        Assert.Equal(3, peak);
    }

    [Fact]
    public async Task FullQueue_HoldsEnqueueAsyncBackAndRejectsTryEnqueue()
    {
        await using var harness = new QueueHarness("q", capacity: 1);
        var gate = new Gate();
        await harness.Queue.EnqueueAsync("q", gate.RunAsync);
        await gate.Started;
        await harness.Queue.EnqueueAsync("q", _ => Task.CompletedTask);

        var blocked = harness.Queue.EnqueueAsync("q", _ => Task.CompletedTask).AsTask();
        Assert.False(blocked.IsCompleted);
        Assert.False(harness.Queue.TryEnqueue("q", _ => Task.CompletedTask));

        using var cts = new CancellationTokenSource();
        var cancelled = harness.Queue.EnqueueAsync("q", _ => Task.CompletedTask, cts.Token).AsTask();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        gate.Release();
        await blocked.WaitAsync(QueueHarness.Timeout);
    }

    [Fact]
    public async Task BlockedQueue_DoesNotAffectOtherQueues()
    {
        await using var harness = new QueueHarness("slow", capacity: 1);
        var gate = new Gate();
        await harness.Queue.EnqueueAsync("slow", gate.RunAsync);
        await gate.Started;
        Assert.True(harness.Queue.TryEnqueue("slow", _ => Task.CompletedTask));
        Assert.False(harness.Queue.TryEnqueue("slow", _ => Task.CompletedTask));

        var other = new Gate();
        Assert.True(harness.Queue.TryEnqueue("other", other.RunAsync));
        await other.Started;
    }

    [Fact]
    public async Task ThrowingJobs_AreLoggedWithTheQueueNameAndDoNotKillTheWorker()
    {
        await using var harness = new QueueHarness();
        var ran = false;

        await harness.Queue.EnqueueAsync("emails", _ => throw new InvalidOperationException("sync"));
        await harness.Queue.EnqueueAsync("emails", async _ =>
        {
            await Task.Yield();
            throw new OperationCanceledException("a timeout inside the job is a failure too");
        });
        await harness.Queue.EnqueueAsync("emails", _ =>
        {
            ran = true;
            return Task.CompletedTask;
        });

        await harness.DrainAsync();
        Assert.True(ran);
        var errors = harness.Logs.Where(l => l.Level == LogLevel.Error).ToArray();
        Assert.Equal(2, errors.Length);
        Assert.All(errors, e => Assert.Contains("'emails'", e.Message));
        Assert.All(errors, e => Assert.NotNull(e.Error));
    }

    [Fact]
    public async Task TooManyQueueNames_Throws()
    {
        await using var harness = new QueueHarness();
        for (var i = 0; i < CLOOPS.microservices.BackgroundQueue.MaxQueues; i++)
        {
            Assert.True(harness.Queue.TryEnqueue($"q{i}", _ => Task.CompletedTask));
        }

        Assert.Throws<InvalidOperationException>(() => harness.Queue.TryEnqueue("one-more", _ => Task.CompletedTask));
        Assert.True(harness.Queue.TryEnqueue("q0", _ => Task.CompletedTask));
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current) { }
    }
}
