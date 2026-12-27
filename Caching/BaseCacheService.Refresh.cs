using CLOOPS.NATS.Locking;
using Microsoft.Extensions.Logging;
using NATS.Client.KeyValueStore;

namespace CLOOPS.microservices;

public abstract partial class BaseCacheService<TValue>
{
    /// <summary>
    /// Refreshes the entire cache from the source of truth via <see cref="HydrateAllAsync"/>.
    /// Acquires a distributed lock so only one pod hydrates at a time when NATS is configured.
    /// </summary>
    /// <param name="retries">Number of retry attempts when the distributed lock is held by another instance. Defaults to 0.</param>
    /// <param name="throwOnFail">
    /// When <c>true</c>, throws if the lock cannot be acquired - when another instance holds it, when
    /// the lock key is invalid, and when the lock service itself fails. When <c>false</c> (the default):
    /// an invalid lock key is logged as an error and the refresh proceeds <i>without</i> a distributed
    /// lock (the key can never work, so blocking forever is pointless), while a failing lock service
    /// is logged as an error and the refresh is <i>skipped</i> until the next scheduled run (the
    /// failure is correlated across pods, so refreshing unlocked would cause a thundering herd).
    /// Neither case fails host startup. Entries that cannot be written are logged, and thrown only
    /// when this is <c>true</c>, as is a failure to store the values in Redis; the remaining entries are always written.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    public Task RefreshAllAsync(int retries = 0, bool throwOnFail = false, CancellationToken ct = default)
    {
        return RefreshAsync(retries, throwOnFail, occurrence: null, ct);
    }

    /// <summary>Counts every failed refresh once; cancellation is not a failure.</summary>
    private async Task RefreshAsync(int retries, bool throwOnFail, DateTimeOffset? occurrence, CancellationToken ct)
    {
        try
        {
            await RefreshCoreAsync(retries, throwOnFail, occurrence, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            CacheMetrics.RefreshFailures.Add(1, metricTag);
            throw;
        }
    }

    private async Task RefreshCoreAsync(int retries, bool throwOnFail, DateTimeOffset? occurrence, CancellationToken ct)
    {
        EnsureBulkHydrationSupported();

        if (retries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(retries), retries, "Retries cannot be negative.");
        }

        if (!config.UseDistributedRefreshLock)
        {
            // Per-pod refresh: every instance hydrates independently. Used for caches
            // whose value is intrinsically per-pod (e.g. an L1-only readiness probe).
            await ReplaceAllAsync(throwOnFail, occurrence, ct);
            return;
        }

        if (natsClient == null)
        {
            logger.LogWarning("[{CacheName}]::NATS client is not configured; running cache refresh without a distributed lock", CacheName);
            await ReplaceAllAsync(throwOnFail, occurrence, ct);
            return;
        }

        var attempts = retries + 1;
        var lockKey = GetRefreshLockKey(CacheName);

        // DETERMINISTIC failure: the key is structurally invalid (e.g. the cache name contains a
        // space or ':'), so NATS will reject it on every attempt, forever, on every pod. Blocking
        // refresh permanently over a key that can never work is worse than refreshing unlocked, and
        // crashing the host over a cache refresh is worse still - so log loudly and degrade.
        // This is checked up front, OUTSIDE the acquisition try/catch, precisely so that it cannot
        // be confused with a transient lock failure. Do not merge the two: see the catch below.
        var lockKeyError = NatsKvKey.GetValidationError(lockKey);
        if (lockKeyError != null)
        {
            if (throwOnFail)
            {
                throw new InvalidOperationException($"[{CacheName}]::{lockKeyError}");
            }

            logger.LogError(
                "[{CacheName}]::{CacheRefreshLockKeyError} Running cache refresh WITHOUT a distributed lock; fix the cache name so the lock key only contains characters NATS KV accepts.",
                CacheName,
                lockKeyError);
            await ReplaceAllAsync(throwOnFail, occurrence, ct);
            return;
        }

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            DistributedLockHandle? handle;
            try
            {
                handle = await natsClient.AcquireDistributedLockAsync(
                    lockKey,
                    TimeSpan.FromMilliseconds(500),
                    ct: ct);
            }
            catch (Exception ex) when (ex is NatsKVCreateException or NatsKVWrongLastRevisionException)
            {
                // Another instance created the lock first. cloops.nats 2.0.0 throws instead of returning
                // null: the second type when the key was locked and released before, the first otherwise.
                handle = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // TRANSIENT failure: the key is known-good, so this is the lock *service* failing -
                // a NATS outage, a missing KV bucket, a timeout. Unlike the deterministic case above
                // this is a CORRELATED failure across the whole fleet: every pod fails at the same
                // moment. Refreshing unlocked here would turn a NATS outage into a thundering herd -
                // every pod hydrating from the source of truth on every cron tick, with matching L2
                // write amplification, exactly when the system is least able to absorb it.
                //
                // So: skip this refresh without hydrating and let the next cron tick retry. Startup
                // still proceeds (entries hydrate on demand through the single-key read-through
                // path) rather than taking the host down over a cache refresh.
                if (throwOnFail)
                {
                    throw;
                }

                CacheMetrics.RefreshFailures.Add(1, metricTag);
                logger.LogError(ex, "[{CacheName}]::Could not acquire the cache refresh lock '{CacheRefreshLockKey}'; skipping this refresh", CacheName, lockKey);
                return;
            }

            if (handle != null)
            {
                await using (handle)
                {
                    await ReplaceUnlessCompletedAsync(throwOnFail, occurrence, ct);
                }

                return;
            }

            if (attempt < attempts)
            {
                var retryDelay = TimeSpan.FromSeconds(5) + TimeSpan.FromMilliseconds(Random.Shared.Next(1000));
                logger.LogDebug("[{CacheName}]::Cache refresh lock attempt {RefreshLockAttempt}/{RefreshLockAttempts} failed; retrying in {RefreshLockRetryDelay}", CacheName, attempt, attempts, retryDelay);
                await Task.Delay(retryDelay, ct);
            }
        }

        var message = $"[{CacheName}]::Cache refresh skipped because another instance holds the refresh lock";
        if (throwOnFail)
        {
            throw new InvalidOperationException(message);
        }

        logger.LogDebug("{CacheRefreshSkipReason}", message);
    }

    /// <summary>Skips a cron occurrence that another pod has already refreshed.</summary>
    private async Task ReplaceUnlessCompletedAsync(bool throwOnFail, DateTimeOffset? occurrence, CancellationToken ct)
    {
        if (refreshMarker == null || occurrence == null)
        {
            await ReplaceAllAsync(throwOnFail, occurrence, ct);
            return;
        }

        if (await refreshMarker.IsCompletedAsync(occurrence.Value, ct))
        {
            logger.LogDebug("[{CacheName}]::Another instance already refreshed the {CacheRefreshOccurrence} occurrence", CacheName, occurrence);
            return;
        }

        await ReplaceAllAsync(throwOnFail, occurrence, ct);
        await refreshMarker.SetCompletedAsync(occurrence.Value, ct);
    }
}
