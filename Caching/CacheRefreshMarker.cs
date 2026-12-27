using System.Globalization;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>
/// Records in L2 which cron occurrence was refreshed last, so a pod whose clock runs late does not
/// repeat it.
/// </summary>
internal sealed class CacheRefreshMarker(IDistributedCache l2, string cacheName, TimeSpan ttl, ILogger logger)
{
    // Entry keys cannot contain ':', so this can never collide with a cached value.
    private readonly string key = $"{cacheName}::last-refresh";

    internal async Task<bool> IsCompletedAsync(DateTimeOffset occurrence, CancellationToken ct)
    {
        try
        {
            var last = await l2.GetStringAsync(key, ct);
            // A marker further ahead means a clock was set back, not that this occurrence is done.
            return long.TryParse(last, CultureInfo.InvariantCulture, out var ticks)
                && ticks >= occurrence.UtcTicks
                && ticks - occurrence.UtcTicks <= CronTiming.StepBackTolerance.Ticks;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "[{CacheName}]::Could not read the last refresh marker", cacheName);
            return false;
        }
    }

    /// <summary>Throws when L2 rejects the marker: the refreshed values are then unlikely to have arrived either.</summary>
    internal async Task SetCompletedAsync(DateTimeOffset occurrence, CancellationToken ct)
    {
        try
        {
            await l2.SetStringAsync(
                key,
                occurrence.UtcTicks.ToString(CultureInfo.InvariantCulture),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl },
                ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw new LostWritesException($"[{cacheName}]::Could not write the last refresh marker", ex);
        }
    }
}
