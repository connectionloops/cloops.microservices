using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

public abstract partial class BaseCacheService<TValue>
{
    private const int MaxParallelWrites = 16;

    private readonly SemaphoreSlim replaceGate = new(1);

    /// <summary>Keys passed to SetAsync / RemoveAsync on this pod while a bulk refresh runs; null otherwise.</summary>
    private volatile ConcurrentDictionary<string, byte>? changedDuringRefresh;

    /// <summary>
    /// Hydrates everything and overwrites entries in place. Entries that vanished from the source stay
    /// until their TTL expires; see docs/caching.md > Design Notes for why the tag is not invalidated.
    /// </summary>
    private async Task ReplaceAllAsync(bool throwOnFail, DateTimeOffset? occurrence, CancellationToken ct)
    {
        await replaceGate.WaitAsync(ct);
        try
        {
            var started = Stopwatch.GetTimestamp();
            var changed = changedDuringRefresh = new ConcurrentDictionary<string, byte>();
            var values = await HydrateAllAsync(ct);

            var lostBefore = redis?.FailedWrites ?? 0;
            var failed = 0;
            Exception? lastError = null;
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = MaxParallelWrites, CancellationToken = ct };
            await Parallel.ForEachAsync(values, parallel, async (entry, token) =>
            {
                try
                {
                    await WriteHydratedAsync(entry.Key, entry.Value, changed, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    lastError = ex;
                    Interlocked.Increment(ref failed);
                }
            });

            CacheMetrics.RefreshDuration.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, metricTag);
            CacheMetrics.RefreshEntries.Record(values.Count, metricTag);

            if (failed > 0)
            {
                Report(new InvalidOperationException($"[{CacheName}]::{failed} of {values.Count} cache entries could not be refreshed", lastError), throwOnFail);
            }

            // The counter is shared, so another cache's lost write also makes this one retry, up to the cap.
            var lost = (redis?.FailedWrites ?? 0) - lostBefore;
            if (lost > 0)
            {
                // A scheduled refresh always throws, so that it is retried with backoff.
                Report(
                    new LostWritesException($"[{CacheName}]::{lost} Redis writes failed during the refresh; other instances may read older values"),
                    shouldThrow: throwOnFail || occurrence != null);
            }

            logger.LogDebug("[{CacheName}]::Refreshed {CacheEntryCount} cache entries", CacheName, values.Count - failed);
        }
        finally
        {
            changedDuringRefresh = null;
            replaceGate.Release();
        }
    }

    /// <summary>Writes one hydrated value unless a caller changed the key after hydration started.</summary>
    private async Task WriteHydratedAsync(
        string key, TValue value, ConcurrentDictionary<string, byte> changed, CancellationToken ct)
    {
        ValidateEntryKey(key);
        if (changed.ContainsKey(key))
        {
            return;
        }

        var cacheKey = GetCacheKey(key);
        await cache.SetAsync(cacheKey, value, defaultEntryOptions, entryTags, ct);

        // The caller's change may have landed between the check and our write. We cannot tell which
        // write won, so drop the entry and let the next read hydrate it.
        if (changed.ContainsKey(key))
        {
            await cache.RemoveAsync(cacheKey, ct);
        }
    }

    private void Report(Exception failure, bool shouldThrow)
    {
        if (shouldThrow)
        {
            throw failure;
        }

        CacheMetrics.RefreshFailures.Add(1, metricTag);
        logger.LogError(failure, "[{CacheName}]::Cache refresh is incomplete; everything else was written", CacheName);
    }
}
