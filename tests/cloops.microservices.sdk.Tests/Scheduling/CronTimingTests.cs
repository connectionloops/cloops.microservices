using CLOOPS.microservices;
using CLOOPS.microservices.Extensions;
using Cronos;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class CronTimingTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, 250, TimeSpan.Zero);
    private static readonly CronExpression EverySecond = CronExpression.Parse("* * * * * *", CronFormat.IncludeSeconds);

    [Fact]
    public async Task DelayUntilAsync_WhenTimersFireEarly_StillReachesTheDueTime()
    {
        var clock = new EarlyTimerClock(Start);
        var due = Start.AddSeconds(5);

        await clock.DelayUntilAsync(due, CancellationToken.None);

        Assert.InRange(clock.Now, due, due.AddMilliseconds(2));
    }

    [Fact]
    public async Task DelayUntilAsync_SupportsDelaysBeyondTheTaskDelayMaximum()
    {
        var clock = new EarlyTimerClock(Start);
        var due = Start.AddDays(60);

        await clock.DelayUntilAsync(due, CancellationToken.None);

        Assert.True(clock.Now >= due);
    }

    [Fact]
    public async Task DelayUntilAsync_WhenCancelled_Throws()
    {
        using var cts = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => TimeProvider.System.DelayUntilAsync(DateTimeOffset.UtcNow.AddDays(90), cts.Token));
    }

    [Fact]
    public void NextOccurrence_WhenTheClockSteppedBack_DoesNotRepeatTheLastOccurrence()
    {
        var clock = new EarlyTimerClock(Start);
        var last = Start.AddSeconds(3).AddMilliseconds(-250);

        Assert.Equal(last.AddSeconds(1), EverySecond.NextOccurrence(last, clock));
    }

    [Fact]
    public async Task AwaitUntilNextOccurrenceAsync_NeverReturnsEarlyOrTwiceForOneOccurrence()
    {
        var seconds = new List<long>();
        for (var i = 0; i < 3; i++)
        {
            var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert.True(await EverySecond.AwaitUntilNextOccurrenceAsync(
                NullLogger.Instance, "* * * * * *", "test", CancellationToken.None));
            var after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            Assert.True(after > before, "returned before the occurrence");
            seconds.Add(after);
        }

        Assert.Equal(seconds.Distinct(), seconds);
    }
}
