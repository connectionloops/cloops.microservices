using Xunit;

namespace cloops.microservices.sdk.Tests;

public class CacheBulkWriteTests
{
    [Fact]
    public async Task RefreshAllAsync_WritesInParallel_WithinTheBound()
    {
        var store = new SlowHybridCache(_ => Task.Delay(5));
        var cache = TestCache.WithEntries(Enumerable.Range(0, 200).Select(i => $"k{i}"), store);

        await cache.RefreshAllAsync();

        Assert.InRange(store.PeakParallelWrites, 2, 16);
    }

    [Fact]
    public async Task RefreshAllAsync_WhenOneKeyIsInvalid_StillWritesTheRest()
    {
        var cache = TestCache.WithEntries(["bad:key", "a", "b"]);

        await cache.RefreshAllAsync();

        Assert.Equal("bulk-a", await cache.GetAsync("a"));
        Assert.Equal("bulk-b", await cache.GetAsync("b"));
    }

    [Fact]
    public async Task RefreshAllAsync_WhenOneKeyIsInvalid_AndThrowOnFail_ThrowsAfterWritingTheRest()
    {
        var cache = TestCache.WithEntries(["bad:key", "a"]);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => cache.RefreshAllAsync(throwOnFail: true));

        Assert.Contains("1 of 2", thrown.Message, StringComparison.Ordinal);
        Assert.Equal("bulk-a", await cache.GetAsync("a"));
    }
}
