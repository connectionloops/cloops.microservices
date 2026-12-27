using CLOOPS.microservices;
using NATS.Client.Core;
using NATS.Client.JetStream.Models;
using NATS.Client.KeyValueStore;
using Xunit;
using static cloops.microservices.sdk.Tests.LockedCacheHost;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Covers what happens when the distributed lock service itself fails (invalid key, missing KV
/// bucket, NATS error) during a bulk cache refresh. Before this fix the exception propagated out
/// of <c>RefreshAllAsync</c> through <c>StartAsync</c> and crashed host startup.
/// </summary>
public class CacheRefreshLockFailureTests
{
    // ---------------------------------------------------------------------------------------
    // TRANSIENT lock-service failure (NATS outage, missing bucket, timeout).
    // Correlated across the whole fleet, so the refresh is SKIPPED without hydrating: refreshing
    // unlocked here would turn a NATS outage into a thundering herd of full hydrations across
    // every pod on every cron tick.
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task RefreshAllAsync_WhenLockServiceThrows_SkipsTheRefreshWithoutHydrating()
    {
        var service = CreateService(out var hydrated, lockFailure: new NatsKVException("NATS is unreachable"));

        await service.RefreshAllAsync();

        Assert.Equal(0, hydrated.Count);
    }

    [Fact]
    public async Task RefreshAllAsync_WhenLockServiceThrows_AndThrowOnFail_StillThrows()
    {
        var failure = new NatsKVException("NATS is unreachable");
        var service = CreateService(out var hydrated, lockFailure: failure);

        var thrown = await Assert.ThrowsAsync<NatsKVException>(
            () => service.RefreshAllAsync(throwOnFail: true));

        Assert.Same(failure, thrown);
        Assert.Equal(0, hydrated.Count);
    }

    [Fact]
    public async Task StartAsync_WhenLockServiceThrows_DoesNotCrashHostStartup()
    {
        var service = CreateService(out var hydrated, lockFailure: new NatsKVException("NATS is unreachable"));

        // RefreshOnStartup is true on the test cache; this is the exact path that used to take the
        // whole host down. Startup now proceeds; entries hydrate on demand via the single-key
        // read-through path instead.
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(0, hydrated.Count);
    }

    [Fact]
    public async Task RefreshAllAsync_UsesADotSeparatedLockKey()
    {
        string? observedKey = null;
        var service = CreateService(
            out _,
            lockFailure: null,
            onAcquire: key => observedKey = key);

        await service.RefreshAllAsync();

        Assert.Equal("cache-refresh.test-cache", observedKey);
        Assert.True(NatsKvKey.IsValid(observedKey));
    }

    [Fact]
    public async Task RefreshAllAsync_WhenCancelled_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var service = CreateService(out _, lockFailure: new OperationCanceledException(cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.RefreshAllAsync(ct: cts.Token));
    }

    [Fact]
    public async Task StartAsync_StoppedWhileWaitingForNats_EndsWithoutATimeoutWarning()
    {
        using var stop = new CancellationTokenSource(20);
        using var logs = new WarningLog();
        var service = CreateService(
            out var hydrated, lockFailure: null, connectionState: NatsConnectionState.Connecting, logs: logs);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.StartAsync(stop.Token));

        Assert.Empty(logs.Messages);
        Assert.Equal(0, hydrated.Count);
    }

    /// <summary>cloops.nats 2.0.0 throws one of these when another pod creates the lock entry first.</summary>
    public static TheoryData<Exception> LostRaces => [new NatsKVCreateException(), new NatsKVWrongLastRevisionException(new ApiError { ErrCode = 10071 })];

    [Theory]
    [MemberData(nameof(LostRaces), DisableDiscoveryEnumeration = true)]
    public async Task RefreshAllAsync_WhenLosingTheRaceForTheLock_TreatsTheLockAsHeld(Exception lostRace)
    {
        var service = CreateService(out var hydrated, lockFailure: lostRace);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.RefreshAllAsync(throwOnFail: true));

        Assert.Contains("another instance holds the refresh lock", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(0, hydrated.Count);
    }

    [Theory]
    [MemberData(nameof(LostRaces), DisableDiscoveryEnumeration = true)]
    public async Task RefreshAllAsync_WhenLosingTheRaceForTheLock_UsesTheRetries(Exception lostRace)
    {
        var attempts = 0;
        var service = CreateService(out _, lockFailure: lostRace, onAcquire: _ => attempts++);

        await service.RefreshAllAsync(retries: 1);

        Assert.Equal(2, attempts);
    }
}
