using Xunit;

namespace cloops.microservices.sdk.Tests;

public class CacheRefreshBackoffTests
{
    /// <summary>TestCache refreshes hourly, so everything before the second occurrence is a retry.</summary>
    [Fact]
    public async Task FailedRefresh_RetriesWithBackoff_AndNeverSkipsTheNextOccurrence()
    {
        var firstRun = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);
        var clock = new EarlyTimerClock(firstRun.AddMinutes(-1));
        var runs = new List<DateTimeOffset>();
        var done = new TaskCompletionSource();
        var cache = new TestCache(async _ =>
        {
            runs.Add(clock.Now);
            if (clock.Now >= firstRun.AddHours(1))
            {
                done.SetResult();
                await Task.Delay(Timeout.Infinite);
            }

            throw new TimeoutException("source is down");
        }, clock: clock);

        await cache.StartAsync(CancellationToken.None);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));

        var gaps = runs.Zip(runs.Skip(1), (a, b) => (b - a).TotalSeconds).ToList();
        Assert.InRange((runs[0] - firstRun).TotalMilliseconds, 0, 2);
        Assert.InRange(gaps[0], 5, 6.1);
        Assert.InRange(gaps[1], 10, 11.1);
        Assert.InRange(gaps[2], 20, 21.1);
        Assert.All(gaps, gap => Assert.InRange(gap, 0, 321.1));
        Assert.InRange((runs[^1] - firstRun.AddHours(1)).TotalMilliseconds, 0, 2);
    }
}
