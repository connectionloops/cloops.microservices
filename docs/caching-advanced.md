# Advanced Caching

Read [Caching](./caching.md) first. This page covers refreshing a whole cache, what happens with several pods, and tuning.

## Refresh on a schedule

By default a value is loaded when somebody asks for it. For small, heavily read datasets you can also load everything regularly, so readers rarely wait. Override `HydrateAllAsync` and set `RefreshCron`:

```csharp
using CLOOPS.microservices;
using YourApp.Models;
using YourApp.Services;

namespace YourApp.Cache;

[CacheConfig(
    name: "products",
    l1Ttl: "00:05:00",
    l2Ttl: "01:00:00",
    RefreshCron = "0 */15 * * * *")] // every 15 minutes
public sealed class ProductCache(IServiceProvider services, ProductRepository products)
    : BaseCacheService<Product>(services)
{
    protected override Task<Product?> HydrateSingleAsync(string key, CancellationToken ct) =>
        products.FindAsync(key, ct);

    protected override async Task<IReadOnlyDictionary<string, Product>> HydrateAllAsync(CancellationToken ct) =>
        (await products.ListAsync(ct)).ToDictionary(product => product.Id);
}
```

The cron expression has five fields, or six with seconds first, and uses the pod's local time zone.

**Choose `l1Ttl` < refresh interval < `l2Ttl`.** A short L1 lets the other pods pick up refreshed values; a long L2 survives a missed refresh.

### Refresh from code

```csharp
await products.RefreshAllAsync(retries: 3, throwOnFail: true, ct);
```

| Parameter | Default | Meaning |
| --- | --- | --- |
| `retries` | `0` | Extra attempts when another pod is refreshing. Each waits 5 to 6 seconds first |
| `throwOnFail` | `false` | Throw if the refresh was skipped or incomplete, instead of logging it |

An exception from your `HydrateAllAsync` always reaches the caller, whatever `throwOnFail` is. Without `HydrateAllAsync` the call throws `InvalidOperationException`.

### Refresh on startup

`RefreshOnStartup = true` loads the cache before the app accepts traffic. Use it only for small datasets where the first requests cannot wait.

- Startup waits for the load. REST is not listening yet, so Kubernetes sends no traffic to the pod.
- If `HydrateAllAsync` throws, the app does not start.
- The SDK first waits up to 60 seconds for NATS, which it needs for the lock.
- If another pod is refreshing, this one skips it and starts.

> In a rolling restart each new pod can run a full load, one after the other. Without NATS, or for L1-only caches, every pod always does. Usually you don't need this setting: a restarted pod finds the values in Redis.

## What a refresh changes

A refresh overwrites entries one by one, up to 16 at a time. Readers always see the old or the new value, never a gap.

- **Entries that are gone from the source stay** until their TTL ends. If that matters, call `RemoveAsync` when the row is deleted, or shorten `l2Ttl`.
- **An invalid entry is skipped**, for example one with `:` in its key. The others are written, and the refresh counts as failed.
- **Changes made on this pod during the refresh win.** `HydrateAllAsync` returns a snapshot that may be seconds old, so the refresh does not overwrite a key you passed to `SetAsync` or `RemoveAsync` meanwhile.
- **Changes made on another pod can be overwritten** with that older snapshot, until the next refresh, change or expiry. The same goes for a value that `GetAsync` loaded during the refresh. If that is unacceptable, don't refresh this cache in bulk.

The SDK does not clear the cache before a refresh. That would send every reader to the source at once.

## One pod refreshes for all

With `EnableL2 = true`, a refresh writes to Redis for everybody, so pods take a [distributed lock](./distributed-locks.md) named `cache-refresh.{name}` first. This needs NATS and the [`locks` bucket](./distributed-locks.md#setup). The pod also records the finished run in Redis, so a pod whose clock is slightly behind does not repeat it.

The refreshing pod updates Redis and its own L1. Other pods see the new values when their L1 copies expire.

An L1-only cache takes no lock: every pod refreshes its own memory.

> Without Redis, use an L1-only cache. With `EnableL2 = true` the lock is still taken, so only the pod that wins it gets fresh values.

This saves work but does not guarantee a single run. A refresh can run twice if Redis cannot store the record, if clocks differ by more than a minute, or if the lock is lost. Startup and explicit refreshes ignore the record.

## When a refresh fails

| Failure | What happens |
| --- | --- |
| `HydrateAllAsync` throws, or some values did not reach Redis | The scheduled refresh is retried after about 5, 10, 20 seconds and so on, up to about 5 minutes. A cron occurrence is never skipped because of this |
| Redis still rejects values after 7 retries, about 10 minutes | Waits for the next cron occurrence. The cause may be permanent, such as a full Redis |
| Some entries are invalid | Logs an error and continues. No retry |
| Another pod holds the lock | Skipped. This is normal, and logged at `Debug` |
| NATS is down or the `locks` bucket is missing | Logs an error and skips until the next occurrence. Refreshing without a lock would send every pod to the source at once |
| The cache name is not a valid [lock key](./distributed-locks.md#lock-key-rules), such as one with a space | Logs an error and refreshes without a lock on every pod. Rename the cache |
| NATS is not configured | Logs a warning and refreshes without a lock |

Startup and explicit refreshes are not retried. With `throwOnFail: true` every row above throws, except the last. Lost Redis writes and skipped refreshes surface as `InvalidOperationException`.

Failed Redis writes are counted per pod, not per cache. One cache that Redis always rejects can therefore also make caches that refresh at the same time retry. If large values time out, raise `syncTimeout` in the connection string.

## Per-call options

Pass `CacheGetOptions` when some entries of one cache should expire sooner or later than the rest:

```csharp
var options = new CacheGetOptions { L1Ttl = TimeSpan.FromSeconds(15), L2Ttl = TimeSpan.FromMinutes(1) };
var product = await products.GetAsync(productId, options, ct);
```

A property you leave out keeps the cache's default. A useful case is a polling loop that asks "does this ID exist yet?" and must not cache the "no" for long.

**The options only apply when this call loads the value from the source.** If the entry is already cached, it is returned and keeps its old expiry. So when callers use different times for the same key, the first one wins. If you know the value changed, use `RemoveAsync`.

## Make L1 hits cheap

`HybridCache` keeps mutable types in serialized form, so callers cannot change each other's copy. Every L1 hit then builds a new object: about 39 µs for a typical one, against 0.06 µs for a shared instance.

If nobody modifies cached values, say so:

```csharp
using System.ComponentModel;

namespace YourApp.Models;

[ImmutableObject(true)]
public sealed record Product(string Id, string Name, decimal Price);
```

You need both `sealed` and the attribute. All callers then share one instance, so nothing in it may be modified, including nested lists. Arrays and collections such as `List<T>` cannot carry the attribute; wrap them in a sealed type that does. Strings and plain value types are already shared.

An L2 hit always costs a network call and deserialization. For large values that dominates, which is a reason not to make `l1Ttl` very short.

## Key structure

| What | Format | Example |
| --- | --- | --- |
| Cache key | `{name}:{key}` | `customers:42` |
| Key in Redis | `{REDIS_INSTANCE_NAME}{name}:{key}` | `orders:customers:42` |
| Refresh record in Redis | `{REDIS_INSTANCE_NAME}{name}::last-refresh` | `orders:products::last-refresh` |
| Refresh lock in NATS | `cache-refresh.{name}` | `cache-refresh.products` |

The lock uses `.` because [NATS keys may not contain `:`](./distributed-locks.md#lock-key-rules). So keep cache names to letters, digits and `-`, `_`, `=`, `/`, `.`.

Every entry also has a `HybridCache` tag equal to the cache name. The SDK does not use it itself. You can invalidate a whole cache with `HybridCache.RemoveByTagAsync(name)`, but other pods keep their L1 copies, and [every reader then goes to the source](#what-a-refresh-changes).

### Starting while Redis is down

`HybridCache` stores in Redis when each tag was last invalidated. A pod that starts during an outage cannot read that:

- It ignores everything written to Redis before it started and loads those keys from the source.
- For up to 4 seconds, while the first attempt to read the state runs, reads miss L1 too.
- If only that first read fails, for example in a short blip, an entry invalidated by tag after the pod started can still be served by this pod until its TTL ends.

## Lifecycle

A cache is also a hosted service: `StartAsync` runs the startup refresh and starts the schedule, `StopAsync` stops it and cancels a running refresh. The host calls both. See [startup and shutdown order](./lifecycle.md).

If your cache holds something to clean up, override `Dispose(bool disposing)` and call `base.Dispose(disposing)`.

---

[Back to documentation index](./README.md)
