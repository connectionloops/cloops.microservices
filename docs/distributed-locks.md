# Distributed Locks

A distributed lock lets one instance of your service do a piece of work while the others wait or skip it. Locks are stored in a NATS KV bucket, so every pod sees the same ones.

Locks reduce duplicate work. They do not replace idempotency, see [What a lock does not guarantee](#what-a-lock-does-not-guarantee).

> This page describes `cloops.nats` 2.1.0 and later. The SDK brings 2.2.0. If your project pins an older version, or uses SDK 1.x, read [Older versions](#older-versions): there a lock is lost after about 30 seconds.

## Setup

Locks need `NATS_URL` and a KV bucket named `locks`. The SDK does not create it. Create it once per NATS account:

```bash
nats kv add locks
```

Don't set a TTL on the bucket; each lock already has its own expiry.

If your NATS user has restricted permissions, it must be able to publish to `$KV.locks.>`, `$JS.API.STREAM.INFO.KV_locks` and `$JS.API.DIRECT.GET.KV_locks`, and to subscribe to its inbox (`_INBOX.>` by default).

The bucket is opened on the first lock. To find out at startup that it is missing, call `await client.SetupKVStoresAsync(ct)` yourself, once NATS is connected.

## Basic usage

Inject `ICloopsNatsClient` and take the lock around the work:

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.Logging;

namespace YourApp.Services.Background;

public sealed class NightlyReport(ICloopsNatsClient client, ILogger<NightlyReport> logger)
    : CronBackgroundService("0 0 2 * * *", logger) // every day at 02:00
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        await using var handle = await client.AcquireDistributedLockAsync("orders.nightly-report", ct: ct);
        if (handle is null)
        {
            return; // another pod is doing it
        }

        // Stops the work on shutdown, and also when the lock is lost.
        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct, handle.LockLost);
        await BuildReportAsync(work.Token);
    }

    private static Task BuildReportAsync(CancellationToken ct) => Task.Delay(1000, ct); // your work
}
```

Three things to remember:

1. **`null` means someone else has the lock.** Skip the work, or try again later.
2. **You hold the lock until you dispose the handle.** `await using` does that, also when the work throws.
3. **Pass `handle.LockLost` to the work**, so it stops if the lock is lost.

## API

```csharp
await using var handle = await client.AcquireDistributedLockAsync(
    key: "orders.nightly-report",
    timeout: TimeSpan.FromSeconds(2),
    ownerId: "report-pod-1",
    ct: ct);
```

Only `key` is required. The result is a `DistributedLockHandle?`.

| Parameter | Meaning |
| --- | --- |
| `key` | Name of the lock. Must follow the [lock key rules](#lock-key-rules) |
| `timeout` | How long to keep trying while someone else has the lock. Default 750 ms. Must be positive: `TimeSpan.Zero` returns `null` without trying |
| `ownerId` | Stored with the lock, to see who has it. Default `{MachineName}:{ProcessId}` |
| `ct` | Cancels the **acquisition only**. Once you have the lock, cancelling it does not release anything |

What can happen:

| Result | Meaning |
| --- | --- |
| A handle | You have the lock |
| `null` | It was still taken when `timeout` ended |
| An exception | NATS could not answer. This is not contention, so don't treat it as "someone else has it" |

The usual exceptions:

| Exception | Cause |
| --- | --- |
| `NatsJSApiException`: `stream not found` | The `locks` bucket is missing |
| `NatsKVException`: `Key contains invalid characters` | The key breaks the [rules](#lock-key-rules) |
| `TimeoutException` | NATS did not answer within 5 seconds, even if `timeout` is shorter |
| `OperationCanceledException` | You cancelled `ct` while waiting |

### `DistributedLockHandle`

In namespace `CLOOPS.NATS.Locking`, which you only need to import to name the type.

| Member | Meaning |
| --- | --- |
| `LockLost` | A `CancellationToken` that is cancelled when the lock is lost while you hold it. Releasing the lock yourself does not cancel it. A callback you register on it must not throw, or the process ends |
| `DisposeAsync()` | Releases the lock. Never throws and can be called twice. If NATS cannot be reached within 2 seconds, the lock expires by itself instead |

## How it works

- A lock is a lease of 20 seconds. The handle renews it every 10 seconds in the background, and retries renewals that fail.
- If a pod crashes, its lease runs out and another pod can take the lock within about 20 seconds.
- `LockLost` is cancelled when another instance took or deleted the lock, or 18 seconds after the last successful renewal. That is 2 seconds before the lease ends, so well-behaved work has stopped by then.
- Waiting callers try again every 50 to 500 ms. There is no queue, so the one that waited longest does not necessarily get the lock.
- Locks are not re-entrant. Taking a key you already hold returns `null`, also in the same process.
- A handle that is never disposed keeps the lock until the process exits.

These times are fixed.

## What a lock does not guarantee

- **`LockLost` is a signal, not a fence.** Work that ignores the token keeps running, and so does a pod that is paused, for example by a long garbage collection. For a moment two instances can both believe they hold the lock.
- **Pod clocks must be synchronised (NTP).** Whether a lease has ended is decided by comparing clocks of different machines. A pod whose clock is about 10 seconds ahead can take a lock that is still in use. From about 2 seconds, it can take the lock of a pod that lost contact with NATS before that pod has noticed.
- **It is not "exactly once".** When one pod finishes and releases the lock, another can take it and do the work again.

Work that must never happen twice needs its own guard: a unique constraint, a conditional update or an idempotency key.

## Lock key rules

> **A lock key is a NATS KV key, and NATS KV keys may not contain `:`.**
>
> Use only letters, digits and `-`, `_`, `=`, `/`, `.`. A key may not be empty, and may not start or end with `.`.
>
> **`.` is the separator.** Write `service.resource`, never the Redis-style `service:resource`.

```text
orders.nightly-cleanup      valid
cache-refresh.customers     valid

orders:nightly-cleanup      invalid, throws NatsKVException
cache refresh customers     invalid, no spaces either
```

This is easy to get wrong, because Redis cache keys in the same codebase **do** use `:` (see [cache key structure](./caching-advanced.md#key-structure)).

If part of the key is dynamic, such as a tenant ID, validate it to get a clear error:

```csharp
using CLOOPS.microservices;

var lockKey = $"orders.{tenantId}";
NatsKvKey.Validate(lockKey, nameof(lockKey));
// ArgumentException: NATS KV key 'orders.acme:eu' is invalid: character ':' at position 11 is not allowed. ...
```

`NatsKvKey` has [more helpers](./kv.md#key-rules) that do not throw.

`ownerId` is not a key, so `:` is fine there.

## More patterns

### Wait longer for the lock

If the work must happen, give `timeout` a larger value instead of writing a retry loop:

```csharp
await using var handle = await client.AcquireDistributedLockAsync(
    "orders.rebuild-index",
    TimeSpan.FromSeconds(30),
    ct: ct);
```

### Several locks

```csharp
await using var from = await client.AcquireDistributedLockAsync("account.a", ct: ct);
if (from is null) return;

await using var to = await client.AcquireDistributedLockAsync("account.b", ct: ct);
if (to is null) return; // "account.a" is released here

using var work = CancellationTokenSource.CreateLinkedTokenSource(ct, from.LockLost, to.LockLost);
await TransferAsync(work.Token);
```

Always take them in the same order everywhere, for example alphabetically. Otherwise two pods can each hold one lock and wait for the other.

## Older versions

`cloops.nats` 2.0.0 and earlier behave differently:

- **The lock is lost after about 30 seconds**, because only the first renewal succeeds. Keep the work under 20 seconds.
- `LockLost` does not exist.
- Losing a race for a free lock **throws** `NatsKVCreateException` or `NatsKVWrongLastRevisionException` instead of returning `null`. Treat both as "not acquired".

Old and new versions can share a bucket, so you can upgrade services one at a time. A service keeps the old behaviour until it is upgraded. To upgrade, remove your own `cloops.nats` reference or raise it to 2.1.0.

## Watch it

The SDK logs nothing and has no metric when you take or lose a lock, so log it yourself if it matters. Each lock operation is a [span](./tracing.md) named `$KV.locks publish` or similar.

To see who has a lock, read it. `owner` is the `ownerId`, by default the pod name and process ID:

```bash
nats kv get locks orders.nightly-report
```

To take it away from a stuck pod, delete it with `nats kv del locks orders.nightly-report`. The holder's `LockLost` is cancelled at its next renewal, within about 10 seconds.

## Troubleshooting

| Problem | Check |
| --- | --- |
| Always `null` | Is another pod holding the lock, or did one crash in the last 20 seconds? Is a handle never disposed? |
| Throws on every call | Does the `locks` bucket exist? Is NATS connected? Does the key follow the [rules](#lock-key-rules)? |
| `LockLost` fires | The pod could not reach NATS, was paused, or a pod with a fast clock took the lock |
| The work runs on several pods at once | Do all pods use the same key and the same NATS account? Is `null` handled? Are all of them on `cloops.nats` 2.1.0 or later? |

## Related documentation

- [Background jobs](./background-jobs.md#multi-replica-jobs): one pod per run
- [NATS KV](./kv.md): the store underneath, and when to use it directly
- [cloops.nats documentation](https://github.com/connectionloops/cloops.nats/blob/main/docs/CurrentFunctionality.md)

---

[Back to documentation index](./README.md)
