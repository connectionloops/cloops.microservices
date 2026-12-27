using Xunit;
using static cloops.microservices.sdk.Tests.LockedCacheHost;

namespace cloops.microservices.sdk.Tests;

/// <summary>A cache name that yields a lock key NATS can never accept must not block refreshes or startup.</summary>
public class CacheRefreshInvalidLockKeyTests
{
    // ---------------------------------------------------------------------------------------
    // DETERMINISTIC key failure: the cache name yields a key NATS can never accept.
    // ValidateConfig only rejects ':' in a cache name, so a name containing a space still
    // produces an invalid lock key. A malformed key fails identically forever, so blocking
    // refresh permanently is pointless - degrade to an unlocked refresh and log loudly.
    // ---------------------------------------------------------------------------------------

    [Fact]
    public async Task RefreshAllAsync_WhenCacheNameYieldsAnInvalidLockKey_DegradesToAnUnlockedRefresh()
    {
        var service = CreateInvalidKeyService(out var hydrated, out var acquiredKeys);

        await service.RefreshAllAsync();

        Assert.Equal(1, hydrated.Count);
        // The invalid key is rejected before it ever reaches NATS.
        Assert.Empty(acquiredKeys);
    }

    [Fact]
    public async Task RefreshAllAsync_WhenCacheNameYieldsAnInvalidLockKey_AndThrowOnFail_Throws()
    {
        var service = CreateInvalidKeyService(out var hydrated, out _);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.RefreshAllAsync(throwOnFail: true));

        Assert.Contains("cache-refresh.bad cache name", ex.Message, StringComparison.Ordinal);
        Assert.Contains("' '", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, hydrated.Count);
    }

    [Fact]
    public async Task StartAsync_WhenCacheNameYieldsAnInvalidLockKey_DoesNotCrashHostStartup()
    {
        var service = CreateInvalidKeyService(out var hydrated, out _);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.Equal(1, hydrated.Count);
    }
}
