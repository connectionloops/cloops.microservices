using System.Buffers;
using System.Buffers.Binary;
using CLOOPS.microservices;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class RedisL2CacheTests
{
    /// <summary>
    /// HybridCache reads its tag state from L2 on first use. If that read throws while an entry is being
    /// written, HybridCache discards the entry from L1. That is what a Redis outage at startup looks like.
    /// </summary>
    [Fact]
    public async Task WhenTheTagStateReadFailsAfterAWrite_L1KeepsTheEntry()
    {
        var tagStateRead = new TaskCompletionSource<bool>();
        var l2 = new Mock<IBufferDistributedCache>();
        l2.Setup(c => c.TryGetAsync(It.IsAny<string>(), It.IsAny<IBufferWriter<byte>>(), It.IsAny<CancellationToken>()))
            .Returns(new ValueTask<bool>(tagStateRead.Task));
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IDistributedCache>(new RedisL2Cache(l2.Object));
        services.AddHybridCache();
        await using var provider = services.BuildServiceProvider();
        var cache = provider.GetRequiredService<HybridCache>();

        await cache.SetAsync("key", "written", tags: ["tag"]);
        tagStateRead.SetException(new TimeoutException());
        await cache.WaitForTagStateAsync("tag");

        Assert.Equal("written", await cache.GetOrCreateAsync(
            "key", _ => ValueTask.FromResult("hydrated"), new HybridCacheEntryOptions { Flags = HybridCacheEntryFlags.DisableDistributedCache }));
    }

    /// <summary>Entries from before this process started may have been invalidated without us knowing.</summary>
    [Fact]
    public async Task WhenTheTagStateReadFails_TagsCountAsInvalidatedWhenTheProcessStarted()
    {
        var l2 = new Mock<IBufferDistributedCache>();
        l2.Setup(c => c.TryGetAsync(It.IsAny<string>(), It.IsAny<IBufferWriter<byte>>(), It.IsAny<CancellationToken>()))
            .Throws(new TimeoutException());
        var before = DateTimeOffset.UtcNow.UtcTicks;
        var cache = new RedisL2Cache(l2.Object);
        var after = DateTimeOffset.UtcNow.UtcTicks;
        var state = new ArrayBufferWriter<byte>();

        Assert.True(await cache.TryGetAsync("__MSFT_HCT__tag", state));

        Assert.InRange(BinaryPrimitives.ReadInt64LittleEndian(state.WrittenSpan), before, after);
        await Assert.ThrowsAsync<TimeoutException>(async () => await cache.TryGetAsync("patients:1", state));
    }
}
