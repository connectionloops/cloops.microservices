# NATS KV

NATS KV stores small values under a key, inside the NATS you already have. Use it for shared state that you look up by exact key: session data, counters, small settings, progress of a job. It can also stop two pods from overwriting each other, and tell you when a value changes.

| You need | Use |
| --- | --- |
| Small values by exact key, up to a few KB | NATS KV |
| Relations, queries, several writes in one transaction | [SQL](./db.md) |
| Search or filters | [Manticore](./manticore.md) |
| Files and large values | [MinIO](./min-io.md) |
| Money movements | [TigerBeetle](./tigerbeetle.md) |
| Faster reads of data that lives elsewhere | [Caching](./caching.md) |
| Only one pod doing a job | [Distributed locks](./distributed-locks.md) |

## Turn it on

KV needs `NATS_URL` and a NATS server with JetStream. There is no SDK setting. Values live in a **bucket**, which you create once.

Create it on the command line or in your deployment:

```bash
nats kv add sessions --history=1 --ttl=24h
```

or from code, which is safe to repeat on every start:

```csharp
await nats.CreateKVContext().CreateOrUpdateStoreAsync(
    new NatsKVConfig("sessions") { MaxAge = TimeSpan.FromHours(24) }, ct);
```

`CreateStoreAsync` also accepts an existing bucket, but throws if its settings differ.

| `NatsKVConfig` | Default | Meaning |
| --- | --- | --- |
| `Bucket` | Required | Letters, digits, `_` and `-`. **No dots** |
| `History` | 1 | Old values kept per key, up to 64 |
| `MaxAge` | No limit | Entries expire this long after they were written |
| `LimitMarkerTTL` | Off | Allows [expiry per key](#expiry). How long the marker of an expired key is kept |
| `MaxValueSize` | No limit | Largest value in bytes. Headers count too, so leave some room |
| `MaxBytes` | No limit | Largest size of the bucket |
| `NumberOfReplicas` | 1 | Copies in a NATS cluster. Use 3 in production clusters |
| `Storage` | File | File or memory |

## Your first bucket

Inject `ICloopsNatsClient` and open the bucket from `CreateKVContext()`:

```csharp
namespace YourApp.Models;

public sealed record Session(string UserId, DateTimeOffset LastSeen);
```

```csharp
using CLOOPS.NATS;
using NATS.Client.KeyValueStore;
using YourApp.Models;

namespace YourApp.Services;

public sealed class SessionStore(ICloopsNatsClient nats)
{
    private readonly INatsKVContext kv = nats.CreateKVContext();

    public async Task SaveAsync(string sessionId, Session session, CancellationToken ct)
    {
        var sessions = await kv.GetStoreAsync("sessions", ct);
        await sessions.PutAsync($"session.{sessionId}", session, cancellationToken: ct);
    }

    public async Task<Session?> FindAsync(string sessionId, CancellationToken ct)
    {
        var sessions = await kv.GetStoreAsync("sessions", ct);
        var entry = await sessions.TryGetEntryAsync<Session>($"session.{sessionId}", cancellationToken: ct);
        return entry.Success ? entry.Value.Value : null;
    }
}
```

`GetStoreAsync` asks the server for the bucket each time. On a hot path, keep the store it returns: it can be reused and shared.

Values are stored as JSON, with the same serializer as your NATS messages, so `long` numbers are written as strings. `byte[]` is written as base64 JSON but read back as raw bytes, so it does not round-trip: wrap it in a record.

## Operations

| Method | What it does |
| --- | --- |
| `GetEntryAsync<T>(key)` | Reads the value with its `Revision` and `Created` time |
| `PutAsync(key, value)` | Writes, whatever is there. Last writer wins |
| `CreateAsync(key, value)` | Writes only if the key does not exist or was deleted |
| `UpdateAsync(key, value, revision)` | Writes only if nobody changed the key since `revision` |
| `DeleteAsync(key)` | Deletes the value, keeps the history |
| `PurgeAsync(key)` | Deletes the value and its history |
| `GetKeysAsync()` | Lists all keys. Reads the whole bucket's keys, so not for hot paths |
| `HistoryAsync<T>(key)` | Lists the kept versions of a key |
| `WatchAsync<T>(...)` | [Reports changes](#watch-for-changes) |

The writes return the new revision.

### Missing keys and errors

Each method above that reads or changes one key has a `Try` version, such as `TryGetEntryAsync`. It returns a result with `Success`, `Value` and `Error` instead of throwing. Use it when a missing key or a lost race is normal.

| Exception, or `Error` | Meaning |
| --- | --- |
| `NatsKVKeyNotFoundException` | The key never existed, or has expired |
| `NatsKVKeyDeletedException` | The key was deleted |
| `NatsKVCreateException` | `CreateAsync`: the key already exists |
| `NatsKVWrongLastRevisionException` | `UpdateAsync`: somebody else wrote first |
| `NatsKVException`: `Key contains invalid characters` | See [key rules](#key-rules) |
| `NatsJSApiException`: `stream not found` | The bucket does not exist |
| `NatsJSApiException`: `message size exceeds maximum allowed` | The value is above `MaxValueSize` |

A `Try` method can also return other errors, such as a timeout. Check `Error` before you treat a failure as "not found".

## Change a value safely

With `PutAsync`, two pods that read, change and write the same key can lose one of the changes. `UpdateAsync` prevents that: it only writes if the revision you read is still the latest. If not, read again and retry.

For example, a counter that never gives out the same number twice:

```csharp
using CLOOPS.NATS;
using NATS.Client.KeyValueStore;

namespace YourApp.Services;

public sealed class InvoiceNumbers(ICloopsNatsClient nats)
{
    private const string Key = "invoice.seq";

    public async Task<long> NextAsync(CancellationToken ct)
    {
        var sequences = await nats.CreateKVContext().GetStoreAsync("sequences", ct);
        await sequences.TryCreateAsync(Key, 0L, cancellationToken: ct); // does nothing if it exists

        while (true)
        {
            var current = await sequences.GetEntryAsync<long>(Key, cancellationToken: ct);
            var next = current.Value + 1;
            var result = await sequences.TryUpdateAsync(Key, next, current.Revision, cancellationToken: ct);
            if (result.Success)
            {
                return next;
            }

            if (result.Error is not NatsKVWrongLastRevisionException)
            {
                throw result.Error;
            }
        }
    }
}
```

A number is lost if the caller fails after getting it. The bucket must not have a `MaxAge`, or the counter starts again. If you only need unique, sortable IDs, use [Snowflake IDs](./snowflake-id.md), which need no shared counter.

## Expiry

- **Whole bucket:** set `MaxAge`. Each write starts the time again.
- **One key:** set `LimitMarkerTTL` on the bucket (NATS server 2.11 or later) and pass a time to `CreateAsync`:

```csharp
var kv = nats.CreateKVContext();
var tokens = await kv.CreateOrUpdateStoreAsync(
    new NatsKVConfig("tokens") { LimitMarkerTTL = TimeSpan.FromMinutes(1) }, ct);
await tokens.CreateAsync("reset.42", "abc", TimeSpan.FromMinutes(15), cancellationToken: ct);
```

Without `LimitMarkerTTL` this throws `This store does not support TTL`. `PutAsync` and `UpdateAsync` cannot set a time.

Expiry is not exact: an expired key can stay readable for a few seconds. If that matters, store the end time in the value and check it.

## Watch for changes

`WatchAsync` first reports the current value, then every change, until you cancel it:

```csharp
var settings = await nats.CreateKVContext().GetStoreAsync("settings", ct);
await foreach (var entry in settings.WatchAsync<string>("orders.>", cancellationToken: ct))
{
    if (entry.Operation == NatsKVOperation.Put)
    {
        logger.LogInformation("{Key} is now {Value}", entry.Key, entry.Value);
    }
    else
    {
        logger.LogInformation("{Key} was removed", entry.Key);
    }
}
```

The key can contain wildcards: `*` for one part, `>` for the rest. Leave it out to watch the whole bucket. Run the loop in a [background service](./background-processing.md). With `NatsKVWatchOpts` you can skip current values (`UpdatesOnly`) or deletes (`IgnoreDeletes`).

## Key rules

> **A NATS KV key may contain only letters, digits and `-`, `_`, `=`, `/`, `.`.** It may not be empty, and may not start or end with `.`.
>
> **`:` is not allowed.** Separate parts with `.`: `tenant.123.profile`, not `tenant:123:profile`.

NATS reports a bad key as `Key contains invalid characters`, without naming it. If part of the key is dynamic, check it first with `NatsKvKey`:

```csharp
using CLOOPS.microservices;

var key = $"tenant{NatsKvKey.Separator}{tenantId}{NatsKvKey.Separator}profile";
NatsKvKey.Validate(key, nameof(key)); // the ArgumentException names the key and the bad character
await bucket.PutAsync(key, profile);
```

| Member | What it does |
| --- | --- |
| `Validate(key, paramName)` | Throws `ArgumentException` if the key is invalid |
| `IsValid(key)` | Returns `true` or `false` |
| `GetValidationError(key)` | Returns the explanation, or `null` if the key is valid |
| `Separator` | `'.'` |
| `AllowedCharactersDescription` | The allowed characters as text, for your own error messages |

Lock names follow the [same rules](./distributed-locks.md#lock-key-rules).

## Watch it

Each KV call is a [span](./tracing.md) named after the bucket, such as `$KV.sessions publish`. There are no KV metrics. `nats kv ls sessions` lists the keys, and `nats kv get sessions <key>` shows a value.

## Troubleshooting

| Problem | Cause and fix |
| --- | --- |
| `KvContext` does not exist | It is only on the `CloopsNatsClient` class. On the injected `ICloopsNatsClient`, use `CreateKVContext()` |
| `stream not found` | The bucket is missing, or was created in another NATS account |
| `stream name already in use with a different configuration` | `CreateStoreAsync` with other settings. Use `CreateOrUpdateStoreAsync` |
| `Invalid bucket name` | Bucket names cannot contain dots |
| Permission errors | The NATS user needs access to `$KV.<bucket>.>`, and to `$JS.API.>` for the stream `KV_<bucket>` |

`ICloopsNatsClient.SetupKVStoresAsync()` is not for your own buckets. It only opens the [`locks` bucket](./distributed-locks.md#setup).

More: [NATS.Net KV documentation](https://nats-io.github.io/nats.net/documentation/jetstream/kvstore.html).

---

[Back to documentation index](./README.md)
