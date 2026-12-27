using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>A bulk refresh must not bring back values that callers changed after hydration started.</summary>
public class CacheRefreshOverwriteTests
{
    private static readonly Dictionary<string, string> Snapshot = new() { ["set"] = "old", ["removed"] = "old", ["same"] = "old" };

    [Fact]
    public async Task ValuesChangedDuringHydration_AreNotOverwritten()
    {
        var cache = new TestCache(async self =>
        {
            await self.SetAsync("set", "newer");
            await self.RemoveAsync("removed");
            return Snapshot;
        });

        await cache.RefreshAllAsync();

        Assert.Equal("newer", await cache.GetAsync("set"));
        Assert.Equal(TestCache.Missing, await cache.GetAsync("removed"));
        Assert.Equal("old", await cache.GetAsync("same"));
    }

    [Fact]
    public async Task ValueChangedWhileItsOldValueIsBeingWritten_IsDropped()
    {
        TestCache? cache = null;
        var nested = false;
        var store = new SlowHybridCache(async _ =>
        {
            if (!nested)
            {
                nested = true;
                await cache!.SetAsync("set", "newer");
            }
        });
        cache = new TestCache(_ => Task.FromResult(new Dictionary<string, string> { ["set"] = "old" }), store);

        await cache.RefreshAllAsync();

        Assert.Equal(["test-cache:set"], store.Removed);
    }

    /// <summary>Each refresh tracks changes for itself, so two on one pod must take turns.</summary>
    [Fact]
    public async Task ValuesChangedDuringHydration_AreNotOverwritten_WhenAnotherRefreshStartsMeanwhile()
    {
        var release = new TaskCompletionSource();
        var hydrations = 0;
        var cache = new TestCache(async _ =>
        {
            if (Interlocked.Increment(ref hydrations) > 1)
            {
                return [];
            }

            await release.Task;
            return Snapshot;
        });

        var first = cache.RefreshAllAsync();
        var second = cache.RefreshAllAsync();
        Assert.Equal(1, hydrations);
        await cache.SetAsync("set", "newer");
        release.SetResult();
        await Task.WhenAll(first, second);

        Assert.Equal("newer", await cache.GetAsync("set"));
        Assert.Equal(2, hydrations);
    }

    [Fact]
    public async Task TheNextRefresh_WritesTheKeyAgain()
    {
        var first = true;
        var cache = new TestCache(async self =>
        {
            if (first)
            {
                first = false;
                await self.SetAsync("set", "newer");
            }

            return Snapshot;
        });

        await cache.RefreshAllAsync();
        await cache.RefreshAllAsync();

        Assert.Equal("old", await cache.GetAsync("set"));
    }
}
