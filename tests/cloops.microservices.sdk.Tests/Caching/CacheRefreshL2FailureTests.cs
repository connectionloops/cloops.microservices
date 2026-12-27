using System.Net;
using System.Net.Sockets;
using CLOOPS.microservices;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>HybridCache swallows failed Redis writes, so the refresh has to notice them itself.</summary>
public class CacheRefreshL2FailureTests
{
    [Fact]
    public async Task ExplicitRefresh_WhenRedisDropsTheWrites_ThrowsOnlyWithThrowOnFail()
    {
        await using var provider = WithUnreachableRedis();
        var cache = new L2Cache(provider);

        await cache.RefreshAllAsync();
        await provider.GetRequiredService<HybridCache>().WaitForTagStateAsync("l2-cache");
        var thrown = await Assert.ThrowsAsync<LostWritesException>(() => cache.RefreshAllAsync(throwOnFail: true));

        Assert.Contains("Redis", thrown.Message, StringComparison.Ordinal);
        Assert.Equal("bulk", await cache.GetAsync("a"));
    }

    [Fact]
    public async Task ScheduledRefresh_WhenRedisDropsTheWrites_IsRetriedBeforeTheNextOccurrence()
    {
        await using var provider = WithUnreachableRedis();
        var firstRun = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);
        var clock = new EarlyTimerClock(firstRun.AddMinutes(-1));
        var cache = new L2Cache(provider, clock);

        await cache.StartAsync(CancellationToken.None);
        await cache.SecondRefresh.Task.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.InRange((cache.Refreshes[1] - firstRun).TotalSeconds, 5, 6.1);
        await cache.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ScheduledRefresh_WhenRedisNeverAcceptsAWrite_StopsRetryingUntilTheNextOccurrence()
    {
        await using var provider = WithUnreachableRedis();
        var firstRun = new DateTimeOffset(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);
        var clock = new EarlyTimerClock(firstRun.AddMinutes(-1)) { StopAt = firstRun.AddMinutes(62) };
        var cache = new L2Cache(provider, clock);

        await cache.StartAsync(CancellationToken.None);
        await clock.Stopped.WaitAsync(TimeSpan.FromSeconds(30));
        await cache.StopAsync(CancellationToken.None);

        // One attempt and seven retries, then nothing until the next hourly occurrence starts over.
        Assert.Equal(8, cache.Refreshes.Count(at => at < firstRun.AddMinutes(59)));
        Assert.True(cache.Refreshes.Count(at => at >= firstRun.AddHours(1)) > 1);
    }

    [Fact]
    public async Task Marker_WhenItCannotBeWritten_Throws()
    {
        var l2 = new Mock<IDistributedCache>();
        l2.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<DistributedCacheEntryOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException());
        var marker = new CacheRefreshMarker(l2.Object, "c", TimeSpan.FromHours(1), NullLogger.Instance);

        await Assert.ThrowsAsync<LostWritesException>(() => marker.SetCompletedAsync(DateTimeOffset.UtcNow, CancellationToken.None));
    }

    /// <summary>A marker far ahead of this pod's clock means the clock moved, not that the work is done.</summary>
    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(30, true)]
    [InlineData(3600, false)]
    public async Task Marker_CountsAsCompleted_OnlyNearTheOccurrence(int markerAheadSeconds, bool completed)
    {
        var services = new ServiceCollection().AddDistributedMemoryCache();
        await using var provider = services.BuildServiceProvider();
        var marker = new CacheRefreshMarker(
            provider.GetRequiredService<IDistributedCache>(), "c", TimeSpan.FromHours(1), NullLogger.Instance);
        var occurrence = DateTimeOffset.UtcNow;

        await marker.SetCompletedAsync(occurrence.AddSeconds(markerAheadSeconds), CancellationToken.None);

        Assert.Equal(completed, await marker.IsCompletedAsync(occurrence, CancellationToken.None));
    }

    private static ServiceProvider WithUnreachableRedis()
    {
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var endpoint = closed.LocalEndpoint.ToString()!;
        closed.Stop();

        var services = new ServiceCollection().AddLogging();
        services.AddRedisL2(endpoint, "test:");
        services.AddHybridCache();
        return services.BuildServiceProvider();
    }

    // No NATS client is registered, so refreshes run without the lock.
    [CacheConfig("l2-cache", "00:05:00", "01:00:00", RefreshCron = "0 0 * * * *")]
    private sealed class L2Cache : BaseCacheService<string>
    {
        public L2Cache(IServiceProvider sp, TimeProvider? clock = null) : base(sp) => Clock = clock ?? TimeProvider.System;

        public List<DateTimeOffset> Refreshes { get; } = [];

        public TaskCompletionSource SecondRefresh { get; } = new();

        protected override Task<string?> HydrateSingleAsync(string key, CancellationToken ct) => Task.FromResult<string?>("single");

        protected override Task<IReadOnlyDictionary<string, string>> HydrateAllAsync(CancellationToken ct)
        {
            Refreshes.Add(Clock.GetUtcNow());
            if (Refreshes.Count == 2)
            {
                SecondRefresh.TrySetResult();
            }

            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["a"] = "bulk" });
        }
    }
}
