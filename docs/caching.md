# Caching

A cache service keeps values in memory, and optionally in Redis, so you don't load them from the database or another service on every call. You write how to load a value; the SDK does the lookup, expiry, refresh and registration.

Use it for data that is read much more often than it changes, and where being a few minutes behind is acceptable. Don't use it for data that must always be current, such as an account balance.

| Level | Where | Shared between pods |
| --- | --- | --- |
| L1 | Memory of the pod | No |
| L2 | Redis, optional | Yes |

A read tries L1, then L2, then your own code. It builds on .NET's `HybridCache`. For refresh on a schedule, tuning and internals, see [Advanced caching](./caching-advanced.md).

## Turn it on

L1 needs no settings. To add Redis, set `REDIS_CONNECTION_STRING`. Services that share a Redis don't collide, because every key starts with `REDIS_INSTANCE_NAME`, by default your assembly name. See [settings](./config.md#caching).

## Your first cache

Put the class in a namespace that ends with `.Cache`, inherit from `BaseCacheService<TValue>` and add `[CacheConfig]`:

```csharp
using CLOOPS.microservices;
using YourApp.Services;

namespace YourApp.Cache;

public interface ICustomerCache
{
    Task<Customer?> GetAsync(string customerId, CancellationToken ct = default);
}

[CacheConfig(name: "customers", l1Ttl: "00:05:00", l2Ttl: "01:00:00")]
public sealed class CustomerCache(IServiceProvider services, CustomerRepository customers)
    : BaseCacheService<Customer>(services), ICustomerCache
{
    // Runs when neither L1 nor L2 has the value.
    protected override Task<Customer?> HydrateSingleAsync(string key, CancellationToken ct) =>
        customers.FindAsync(key, ct); // null when the customer does not exist
}
```

Then inject and use it:

```csharp
using YourApp.Cache;

namespace YourApp.Services;

public sealed class GreetingService(ICustomerCache customers)
{
    public async Task<string> GreetAsync(string customerId, CancellationToken ct)
    {
        var customer = await customers.GetAsync(customerId, ct);
        return customer is null ? "Hello, stranger" : $"Hello, {customer.Name}";
    }
}
```

The SDK registers the class as a singleton, plus an interface from the same namespace if there is one ([how it is chosen](./di.md)). The interface is optional, but it lets unit tests replace the cache with a fake.

## Reading and writing

| Method | What it does |
| --- | --- |
| `GetAsync(key, ct)` | Reads L1, then L2, then `HydrateSingleAsync`, and stores the result. Returns `null` if the source has no value |
| `GetAsync(key, options, ct)` | The same, with other expiry times for this value. See [per-call options](./caching-advanced.md#per-call-options) |
| `GetRequiredAsync(key, ct)` | The same, but throws `KeyNotFoundException` instead of returning `null` |
| `SetAsync(key, value, ct)` | Stores a value in L1 and L2 |
| `RemoveAsync(key, ct)` | Removes a value from this pod's L1 and from L2 |
| `RefreshAllAsync(retries, throwOnFail, ct)` | Loads everything with `HydrateAllAsync`. See [refreshing](./caching-advanced.md#refresh-on-a-schedule) |
| `CacheName` | The `name` from `[CacheConfig]` |

A key cannot be empty or contain `:`; that throws `ArgumentException`. Keys, with the cache name in front, can be up to 1024 characters. Longer ones log an error and are never cached.

If several callers in a pod ask for the same missing key, `HydrateSingleAsync` runs once and all of them get its result.

### When the source has no value

Return `null` from `HydrateSingleAsync`. The absence is cached like any other value, so repeated lookups don't reach the source.

Throw only when loading failed, for example because the database is down. The exception goes to the caller and nothing is cached, so the next read tries again.

With a plain value type such as `decimal`, "missing" looks the same as `0`, and `GetRequiredAsync` never throws. Use `BaseCacheService<decimal?>` if you need to tell them apart.

### When the source changes

Call `RemoveAsync` or `SetAsync` after you change the data. This pod and Redis are up to date at once. **Other pods keep serving their L1 copy until `l1Ttl` ends**, so choose an `l1Ttl` you can live with.

## Settings of a cache

`[CacheConfig]` is required. Times are `TimeSpan` strings: `"00:05:00"` is 5 minutes.

| Property | Default | Meaning |
| --- | --- | --- |
| `name` | Required | Unique in the app, no `:`. Part of the key, the lock name and the metrics |
| `l1Ttl` | Required | How long a pod keeps a value in memory |
| `l2Ttl` | None | How long Redis keeps a value. Leave it out for an L1-only cache |
| `EnableL2` | `true`, or `false` without `l2Ttl` | `false` never uses Redis, even if it is configured |
| `RefreshCron` | None | Reloads the whole cache on a [schedule](./caching-advanced.md#refresh-on-a-schedule) |
| `RefreshOnStartup` | `false` | Loads the whole cache [before the app starts](./caching-advanced.md#refresh-on-startup) |

The read-only `UseDistributedRefreshLock` always equals `EnableL2`: caches in Redis are refreshed by [one pod at a time](./caching-advanced.md#one-pod-refreshes-for-all).

### L1-only caches

Leave out `l2Ttl` when values are cheap to load, differ per pod, or when you have no Redis:

```csharp
[CacheConfig(name: "exchange-rates", l1Ttl: "00:05:00")]
public sealed class ExchangeRateCache(IServiceProvider services, RateClient rates)
    : BaseCacheService<ExchangeRate>(services)
{
    protected override Task<ExchangeRate?> HydrateSingleAsync(string key, CancellationToken ct) =>
        rates.GetAsync(key, ct);
}
```

## Limits

- **Large values stay out of Redis.** A value above 1 MiB when serialized logs `Cache MaximumPayloadBytes (1048576) exceeded` and is kept in L1 only. Raise the limit in `Program.cs`:

  ```csharp
  using CLOOPS.microservices;
  using Microsoft.Extensions.Caching.Hybrid;
  using Microsoft.Extensions.DependencyInjection;

  var app = new App();
  app.builder.Services.Configure<HybridCacheOptions>(o => o.MaximumPayloadBytes = 8 * 1024 * 1024);
  await app.RunAsync();
  ```

- **L1 has no size limit.** Entries only leave when they expire, so many large values with a long `l1Ttl` use a lot of memory.
- **Values are stored as JSON** (`System.Text.Json`), so they must survive being written and read back.
- **Mutable types are copied on every L1 hit.** [Marking them immutable](./caching-advanced.md#make-l1-hits-cheap) avoids that.

## When Redis is down

Caches keep working. Reads that miss L1 go to `HydrateSingleAsync`, so the source must be able to take that load. Redis is used again as soon as it returns.

| Call | While Redis is unreachable |
| --- | --- |
| `GetAsync` | Uses L1, then the source |
| `SetAsync` | Updates L1 and logs the Redis failure. Redis may later serve the older value, until its TTL ends or the next refresh |
| `RemoveAsync` | Throws, because the copy in Redis is still there |
| Refresh | Updates L1 and [tries again](./caching-advanced.md#when-a-refresh-fails) |

A stopped Redis adds about a millisecond to a miss. If it accepts connections but does not answer, a call can take about 2 seconds until the client disconnects.

`/readyz` reports `"degraded": "redis not ready"`, but the pod [stays in rotation](./rest.md#readiness).

To fail fast, the SDK changes some StackExchange.Redis defaults. You can set all but the first in the connection string:

| Setting | SDK | StackExchange.Redis |
| --- | --- | --- |
| Commands while disconnected | Fail at once | Wait until the timeout |
| `syncTimeout`, `asyncTimeout` | 1000 ms | 5000 ms |
| `connectTimeout` | 1000 ms | 5000 ms |
| `abortConnect` | `false`: start without Redis and keep reconnecting | `true` |

What happens to a pod that starts during an outage is described under [invalidation state](./caching-advanced.md#starting-while-redis-is-down).

## Watch it

[Metrics](./metrics.md#cache-metrics) are labelled with the cache name. Watch the hit ratio, `1 - misses / requests`, and alert on `cache_refresh_failures_total`.

At startup the log shows whether Redis is used, `Configured HybridCache with Redis L2 cache` or `with L1 memory cache only`, and one `Registered cache service` line per cache. Later lines start with `[cache-name]::`. Details of refreshes are logged at [`Debug`](./logging.md#log-levels).

## Troubleshooting

| Problem | Cause and fix |
| --- | --- |
| `Unable to resolve service` for your cache | It was not registered. The namespace must end with `.Cache`, and the class must not be abstract, generic or nested. An interface must be in the same namespace |
| Startup: `missing the required [CacheConfig(...)] attribute` | Add the attribute. Every class in a `.Cache` namespace that inherits `BaseCacheService` needs it |
| Startup: `Cache name collision` | Two caches have the same `name`. Upper and lower case count as the same |
| Startup: `must override HydrateAllAsync` | `RefreshCron` and `RefreshOnStartup` need [`HydrateAllAsync`](./caching-advanced.md#refresh-on-a-schedule) |
| `Cache key cannot contain ':'` | Use another separator, such as `.` or `-` |
| Some pods return old values | They still have an L1 copy. Shorten `l1Ttl` |
| Removed rows are still returned | A refresh [does not remove entries](./caching-advanced.md#what-a-refresh-changes). Call `RemoveAsync` |
| Every read reaches the database | Is `HydrateSingleAsync` throwing for missing values, or is the key too long? |
| The cache is never refreshed | Look for `Could not acquire the cache refresh lock`: the [`locks` bucket](./distributed-locks.md#setup) is missing or NATS is down |

---

[Back to documentation index](./README.md)
