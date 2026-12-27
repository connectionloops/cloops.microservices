using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class CacheMetricsTests
{
    [Fact]
    public async Task ReadsAndRefreshes_AreRecordedOnAppMetrics_TaggedByCacheNameOnly()
    {
        var totals = new ConcurrentDictionary<string, double>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, self) =>
            {
                if (instrument.Meter.Name == "AppMetrics") self.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((i, value, tags, _) => Add(i, value, tags));
        listener.SetMeasurementEventCallback<int>((i, value, tags, _) => Add(i, value, tags));
        listener.SetMeasurementEventCallback<double>((i, _, tags, _) => Add(i, 1, tags));
        listener.Start();

        var services = new ServiceCollection().AddLogging();
        services.AddHybridCache();
        var cache = new MeteredCache(services.BuildServiceProvider());
        await cache.GetAsync("x");
        await cache.GetAsync("x");
        await cache.GetAsync("x");
        await cache.RefreshAllAsync();
        cache.Fail = true;
        await Assert.ThrowsAsync<TimeoutException>(() => cache.RefreshAllAsync());

        Assert.Equal(3, totals["cache_requests_total"]);
        Assert.Equal(1, totals["cache_misses_total"]);
        Assert.Equal(1, totals["cache_refresh"]);
        Assert.Equal(2, totals["cache_refresh_entries"]);
        Assert.Equal(1, totals["cache_refresh_failures_total"]);

        void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            // Other tests run in parallel and share the meter.
            if (tags.Length == 1 && tags[0].Key == "cache" && Equals(tags[0].Value, "metered-cache"))
            {
                totals.AddOrUpdate(instrument.Name, value, (_, total) => total + value);
            }
        }
    }

    [CacheConfig("metered-cache", "00:05:00")]
    private sealed class MeteredCache(IServiceProvider sp) : BaseCacheService<string>(sp)
    {
        public bool Fail { get; set; }

        protected override Task<string?> HydrateSingleAsync(string key, CancellationToken ct) => Task.FromResult<string?>("v");

        protected override Task<IReadOnlyDictionary<string, string>> HydrateAllAsync(CancellationToken ct)
            => Fail
                ? throw new TimeoutException()
                : Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" });
    }
}
