# Calling Other Services

Services built with this SDK talk to each other over NATS. Inject `ICloopsNatsClient` and pick a pattern:

| You want | Use | If nobody is listening |
| --- | --- | --- |
| An answer now | [Request-reply](#request-reply) | An exception, at once |
| To tell whoever listens right now | [Publish](#publish) | The message is gone |
| The message to be kept until it is handled | [Publish to a stream](#publish-to-a-stream) | The stream keeps it |
| To save to the database **and** publish | The [outbox](./outbox.md) | The stream keeps it |

For an HTTP API, see [Calling HTTP APIs](./api.calls.md). To receive messages, see [NATS consumers](./consumer.md).

The client is registered when `NATS_URL` is not empty. By default it is `nats://localhost:4222`. See [NATS settings](./config.md#nats).

## Request-reply

```csharp
using CLOOPS.NATS;
using YourApp.Messages;

namespace YourApp.Services;

public class CustomerLookup(ICloopsNatsClient nats)
{
    public async Task<Customer?> FindAsync(string id, CancellationToken ct)
    {
        var reply = await nats.RequestAsync<GetCustomer, Customer>("customers.get", new GetCustomer { Id = id }, cancellationToken: ct);
        reply.EnsureSuccess();
        return reply.Data;
    }
}
```

The other side is a [`[NatsConsumer]`](./consumer.md) method that returns `new NatsAck(true, customer)`.

**Always call `EnsureSuccess()`.** Without it, a reply that is empty or is not a valid `Customer` gives you `Data` = `null` and no exception. The reason is only in `reply.Error`.

### What can go wrong

| Situation | Exception | After |
| --- | --- | --- |
| Nobody subscribes to the subject | `NatsNoRespondersException` | At once |
| The other service did not reply, for example because its handler threw | `NatsNoReplyException` | 5 seconds |
| The reply is empty or cannot be read | `NatsDeserializeException`, from `EnsureSuccess()` | At once |
| Your token was cancelled | `OperationCanceledException` | |
| The connection to NATS was lost | None: the call **waits** for it to come back | Until your token is cancelled |
| NATS was never reached since the app started | `NatsException` | At once |

All except `OperationCanceledException` derive from `NatsException`.

> **Always pass a `CancellationToken` that ends.** The 5-second limit starts only when the request can be sent. If the connection is lost, requests and publishes without a token wait until it is back.

A request without a reply may still have been handled. Repeat it only if the other service can handle it twice.

### Timeouts

For one call, pass `replyOpts`:

```csharp
var reply = await nats.RequestAsync<GetReport, Report>(
    "reports.build",
    new GetReport { Year = 2026 },
    replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(30) },
    cancellationToken: ct);
```

To change it for every call, [replace the client](#connection-options).

## Publish

```csharp
await nats.PublishAsync("orders.viewed", new OrderViewed { OrderId = "42" }, cancellationToken: ct);
```

This is core NATS: fast, and delivered at most once. The call returns when the message is handed to the connection. It does not tell you whether anyone received it, or whether the server got it.

## Publish to a stream

A JetStream stream stores the message, and a [durable consumer](./consumer.md) gets it until it is acknowledged. Use this for events that must not be lost.

```csharp
var ack = await nats.JsContext.PublishAsync(
    "orders.created",
    new OrderCreated { OrderId = order.Id },
    opts: new NatsJSPubOpts { MsgId = $"{order.Id}.created" },
    cancellationToken: ct);

if (!ack.Duplicate)
{
    ack.EnsureSuccess();
}
```

**The event is safe only when the call has returned and `EnsureSuccess()` did not throw.** The stream must exist: the SDK does not create it. See [Additional setup](./additional-setup.md#streams-and-consumers).

### Deduplication

`MsgId` lets the SDK [send a message again](#what-the-sdk-sends-again) when its confirmation was lost. A stream drops a second message with the same ID within its duplicate window, 2 minutes by default, and answers with `Duplicate` = `true`. `EnsureSuccess()` throws `NatsJSDuplicateMessageException` for a duplicate, so check `Duplicate` first if a repeat is fine.

Build the ID from your data, such as the order ID plus the event. With a new GUID per call, the stream cannot recognise a repeat. It stops duplicates on the way **into** the stream only. For deliveries to your handler, see the [inbox](./inbox.md).

### Do not write your own retry loop

**A retry loop around a stream publish is an anti-pattern.** The SDK already tries a failed `JsContext.PublishAsync` again, and so `StreamPublish` of a [schema package](#typed-subjects). By default that is one more time.

```csharp
// Wrong
for (var attempt = 1; ; attempt++)
{
    try
    {
        await nats.JsContext.PublishAsync("orders.created", created, opts: new NatsJSPubOpts { MsgId = id }, cancellationToken: ct);
        break;
    }
    catch (NatsJSPublishNoResponseException) when (attempt < 7)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
    }
}
```

- **The loops multiply.** 7 calls of 2 sends each are 14 sends, at the moment when NATS is struggling.
- **It can store the event twice.** The SDK sends nothing again later than 90 seconds after the call began, so that every copy arrives within the stream's duplicate window. Each call of your loop starts its own 90 seconds, and does not know that an earlier call may have stored the event. This loop runs for 3 minutes. A copy that arrives after the 2 minutes of the window is stored, and handled, again, although the `MsgId` is the same.

```csharp
// Right: one call, with an ID that is the same for the same event
var ack = await nats.JsContext.PublishAsync(
    "orders.created", created, opts: new NatsJSPubOpts { MsgId = $"{order.Id}.created" }, cancellationToken: ct);
if (!ack.Duplicate)
{
    ack.EnsureSuccess(); // don't catch this just to publish again
}
```

**To ride out longer interruptions, raise [`NATS_PUBLISH_MAX_RETRIES`](./config.md#nats).** It applies to every stream publish of the service. The pause before a retry doubles from 0.25 up to 5 seconds, and is shortened at random by up to half. Without responders, `5` covers about 4 to 8 seconds. When confirmations are missing, each attempt also waits up to 5 seconds for one. The caller waits all that time, so keep it below the timeout of a request, or the `AckWait` of a consumer.

**When the call still fails, keep the work, not the loop:**

| You publish | Do this |
| --- | --- |
| After saving to the database | Use the [outbox](./outbox.md). It keeps the event until a stream has it |
| In a durable consumer | Let the exception out. NATS [delivers the message again](./consumer.md#retries-and-long-handlers) |
| In a [background job](./background-jobs.md) | Mark work as done only after the publish. The next run picks up the rest |
| While a caller waits | Return the error. The caller can repeat the request |

Use the same `MsgId` in the later attempt. It may come after the duplicate window, so a consumer that must not handle an event twice also needs an [inbox](./inbox.md).

### What the SDK sends again

It does not retry everything:

| Call | Sent again |
| --- | --- |
| `JsContext.PublishAsync` with a `MsgId` | When nothing responds, when no confirmation comes or the connection is lost, and when the server says that it is temporarily unavailable |
| `JsContext.PublishAsync` without a `MsgId` | **Only when there are no responders**, because then nothing was stored. In the other cases a copy could be stored twice |
| `JsContext.PublishAsync`, refused for good, for example because the stream is full | Never. The answer is in `ack.Error`, and `EnsureSuccess()` throws it |
| `JsContext.PublishAsync` with a payload in pooled memory (`NatsMemoryOwner<byte>`) | Never |
| `JsContext.TryPublishAsync`, `JsContext.PublishConcurrentAsync` | Never |
| `nats.PublishAsync` and `nats.RequestAsync` (core NATS) | Never |
| [KV](./kv.md) | Never |

- [Locks](./distributed-locks.md) have their own rule: acquiring one keeps trying until its `timeout`, whatever this setting says.
- A context from `CreateJetStreamContext()` retries like `JsContext`.
- A publish that starts while the connection is lost waits for it without a limit. Pass a `CancellationToken`.
- On a stream with a duplicate window below 2 minutes, choose a number of retries that fits into it.

### What can go wrong

| Exception | Meaning |
| --- | --- |
| `NatsJSPublishNoResponseException` | No stream has this subject, or it did not confirm within 5 seconds, also after the SDK's own retries. In the second case the message may be stored. See [what to do](#do-not-write-your-own-retry-loop) |
| `NatsJSApiException`, from `EnsureSuccess()` | The stream refused it, for example because it is full |
| `NatsPayloadTooLargeException` | Larger than the server allows, 1 MB by default. Put the content in [object storage](./min-io.md) and send its key |

### When to use the outbox

If you save to the database and then publish, a crash between the two loses the event. If you publish first, a failed save announces something that never happened. The [outbox](./outbox.md) saves the event in the same transaction and publishes it for you.

## Typed subjects

The calls above take any subject and any type, so a typo compiles. A schema package fixes that: each subject is a method that accepts exactly one message type.

```csharp
await nats.Subjects().Orders().P_OrderViewed(order.Id).Publish(new OrderViewed { OrderId = order.Id });

await nats.Subjects().Orders().S_OrderCreated(order.Id).StreamPublish(
    new OrderCreated { OrderId = order.Id }, dedupeId: $"{order.Id}.created", throwOnDuplicate: false);

var reply = await nats.Subjects().Customers().R_GetCustomer().Request(new GetCustomer { Id = order.CustomerId });
```

| Type | Method | Pattern |
| --- | --- | --- |
| `P_Subject<T>` | `Publish(payload)` | Publish |
| `S_Subject<T>` | `StreamPublish(payload, ensureSuccess, dedupeId, throwOnDuplicate)` | Publish to a stream |
| `R_Subject<TRequest, TReply>` | `Request(payload)` | Request-reply. Returns `NatsMsg<TReply>` |

These types are **not in the SDK**. They live in your schema package, which you start from the [reference code](https://github.com/connectionloops/cloops.nats/tree/main/examples/schema). [Strong Schema Architecture](./schema.md) explains how. The signatures here are those of the reference code; your package may differ.

They call `Validate()` on the message first, and throw `ValidationException` without sending an invalid one. The direct calls do not validate.

Know these limits of the reference code, and change them in your package if they matter:

- The methods take no `CancellationToken`, so they wait while the connection is lost.
- `ensureSuccess: false` does not wait for the stream at all. A failure is lost silently. Leave it `true`.
- A subject may have at most 127 characters and 8 parts, and no spaces.

## Headers

```csharp
var headers = new NatsHeaders { ["x-tenant-id"] = "acme" };
await nats.PublishAsync("orders.viewed", new OrderViewed { OrderId = "42" }, headers, cancellationToken: ct);
```

The consumer reads `msg.Headers?["x-tenant-id"]`. Requests and stream publishes take `headers` too.

Create a new `NatsHeaders` for every message. NATS.Net adds the [trace](./tracing.md) to it, and `MsgId` too, so a shared one mixes messages up.

## How payloads are sent

Messages are JSON, written with the [SDK's JSON options](./util.md#json): camelCase names, enums as names, and `long` values as strings. Other languages must expect that.

A `byte[]` is sent as a base64 JSON string, but reading a `byte[]` returns the raw message. To send bytes as they are, pass `serializer: NatsRawSerializer<byte[]>.Default`.

## Subscribing in code

Use a [`[NatsConsumer]`](./consumer.md) for messages your service handles. `SubscribeAsync` is for the rare subscription that lives only for a while:

```csharp
await foreach (var msg in nats.SubscribeAsync<OrderViewed>("orders.viewed", cancellationToken: ct))
{
    logger.LogInformation("Viewed {OrderId}", msg.Data?.OrderId);
}
```

You get none of a consumer's error handling, parallelism, metrics or draining. An exception in the loop ends the subscription.

## Other members of the client

`ICloopsNatsClient` is NATS.Net's `INatsClient` plus:

| Member | Use |
| --- | --- |
| `Connection` | The NATS.Net connection: its state, events and options |
| `JsContext` | The shared JetStream context, for publishing and for managing streams |
| `CreateJetStreamContext()`, `CreateJetStreamContext(opts)` | A separate context, for example with another `NatsJSOpts.Domain` |
| `CreateKVContext()`, `CreateKVContext(opts)` | [Key-value buckets](./kv.md) |
| `AcquireDistributedLockAsync(...)` | [Distributed locks](./distributed-locks.md) |
| `SetupKVStoresAsync()` | Opens the lock bucket. The first lock does it for you |
| `MapConsumers(...)` | Starts the consumers. The SDK calls it; don't call it yourself |

## Connection options

[`NATS_PUBLISH_MAX_RETRIES`](./config.md#nats) sets the retries of stream publishes. For the other options, register your own client in `Program.cs`. It replaces the SDK's, so pass that setting on:

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

var app = new App();
var settings = app.appSettings;
app.builder.Services.AddSingleton<ICloopsNatsClient>(sp => new CloopsNatsClient(
    settings.NatsURL,
    settings.AssemblyName,
    settings.NatsCreds is "" ? null : settings.NatsCreds,
    new CloopsNatsClientOptions
    {
        RequestTimeout = TimeSpan.FromSeconds(15),
        MaxRetryAttempts = settings.NatsPublishMaxRetries,
        LoggerFactory = sp.GetRequiredService<ILoggerFactory>(),
        LogConnectionEvents = false,
    }));
await app.RunAsync();
```

Consumers, locks and `/readyz` then use it too. Register it with a function, as here, so that the container closes it at shutdown.

| Option | Default | What it does |
| --- | --- | --- |
| `RequestTimeout` | 5 seconds | Wait for a reply, and for a stream to confirm a publish |
| `CommandTimeout` | 5 seconds | Wait for a command to be written to the connection |
| `ConnectTimeout` | 2 seconds | Wait for the connection to open |
| `MaxRetryAttempts` | 1 | How often a failed stream publish is [sent again](#what-the-sdk-sends-again) |
| `LoggerFactory` | Only [retries](#observing-calls) | Your own client logs nothing without it. With it, NATS.Net's own log appears too: several lines and a stack trace for every failed connection attempt |
| `LogConnectionEvents` | `false` in the SDK's client, else `true` | With a `LoggerFactory`, also logs connects, disconnects, failed reconnects and dropped messages. The SDK already logs connects and disconnects, so set it to `false` to avoid double lines |
| `Configure` | None | Changes any other NATS.Net option: `o => o with { MaxReconnectRetry = 10 }` |

A timeout of zero or less throws. `Timeout.InfiniteTimeSpan` means no limit.

## Observing calls

Each publish and request has a span from NATS.Net, and the receiving handler is in the same trace. See [Tracing](./tracing.md). There is no metric for outgoing messages; the receiving service [measures its handlers](./metrics.md).

The log shows `✅ NATS connected`, `❌ NATS disconnected.` and `❌ Cannot connect to NATS, retrying in ...`.

It also has one warning for each publish that is sent again, and for each lock that NATS did not answer:

```text
JetStream publish on orders.created was not confirmed, attempt 1: No response received from the server. Trying again in 00:00:00.1853370
NATS did not answer while acquiring lock orders.rebuild-index; trying until 00:00:00.7500000 have passed
```

Further attempts of the same publish are logged at `Debug`. Subjects and lock keys are in these lines, payloads are not. To hide them, [quiet](./logging.md#quiet-one-namespace) `CLOOPS.NATS.CloopsNatsClient`.

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `NatsNoRespondersException` | The other service is down, has `ENABLE_NATS_CONSUMERS` off, or uses another subject or NATS account | Run `nats request <subject> '{}'` with the same credentials |
| `NatsNoReplyException` | The handler is slow, threw, or returned no reply | Look for the same trace ID in its log |
| A request returns odd data, or empty properties | The subject belongs to a **stream**. The stream's own confirmation arrives first and is taken for the reply | Use separate subjects for requests and events |
| `Data` is `null` | The reply could not be read | Call `EnsureSuccess()` |
| A call hangs | The connection to NATS was lost and you passed no token | Pass one |
| A stream publish succeeds but nothing is stored | `Duplicate` was `true` | Use a different `MsgId` for a different event |

---

[Back to documentation index](./README.md)
