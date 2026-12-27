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

`MsgId` makes it safe to publish again after an error. A stream drops a second message with the same ID within its duplicate window, 2 minutes by default, and answers with `Duplicate` = `true`. `EnsureSuccess()` throws `NatsJSDuplicateMessageException` for a duplicate, so check `Duplicate` first if a repeat is fine.

Build the ID from your data, such as the order ID plus the event. A new GUID per attempt does nothing. It stops duplicates on the way **into** the stream only. For deliveries to your handler, see the [inbox](./inbox.md).

### What can go wrong

| Exception | Meaning |
| --- | --- |
| `NatsJSPublishNoResponseException` | No stream has this subject, or it did not confirm within 5 seconds. In the second case the message may be stored, so repeat it with the same `MsgId` |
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

The SDK's client uses NATS.Net's defaults. No environment variable changes them, so register your own client in `Program.cs`:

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
        LoggerFactory = sp.GetRequiredService<ILoggerFactory>(),
    }));
await app.RunAsync();
```

Consumers, locks and `/readyz` then use it too. Register it with a function, as here, so that the container closes it at shutdown.

| Option | Default | What it does |
| --- | --- | --- |
| `RequestTimeout` | 5 seconds | Wait for a reply, and for a stream to confirm a publish |
| `CommandTimeout` | 5 seconds | Wait for a command to be written to the connection |
| `ConnectTimeout` | 2 seconds | Wait for the connection to open |
| `LoggerFactory` | None | Shows NATS.Net's own log. Without it, that log is discarded |
| `LogConnectionEvents` | `true` | With a `LoggerFactory`, also logs connects, disconnects, failed reconnects and dropped messages. The SDK already logs connects and disconnects, so set it to `false` to avoid double lines |
| `Configure` | None | Changes any other NATS.Net option: `o => o with { MaxReconnectRetry = 10 }` |

A timeout of zero or less throws. `Timeout.InfiniteTimeSpan` means no limit.

## Observing calls

Each publish and request has a span from NATS.Net, and the receiving handler is in the same trace. See [Tracing](./tracing.md). There is no metric for outgoing messages; the receiving service [measures its handlers](./metrics.md).

The log shows `✅ NATS connected`, `❌ NATS disconnected.` and `❌ Cannot connect to NATS, retrying in ...`.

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
