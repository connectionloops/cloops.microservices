using Microsoft.Extensions.Caching.Hybrid;

namespace cloops.microservices.sdk.Tests;

internal static class TagState
{
    /// <summary>
    /// Waits until HybridCache has finished its first read of a tag's state from L2. Until then every L1
    /// entry with that tag is a miss, and a missed entry is removed, so this looks at an entry of its own.
    /// </summary>
    public static async Task WaitForTagStateAsync(this HybridCache cache, string tag)
    {
        var l1Only = new HybridCacheEntryOptions
        {
            Flags = HybridCacheEntryFlags.DisableDistributedCache | HybridCacheEntryFlags.DisableUnderlyingData
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        do
        {
            await Task.Delay(1, timeout.Token);
            await cache.SetAsync("probe", "present", new HybridCacheEntryOptions { Flags = HybridCacheEntryFlags.DisableDistributedCache }, [tag], timeout.Token);
        }
        while (await cache.GetOrCreateAsync("probe", _ => ValueTask.FromResult(""), l1Only, [tag], timeout.Token) != "present");
    }
}
