using CLOOPS.microservices;
using Cronos;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class CronBackgroundServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, 250, TimeSpan.Zero);

    [Fact]
    public async Task RunsOncePerOccurrence_AndNeverEarly()
    {
        var runs = await RunAsync("* * * * * *", count: 50, (_, _) => Task.CompletedTask);

        Assert.All(runs, run => Assert.InRange(run.Millisecond, 0, 2));
        Assert.Equal(50, runs.Select(run => run.ToUnixTimeSeconds()).Distinct().Count());
        Assert.Equal(49, (int)Math.Round((runs[^1] - runs[0]).TotalSeconds));
    }

    [Fact]
    public async Task WhenARunThrows_ContinuesWithTheNextOccurrence()
    {
        var runs = await RunAsync("* * * * * *", count: 3, (_, _) => throw new InvalidOperationException("boom"));

        Assert.Equal(3, runs.Count);
    }

    [Fact]
    public async Task WhenARunIsSlow_SkipsPassedOccurrencesInsteadOfOverlapping()
    {
        var active = 0;
        var runs = await RunAsync("* * * * * *", count: 5, async (clock, _) =>
        {
            Assert.Equal(1, Interlocked.Increment(ref active));
            await Task.Yield();
            clock.Advance(TimeSpan.FromSeconds(2.5));
            Interlocked.Decrement(ref active);
        });

        Assert.All(runs.Zip(runs.Skip(1)), pair => Assert.Equal(3, (int)Math.Round((pair.Second - pair.First).TotalSeconds)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task WhenCronIsBlank_TheJobIsDisabled(string? cron)
    {
        var job = new Job(cron, new EarlyTimerClock(Start), (_, _) => throw new InvalidOperationException("must not run"));

        await job.StartAsync(CancellationToken.None);
        await job.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(job.Runs);
    }

    [Fact]
    public void WhenCronIsInvalid_ThrowsAtConstruction()
    {
        Assert.Throws<CronFormatException>(() => new Job("nonsense", new EarlyTimerClock(Start), (_, _) => Task.CompletedTask));
    }

    private static async Task<List<DateTimeOffset>> RunAsync(
        string cron, int count, Func<EarlyTimerClock, CancellationToken, Task> body)
    {
        var done = new TaskCompletionSource();
        Job? job = null;
        job = new Job(cron, new EarlyTimerClock(Start), async (clock, ct) =>
        {
            if (job!.Runs.Count == count)
            {
                done.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            await body(clock, ct);
        });

        await job.StartAsync(CancellationToken.None);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        await job.StopAsync(CancellationToken.None);
        return job.Runs;
    }

    private sealed class Job : CronBackgroundService
    {
        private readonly EarlyTimerClock clock;
        private readonly Func<EarlyTimerClock, CancellationToken, Task> body;

        public Job(string? cron, EarlyTimerClock clock, Func<EarlyTimerClock, CancellationToken, Task> body)
            : base(cron, NullLogger<Job>.Instance)
        {
            (this.clock, this.body) = (clock, body);
            Clock = clock;
        }

        public List<DateTimeOffset> Runs { get; } = [];

        protected override Task RunAsync(CancellationToken ct)
        {
            Runs.Add(clock.Now);
            return body(clock, ct);
        }
    }
}
