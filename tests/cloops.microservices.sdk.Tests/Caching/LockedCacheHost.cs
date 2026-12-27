using CLOOPS.microservices;
using CLOOPS.NATS;
using CLOOPS.NATS.Locking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using NATS.Client.Core;

namespace cloops.microservices.sdk.Tests;

/// <summary>Builds caches whose refresh lock is served by a mocked NATS client.</summary>
internal static class LockedCacheHost
{
    internal static TestCacheService CreateService(
        out HydrationCounter hydrated,
        Exception? lockFailure,
        Action<string>? onAcquire = null,
        NatsConnectionState connectionState = NatsConnectionState.Open,
        ILoggerProvider? logs = null)
        => new(BuildProvider(out hydrated, lockFailure, onAcquire, connectionState, logs));

    internal static InvalidKeyCacheService CreateInvalidKeyService(
        out HydrationCounter hydrated,
        out List<string> acquiredKeys)
    {
        var keys = new List<string>();
        acquiredKeys = keys;
        return new InvalidKeyCacheService(BuildProvider(out hydrated, lockFailure: null, onAcquire: keys.Add));
    }

    private static ServiceProvider BuildProvider(
        out HydrationCounter hydrated,
        Exception? lockFailure,
        Action<string>? onAcquire = null,
        NatsConnectionState connectionState = NatsConnectionState.Open,
        ILoggerProvider? logs = null)
    {
        var connection = new Mock<INatsConnection>();
        connection.SetupGet(c => c.ConnectionState).Returns(connectionState);

        var natsClient = new Mock<ICloopsNatsClient>();
        natsClient.SetupGet(c => c.Connection).Returns(connection.Object);
        natsClient
            .Setup(c => c.AcquireDistributedLockAsync(
                It.IsAny<string>(),
                It.IsAny<TimeSpan?>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns((string key, TimeSpan? _, string? _, CancellationToken _) =>
            {
                onAcquire?.Invoke(key);
                return lockFailure != null
                    ? Task.FromException<DistributedLockHandle?>(lockFailure)
                    // A null handle means "another instance holds the lock"; returning it here keeps
                    // the happy path out of the real NATS KV store while still exercising the key.
                    : Task.FromResult<DistributedLockHandle?>(null);
            });

        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            if (logs != null)
            {
                logging.AddProvider(logs);
            }
        });
        services.AddHybridCache();
        services.AddSingleton(natsClient.Object);

        var counter = new HydrationCounter();
        services.AddSingleton(counter);
        hydrated = counter;

        return services.BuildServiceProvider();
    }

    internal sealed class HydrationCounter
    {
        private int count;

        public int Count => Volatile.Read(ref count);

        public void Increment() => Interlocked.Increment(ref count);
    }

    [CacheConfig("test-cache", "00:05:00", "01:00:00", RefreshOnStartup = true)]
    internal sealed class TestCacheService(IServiceProvider serviceProvider)
        : BaseCacheService<string>(serviceProvider)
    {
        private readonly HydrationCounter counter = serviceProvider.GetRequiredService<HydrationCounter>();

        protected override Task<string?> HydrateSingleAsync(string key, CancellationToken ct)
            => Task.FromResult<string?>(key);

        protected override Task<IReadOnlyDictionary<string, string>> HydrateAllAsync(CancellationToken ct)
        {
            counter.Increment();
            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                new Dictionary<string, string> { ["a"] = "1" });
        }
    }

    /// <summary>
    /// A cache name containing a space. <c>ValidateConfig</c> only rejects ':', so this is accepted
    /// at construction but yields the NATS-invalid lock key "cache-refresh.bad cache name".
    /// </summary>
    [CacheConfig("bad cache name", "00:05:00", "01:00:00", RefreshOnStartup = true)]
    internal sealed class InvalidKeyCacheService(IServiceProvider serviceProvider)
        : BaseCacheService<string>(serviceProvider)
    {
        private readonly HydrationCounter counter = serviceProvider.GetRequiredService<HydrationCounter>();

        protected override Task<string?> HydrateSingleAsync(string key, CancellationToken ct)
            => Task.FromResult<string?>(key);

        protected override Task<IReadOnlyDictionary<string, string>> HydrateAllAsync(CancellationToken ct)
        {
            counter.Increment();
            return Task.FromResult<IReadOnlyDictionary<string, string>>(
                new Dictionary<string, string> { ["a"] = "1" });
        }
    }
}
