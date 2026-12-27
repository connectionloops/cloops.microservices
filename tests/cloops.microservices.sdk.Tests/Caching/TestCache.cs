using CLOOPS.microservices;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;

namespace cloops.microservices.sdk.Tests;

/// <summary>An L1-only cache (no refresh lock) whose bulk hydration is a delegate.</summary>
[CacheConfig("test-cache", "00:05:00", RefreshCron = "0 0 * * * *")]
internal sealed class TestCache : BaseCacheService<string>
{
    public const string Missing = "hydrated-on-read";

    private readonly Func<TestCache, Task<Dictionary<string, string>>> hydrateAll;

    public TestCache(
        Func<TestCache, Task<Dictionary<string, string>>> hydrateAll, HybridCache? cache = null, TimeProvider? clock = null)
        : base(BuildProvider(cache))
    {
        this.hydrateAll = hydrateAll;
        Clock = clock ?? TimeProvider.System;
    }

    public static TestCache WithEntries(IEnumerable<string> keys, HybridCache? cache = null)
        => new(_ => Task.FromResult(keys.ToDictionary(key => key, key => $"bulk-{key}")), cache);

    protected override Task<string?> HydrateSingleAsync(string key, CancellationToken ct)
        => Task.FromResult<string?>(Missing);

    protected override async Task<IReadOnlyDictionary<string, string>> HydrateAllAsync(CancellationToken ct)
        => await hydrateAll(this);

    private static ServiceProvider BuildProvider(HybridCache? cache)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHybridCache();
        if (cache != null)
        {
            services.AddSingleton(cache);
        }

        return services.BuildServiceProvider();
    }
}
