using Microsoft.Extensions.Logging;
using Xunit;

namespace cloops.microservices.sdk.Tests.Background;

public class BackgroundQueueShutdownTests
{
    [Fact]
    public async Task Stop_WaitsForRunningAndWaitingJobs()
    {
        await using var harness = new QueueHarness();
        var gate = new Gate();
        var done = 0;
        await harness.Queue.EnqueueAsync("q", gate.RunAsync);
        for (var i = 0; i < 10; i++)
        {
            await harness.Queue.EnqueueAsync("q", _ => Task.FromResult(done++));
        }

        await gate.Started;
        var stop = harness.DrainAsync();
        Assert.False(stop.IsCompleted);

        gate.Release();
        await stop;
        Assert.Equal(10, done);
        Assert.DoesNotContain(harness.Logs, l => l.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Stop_WhenTheWindowEnds_CancelsRunningJobsAndLogsTheDroppedOnes()
    {
        await using var harness = new QueueHarness();
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new Gate();
        var waitingJobRan = false;
        await harness.Queue.EnqueueAsync("q", async ct =>
        {
            try
            {
                await gate.RunAsync(ct);
            }
            catch (OperationCanceledException)
            {
                cancelled.SetResult();
                throw;
            }
        });
        for (var i = 0; i < 5; i++)
        {
            await harness.Queue.EnqueueAsync("q", _ => Task.FromResult(waitingJobRan = true));
        }

        await gate.Started;
        using var window = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await harness.Queue.StopAsync(window.Token).WaitAsync(QueueHarness.Timeout);

        await cancelled.Task.WaitAsync(QueueHarness.Timeout);
        await harness.DrainAsync();
        Assert.False(waitingJobRan);
        var warning = Assert.Single(harness.Logs, l => l.Level == LogLevel.Warning);
        Assert.Contains("'q' dropped 5 waiting jobs and cancelled 1 running jobs", warning.Message);
        Assert.DoesNotContain(harness.Logs, l => l.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Stop_DoesNotHangOnAJobThatIgnoresItsToken()
    {
        await using var harness = new QueueHarness();
        var gate = new Gate();
        await harness.Queue.EnqueueAsync("q", _ => gate.RunAsync(CancellationToken.None));
        await gate.Started;

        await harness.StopNowAsync();
        gate.Release();
    }

    [Theory]
    [InlineData("used-before")]
    [InlineData("never-used")]
    public async Task EnqueueAfterStop_IsRefused(string queue)
    {
        await using var harness = new QueueHarness();
        await harness.Queue.EnqueueAsync("used-before", _ => Task.CompletedTask);
        await harness.DrainAsync();

        Assert.False(harness.Queue.TryEnqueue(queue, _ => Task.CompletedTask));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await harness.Queue.EnqueueAsync(queue, _ => Task.CompletedTask));
        Assert.Contains($"'{queue}' no longer accepts jobs", error.Message);
    }

    [Fact]
    public async Task Stop_ReleasesCallersWaitingForSpace()
    {
        await using var harness = new QueueHarness("q", capacity: 1);
        var gate = new Gate();
        await harness.Queue.EnqueueAsync("q", gate.RunAsync);
        await gate.Started;
        await harness.Queue.EnqueueAsync("q", _ => Task.CompletedTask);
        var blocked = harness.Queue.EnqueueAsync("q", _ => Task.CompletedTask).AsTask();

        var stop = harness.DrainAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => blocked.WaitAsync(QueueHarness.Timeout));
        Assert.Contains("shutting down", error.Message);

        gate.Release();
        await stop;
    }
}
