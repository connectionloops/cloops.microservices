using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Extensions.Caching.Distributed;

namespace CLOOPS.microservices;

/// <summary>
/// Redis cache that keeps outages visible to refreshes and harmless to L1. It counts failed writes,
/// which HybridCache swallows, and answers failed reads of HybridCache's tag state.
/// </summary>
internal sealed class RedisL2Cache(IBufferDistributedCache inner) : IBufferDistributedCache, IDisposable
{
    /// <summary>HybridCache keeps the time each tag was last invalidated under this prefix.</summary>
    private const string TagStatePrefix = "__MSFT_HCT__";

    private readonly long createdAt = DateTimeOffset.UtcNow.UtcTicks;
    private long failedWrites;

    internal long FailedWrites => Interlocked.Read(ref failedWrites);

    public async ValueTask SetAsync(string key, ReadOnlySequence<byte> value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        try
        {
            await inner.SetAsync(key, value, options, token).ConfigureAwait(false);
        }
        catch
        {
            Interlocked.Increment(ref failedWrites);
            throw;
        }
    }

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        => SetAsync(key, new ReadOnlySequence<byte>(value), options, token).AsTask();

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

    public void Set(string key, ReadOnlySequence<byte> value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

    public byte[]? Get(string key) => inner.Get(key);

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => inner.GetAsync(key, token);

    public bool TryGet(string key, IBufferWriter<byte> destination) => inner.TryGet(key, destination);

    public async ValueTask<bool> TryGetAsync(string key, IBufferWriter<byte> destination, CancellationToken token = default)
    {
        try
        {
            return await inner.TryGetAsync(key, destination, token).ConfigureAwait(false);
        }
        catch when (key.StartsWith(TagStatePrefix, StringComparison.Ordinal))
        {
            // Report "invalidated when this process started": older Redis entries may have been. On an
            // exception HybridCache uses the current time, which also discards the L1 entries it is writing.
            BinaryPrimitives.WriteInt64LittleEndian(destination.GetSpan(sizeof(long)), createdAt);
            destination.Advance(sizeof(long));
            return true;
        }
    }

    public void Refresh(string key) => inner.Refresh(key);

    public Task RefreshAsync(string key, CancellationToken token = default) => inner.RefreshAsync(key, token);

    public void Remove(string key) => inner.Remove(key);

    public Task RemoveAsync(string key, CancellationToken token = default) => inner.RemoveAsync(key, token);

    public void Dispose() => (inner as IDisposable)?.Dispose();
}
