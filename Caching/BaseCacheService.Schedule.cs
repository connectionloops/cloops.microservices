using Cronos;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

public abstract partial class BaseCacheService<TValue>
{
    private const int MaxLostWriteRetries = 7;

    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        ValidateBulkHydrationRequirements();

        if (config.RefreshOnStartup)
        {
            await WaitForNatsAsync(cancellationToken);
            await RefreshAllAsync(retries: 0, throwOnFail: false, ct: cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(config.RefreshCron))
        {
            logger.LogInformation("[{CacheName}]::Refresh cron is not specified: cache will be refreshed on individual keys basis as they expire per their TTL", CacheName);
            return;
        }

        scheduledRefreshTask = RunScheduledRefreshAsync(BaseUtil.GetCronExpression(config.RefreshCron), stoppingCts.Token);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.WhenAll(stoppingCts.CancelAsync(), scheduledRefreshTask ?? Task.CompletedTask).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // CancelAsync rethrows whatever the hydration's own cancellation callbacks throw.
            logger.LogWarning(ex, "[{CacheName}]::Error while stopping the cache", CacheName);
        }

        logger.LogInformation("Stopping {name} cache", config.Name);
    }

    private async Task WaitForNatsAsync(CancellationToken ct)
    {
        if (!config.UseDistributedRefreshLock || natsClient == null || BaseUtil.IsNatsConnected(natsClient))
        {
            return;
        }

        logger.LogInformation("[{CacheName}]::Waiting up to {NatsWaitTimeout} for NATS to connect before startup refresh", CacheName, BaseUtil.NatsConnectionWaitTimeout);
        if (!await BaseUtil.WaitForNatsConnectionAsync(natsClient, ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            logger.LogWarning("[{CacheName}]::Timed out waiting for NATS after {NatsWaitTimeout}; startup refresh is skipped unless the lock can still be acquired", CacheName, BaseUtil.NatsConnectionWaitTimeout);
        }
    }

    private async Task RunScheduledRefreshAsync(CronExpression cron, CancellationToken stoppingToken)
    {
        DateTimeOffset occurrence = default;
        var failures = 0;
        var lostWrites = 0;

        while (cron.NextOccurrence(occurrence, Clock) is { } next)
        {
            var retryAt = failures == 0 ? next : Clock.GetUtcNow() + GetRetryDelay(failures);
            if (!await Clock.DelayUntilAsync(retryAt < next ? retryAt : next, stoppingToken))
            {
                continue;
            }

            if (retryAt >= next)
            {
                occurrence = next;
            }

            try
            {
                await RefreshAsync(retries: 0, throwOnFail: false, occurrence, stoppingToken);
                failures = lostWrites = 0;
            }
            catch (Exception ex) when (stoppingToken.IsCancellationRequested)
            {
                // Some clients, such as SqlClient, report cancellation with their own exception type.
                logger.LogDebug(ex, "[{CacheName}]::Cache refresh ended by shutdown", CacheName);
                return;
            }
            catch (Exception ex)
            {
                failures++;
                logger.LogError(ex, "[{CacheName}]::Error refreshing cache; failed attempts in a row: {CacheRefreshFailures}", CacheName, failures);

                lostWrites = ex is LostWritesException ? lostWrites + 1 : 0;
                if (lostWrites > MaxLostWriteRetries)
                {
                    // Each retry hydrates everything and the cause may be permanent, such as a full Redis.
                    failures = lostWrites = 0;
                }
            }
        }

        logger.LogError("[{CacheName}]::Scheduled refresh stopped: cron expression {Cron} has no future occurrence", CacheName, cron);
    }

    /// <summary>5s, 10s, 20s, ... up to about 5 minutes, plus up to 1s of jitter.</summary>
    private static TimeSpan GetRetryDelay(int failures)
    {
        return TimeSpan.FromSeconds(5 << Math.Min(failures - 1, 6)) + TimeSpan.FromMilliseconds(Random.Shared.Next(1000));
    }
}
