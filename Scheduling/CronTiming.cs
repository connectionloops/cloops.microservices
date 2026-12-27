using Cronos;

namespace CLOOPS.microservices;

/// <summary>Clock arithmetic shared by every cron loop in the SDK.</summary>
internal static class CronTiming
{
    // Task.Delay throws above ~49 days, and re-reading the clock also absorbs clock adjustments.
    private static readonly TimeSpan MaxDelay = TimeSpan.FromMinutes(1);

    /// <summary>A clock set back by more than this is followed; smaller corrections never repeat an occurrence.</summary>
    internal static readonly TimeSpan StepBackTolerance = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Returns the first occurrence later than now, in local time. It is also later than
    /// <paramref name="last"/>, unless the clock was set back beyond the tolerance since then.
    /// </summary>
    internal static DateTimeOffset? NextOccurrence(this CronExpression cron, DateTimeOffset last, TimeProvider clock)
    {
        var now = clock.GetLocalNow();
        return cron.GetNextOccurrence(last > now && last - now <= StepBackTolerance ? last : now, TimeZoneInfo.Local);
    }

    /// <summary>
    /// Returns true once the clock has reached <paramref name="due"/>, never before. Returns false when the
    /// clock is set back beyond the tolerance meanwhile: the caller must then compute a new due time.
    /// </summary>
    internal static async Task<bool> DelayUntilAsync(this TimeProvider clock, DateTimeOffset due, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        while (now < due)
        {
            // Timers can fire up to 1ms early and drop fractions, so round up and check the clock again.
            var delay = TimeSpan.FromMilliseconds(Math.Ceiling((due - now).TotalMilliseconds));
            await Task.Delay(delay < MaxDelay ? delay : MaxDelay, clock, ct).ConfigureAwait(false);

            var previous = now;
            now = clock.GetUtcNow();
            if (previous - now > StepBackTolerance)
            {
                return false;
            }
        }

        return true;
    }
}
