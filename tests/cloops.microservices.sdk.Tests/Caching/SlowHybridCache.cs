using Microsoft.Extensions.Caching.Hybrid;

namespace cloops.microservices.sdk.Tests;

/// <summary>Records writes, and lets a test hook into each one, without storing anything.</summary>
internal sealed class SlowHybridCache(Func<string, Task> onSet) : HybridCache
{
    private int active;
    private int peak;

    public int PeakParallelWrites => peak;

    public List<string> Removed { get; } = [];

    public override async ValueTask SetAsync<T>(
        string key, T value, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
    {
        var now = Interlocked.Increment(ref active);
        for (var seen = peak; now > seen; seen = peak)
        {
            Interlocked.CompareExchange(ref peak, now, seen);
        }

        await onSet(key);
        Interlocked.Decrement(ref active);
    }

    public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        Removed.Add(key);
        return default;
    }

    public override ValueTask<T> GetOrCreateAsync<TState, T>(
        string key, TState state, Func<TState, CancellationToken, ValueTask<T>> factory, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
        => factory(state, cancellationToken);

    public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => default;
}
