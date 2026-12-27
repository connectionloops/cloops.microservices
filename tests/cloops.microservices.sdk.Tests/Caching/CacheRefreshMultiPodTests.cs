using System.Collections.Concurrent;
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Two pods against a real NATS lock, sharing one L2.</summary>
public class CacheRefreshMultiPodTests
{
    [NatsFact]
    public async Task PodsWithSkewedClocks_RefreshEachOccurrenceOnce()
    {
        await using var client = await NatsFactAttribute.ConnectAsync();
        var services = new ServiceCollection().AddLogging();
        services.AddDistributedMemoryCache();
        services.AddHybridCache();
        services.AddSingleton<ICloopsNatsClient>(client);
        await using var provider = services.BuildServiceProvider();

        var refreshed = new ConcurrentQueue<PodCache>();
        var onTime = await RunOneOccurrenceAsync();
        await RunOneOccurrenceAsync(); // reaches the same occurrence only after the first pod is done

        Assert.Same(onTime, Assert.Single(refreshed));

        async Task<PodCache> RunOneOccurrenceAsync()
        {
            var occurrence = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
            var clock = new EarlyTimerClock(occurrence.AddSeconds(-30)) { StopAt = occurrence.AddSeconds(30) };
            var pod = new PodCache(provider, refreshed, clock);
            await pod.StartAsync(default);
            await clock.Stopped.WaitAsync(TimeSpan.FromSeconds(10));
            await pod.StopAsync(default);
            return pod;
        }
    }

    [NatsFact]
    public async Task ManyPodsRefreshingAtOnce_NeverSurfaceLockContentionAsAnError()
    {
        await using var client = await NatsFactAttribute.ConnectAsync();
        var services = new ServiceCollection().AddLogging();
        services.AddHybridCache();
        services.AddSingleton<ICloopsNatsClient>(client);
        await using var provider = services.BuildServiceProvider();
        var refreshed = new ConcurrentQueue<PodCache>();
        var pods = Enumerable.Range(0, 20).Select(_ => new PodCache(provider, refreshed, TimeProvider.System)).ToList();

        var results = await Task.WhenAll(pods.Select(pod => Record.ExceptionAsync(() => pod.RefreshAllAsync(throwOnFail: true))));

        Assert.NotEmpty(refreshed);
        Assert.All(results.OfType<Exception>(), ex => Assert.Contains("another instance holds", ex.Message, StringComparison.Ordinal));
    }

    // Target frameworks are tested in parallel against one server, so each needs its own lock.
#if NET11_0_OR_GREATER
    private const string Name = "multi-pod-net11";
#else
    private const string Name = "multi-pod-net10";
#endif

    [CacheConfig(Name, "00:05:00", "01:00:00", RefreshCron = "* * * * *")]
    private sealed class PodCache : BaseCacheService<string>
    {
        private readonly ConcurrentQueue<PodCache> refreshed;

        public PodCache(IServiceProvider sp, ConcurrentQueue<PodCache> refreshed, TimeProvider clock) : base(sp)
        {
            this.refreshed = refreshed;
            Clock = clock;
        }

        protected override Task<string?> HydrateSingleAsync(string key, CancellationToken ct) => Task.FromResult<string?>(key);

        protected override Task<IReadOnlyDictionary<string, string>> HydrateAllAsync(CancellationToken ct)
        {
            refreshed.Enqueue(this);
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["a"] = "1" });
        }
    }
}
