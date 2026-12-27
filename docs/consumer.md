# NATS Consumers

A consumer is a method that receives NATS messages. You mark it with `[NatsConsumer]`, and the SDK subscribes, reads the payload, runs it and settles the message.

New here? Start with [Your first consumer](./first-consumer.md). This page is the reference.

```csharp
using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta;
using NATS.Client.Core;
using YourApp.Messages;
using YourApp.Services;

namespace YourApp.Controllers;

public class OrderController(OrderService orders)
{
    // Core NATS: someone asks and waits for the answer.
    [NatsConsumer("orders.get")]
    public async Task<NatsAck> Get(NatsMsg<GetOrder> msg, CancellationToken ct = default)
        => new NatsAck(true, await orders.GetAsync(msg.Data!.OrderId, ct));

    // JetStream: the message is stored, and delivered again until it is handled.
    [NatsConsumer("orders.created", "billing", MaxAttempts = 5, RetryBackoff = "1s,5s,30s")]
    public async Task<NatsAck> Created(NatsMsg<OrderCreated> msg, CancellationToken ct = default)
    {
        await orders.BillAsync(msg.Data!, ct);
        return new NatsAck(true);
    }
}
```

## Turning consumers on

Set `ENABLE_NATS_CONSUMERS=True` and `NATS_URL`, plus `NATS_CREDS` if the server needs it. Consumers are **off by default**. See [NATS settings](./config.md#nats).

They start after NATS is connected and [migrations](./migrations.md) are done.

## Writing a handler

- It is an instance method of a class in a namespace ending with `Controllers`. See [Controllers](./controllers.md).
- It takes exactly two parameters: `NatsMsg<T>` and `CancellationToken`.
- It returns `Task<NatsAck>`. A plain `NatsAck` is not accepted.
- Each subject appears once per service. A duplicate stops the process at startup.

> **After adding a consumer, look for its `Subscribed to ...` line.** One with a wrong signature does not start, and is logged at `Error`: `Consumer OrderController.Handle for orders.created does not start: ...`. The app keeps running if it has other, valid consumers. A wrong option, such as `MaxAttempts` without a consumer id, also stops only that consumer, but is not logged.

The token is cancelled when the [drain period at shutdown](./lifecycle.md) ends. Pass it on to everything you call.

`msg` also has `Subject` (the real one, useful with wildcards), `Headers` and `ReplyTo`. Do not reply yourself: return the reply in `NatsAck`.

### Payload types

| `T` | How it is read |
| --- | --- |
| A class or record | JSON, see [the serializer](./schema.md#json-format) |
| `string` | A JSON string, or else the raw text |
| `byte[]` | The bytes exactly as sent |

Do not use `int`, `long`, `float`, `double` or `bool` as `T`. The SDK sends them as JSON but consumers read them as raw binary, so the message is dropped. Wrap the value in a record.

`msg.Data` is `null` when the payload is JSON `null`. If `T` has a `Validate()` method, the SDK calls it first and an invalid message never reaches the handler. See [Validation](./schema.md#validation).

### NatsAck

```csharp
new NatsAck(true);                                                                    // done
new NatsAck(true, reply);                                                             // done, with an answer
new NatsAck(false);                                                                   // failed, try again
new NatsAck(false, _opts: new AckOpts { NakDelay = TimeSpan.FromMinutes(5) });        // try again in 5 minutes
new NatsAck(false, _shouldRetryDelivery: false);                                      // failed for good
```

The third argument is available as `NatsAck.Opts`. In `AckOpts`, `NakDelay` delays the retry, `TerminateReason` explains a "failed for good", and `DoubleAck` overrides `NATS_CONSUMER_DOUBLE_ACK` for this message.

### What each result does

| What happens | JetStream (durable) | Core NATS |
| --- | --- | --- |
| `NatsAck(true)` | Done | Done |
| Reply in the `NatsAck` | Ignored | Sent if the caller waits for one, also with `false` |
| `NatsAck(false)` | Delivered again, at once or after `RetryBackoff` | Nothing: core NATS has no retry |
| `NatsAck(false, _shouldRetryDelivery: false)` | Terminated: never delivered again | Nothing |
| The handler throws | Delivered again after the consumer's `AckWait`, or after `RetryBackoff` | Logged. The caller waits until its timeout |
| `Validate()` fails | Terminated | Logged. The caller waits until its timeout |
| Payload is not readable as `T` | Delivered again after `AckWait`. `MaxAttempts` does **not** stop it, only `MaxDeliver` on the server or `DeadLetter` | Logged. The caller waits until its timeout |

With `DeadLetter` set, a message is [stored there](#dead-letters) before it is terminated.

To give callers an error reply instead of a timeout, return one or add an [exception handler](./consumer-hooks.md#exception-handlers).

## NatsConsumerAttribute options

| Option | Default | Applies to | Meaning |
| --- | --- | --- | --- |
| `_subject` (1st argument) | Required | Both | Subject to listen to. `*` matches one token, `>` matches the rest |
| [`_consumerId`](#_consumerid-optional) (2nd argument) | None | | Name of the durable consumer. Setting it makes the consumer a JetStream one |
| [`QueueGroupName`](#load-balancing-and-broadcasting) | `<subject>-` | Core | Instances with the same name share the messages. Ignored with a consumer id |
| [`MaxAttempts`](#retries-and-long-handlers) | `0`, no limit | JetStream | Attempts before giving up |
| [`RetryBackoff`](#retries-and-long-handlers) | None | JetStream | Wait before each retry, such as `"1s,5s,30s"` |
| [`HeartbeatFor`](#retries-and-long-handlers) | None | JetStream | How long a slow handler may keep its message |
| [`DeadLetter`](#dead-letters) | None | JetStream | Subject that stores messages that failed for good |

`IsDurable` is also a property. The SDK sets it from the consumer id; never set it yourself.

### _consumerId (optional)

| | Without a consumer id | With one |
| --- | --- | --- |
| Transport | Core NATS | JetStream |
| Service is down | The message is lost | It waits in the stream |
| Handler fails | The message is lost | It is retried |
| Reply to the caller | Yes | No |
| Delivery | At most once | At least once, so [it can arrive twice](./inbox.md) |

**The SDK never creates streams or consumers.** Create both before the service starts, for example with your [infrastructure code](./additional-setup.md#streams-and-consumers) or the CLI:

```bash
nats stream add ORDERS --subjects 'orders.created' --defaults
nats consumer add ORDERS billing --pull --filter orders.created --ack explicit --wait 30s --defaults
```

It must be a pull consumer with explicit acks. If the stream or the consumer is missing at startup, the SDK logs `Subscription processor for consumer id billing faulted` and **stops the process**. Deleting it while the service runs has the same effect.

Several methods may share a consumer id. The consumer then needs a filter for each of their subjects, all in one stream. A message that matches no method is logged as `Can't match ...` and left for redelivery.

`msg.GetStableId()` returns an id that is the same on every redelivery. It is `null` for a core message without a `Nats-Msg-Id` header.

### Retries and long handlers

For durable consumers only.

```csharp
[NatsConsumer("orders.created", "orders-worker", MaxAttempts = 5, RetryBackoff = "1s,5s,30s", HeartbeatFor = "10m")]
```

| Option | What it does |
| --- | --- |
| `RetryBackoff` | Waits this long before each retry. The last value repeats |
| `MaxAttempts` | Gives up on this attempt: logs `Terminating message ...` at `Error`. Without [`DeadLetter`](#dead-letters) the message is gone |
| `HeartbeatFor` | Keeps a slow handler's message from being delivered again while it runs, for at most this long |

Durations are a number and a unit: `ms`, `s`, `m` or `h`.

- Without `RetryBackoff`, a handler that throws is retried after the consumer's `AckWait`, and `NatsAck(false)` is retried at once.
- A `NakDelay` set by the handler, and any `NatsAck(false)` from an exception handler, win over `RetryBackoff`.
- Attempts are deliveries counted by the server. One cut short by a crash counts too.
- Leave the consumer's `MaxDeliver` at -1, or above `MaxAttempts`. Otherwise the server gives up first, without a log line.
- **Handlers slower than `AckWait` run twice**, side by side, unless you set `HeartbeatFor`. When its limit passes, the SDK logs a warning and the message is delivered again. The first handler is not cancelled.
- With `MaxAttempts`, `HeartbeatFor` or `DeadLetter`, the consumer takes one message per free worker instead of reading ahead. Very fast handlers get slower.
- On a core consumer these options are an error, and [the consumer does not start](#writing-a-handler).

More detail: [Consumer reliability](https://github.com/connectionloops/cloops.nats/blob/main/docs/ConsumerReliability.md) in `cloops.nats`.

### Dead letters

```cs
[NatsConsumer("orders.created", "billing", MaxAttempts = 5, DeadLetter = "dlq.billing")]
```

When a durable consumer gives up on a message, the SDK first stores it on the `DeadLetter` subject, with the error in its headers. You can then fix the cause and replay it. This needs a stream for the dead letters, and two extra subjects for replays: see [Dead Letters](./dead-letters.md).

A message can also arrive twice. Guard work that must happen once with the [inbox](./inbox.md). [Reliable Messaging](./reliable-messaging.md) explains how these fit together.

## Load balancing and broadcasting

For core consumers, the queue group decides who gets a message. One instance in each group receives it.

| You want | `QueueGroupName` |
| --- | --- |
| One instance of this service handles each message | A fixed name, such as `"billing"` |
| Every instance handles every message | A name unique to the instance: `"pod-{POD_NAME}"` |
| To answer requests | Leave it out |

```csharp
// Each pod clears its own memory.
[NatsConsumer("catalog.changed", QueueGroupName = "pod-{POD_NAME}")]
```

> **Two services, one event: always name the group.** Without a name the group is `<subject>-`, which is the same in every service. If `billing` and `shipping` both listen to `orders.created` that way, each event reaches only **one** of them. Use the service name as the group.

Durable consumers ignore queue groups. All instances with the same consumer id share its messages. Give each service its own consumer id. To reach every pod, use a core consumer.

### Queue group name placeholders

| Placeholder | Becomes |
| --- | --- |
| `{POD_NAME}` | `POD_NAME`, or else `HOSTNAME`, or else the machine name |
| `{HOSTNAME}` | `HOSTNAME`, or else the machine name |
| `{MACHINE_NAME}` | The machine name |
| `{ENV:NAME}` | The environment variable `NAME`. **Empty if it is not set**, so instances then share one group |

They are filled in once, when the consumer subscribes.

## Concurrency and order

- Each consumer handles up to 128 messages at once in each pod, so **messages can finish out of order**. Change it with `NATS_CONSUMER_MAX_DOP`; `1` gives order within one pod. It applies to every consumer in the service, separately.
- Up to twice that many wait in memory (`NATS_SUBSCRIPTION_QUEUE_SIZE`). Their `AckWait` is already running.
- Controllers are singletons, so handlers of the same controller run in parallel on one object. Do not keep per-message state in fields.

## Consumers known only at runtime

When the subjects are not known until the service starts, implement `INatsDynamicConsumerSource` instead of writing attributes. The SDK calls it once at startup. This one attaches to every consumer of a stream whose name starts with `lane-`:

```csharp
using CLOOPS.NATS;
using YourApp.Controllers;

namespace YourApp.Lanes;

public class LaneSource(ICloopsNatsClient nats) : INatsDynamicConsumerSource
{
    public async ValueTask<IReadOnlyCollection<NatsDynamicConsumer>> GetConsumersAsync(CancellationToken ct = default)
    {
        var lanes = new List<NatsDynamicConsumer>();
        await foreach (var consumer in nats.JsContext.ListConsumersAsync("ORDERS", ct))
        {
            if (consumer.Info.Name.StartsWith("lane-") && consumer.Info.Config.FilterSubject is { } subject)
                lanes.Add(new NatsDynamicConsumer(
                    subject,
                    handlerType: typeof(LaneController),
                    handlerMethod: typeof(LaneController).GetMethod(nameof(LaneController.Handle))!,
                    consumerId: consumer.Info.Name)
                { MaxAttempts = 5 });
        }
        return lanes;
    }
}
```

Register it in `Program.cs`, before `RunAsync()`:

```csharp
app.builder.Services.AddNatsDynamicConsumerSource<LaneSource>();
```

- `NatsDynamicConsumer` has the same options as the attribute. Leave out `consumerId` for a core consumer (`IsDurable` is then `false`), and pass `queueGroupName` if you need one.
- `HandlerType` must be registered as that class, and `HandlerMethod` follows the rules above, without the attribute. One method can serve many subjects.
- A wrong signature throws where you create the object. `PayloadType` is read from it.
- No consumer in the service starts until every source has answered. A source has 30 seconds (`NATS_DYNAMIC_CONSUMER_DISCOVERY_TIMEOUT_SECONDS`). If it is late, throws or returns `null`, the service stops.
- Consumers added to NATS later are picked up at the next restart.

## Consumer interceptors

Interceptors run before every handler, for permission checks or to change a message. See [Consumer hooks](./consumer-hooks.md#interceptors).

## Consumer exception handlers

Exception handlers turn an exception thrown by a handler into a reply or a retry decision. See [Consumer hooks](./consumer-hooks.md#exception-handlers).

## Watching consumers

| Where | What |
| --- | --- |
| Log | `Subscribed to {Subject} ...` for each consumer that started, with its queue group or durable name |
| Log | `Can't process message ...`, `Message validation failed ...`, `Error occurred while executing a background task ...` for failures |
| [Metrics](./metrics.md) | Duration and outcome of each message, messages waiting and running, retries, terminations, dead letters |
| [Traces](./tracing.md) | A `<subject> process` span for each message, part of the sender's trace |
| [`/readyz`](./rest.md#readiness) | Only whether NATS is connected. It does not tell you that consumers run |

On core NATS, `NatsAck(false)` still counts as `status="success"`. Only an exception or a failed validation counts as `fail`.

## Troubleshooting

### My handler is never called

Look in the startup log for `Subscribed to <subject>`.

| Log | Cause and fix |
| --- | --- |
| `NATS consumers are disabled` | Set `ENABLE_NATS_CONSUMERS=True`, and `NATS_URL` must not be empty |
| `Cannot connect to NATS, retrying` | Wrong `NATS_URL` or `NATS_CREDS`. Consumers start once it connects |
| `Consumer ... does not start` | Its signature is wrong. The message says what. See [Writing a handler](#writing-a-handler) |
| Other consumers subscribed, this one did not, no error | It uses a JetStream option without a consumer id, or with an invalid value |
| It did subscribe | Another service shares its [queue group](#load-balancing-and-broadcasting); or the subject differs (case matters); or the NATS user may not subscribe to it, which only the **NATS server's** log shows, as `Subscription Violation` |
| It subscribed to a stream, but gets nothing | Compare the filter subject and the pending count in `nats consumer info <stream> <consumer>` |

### Other problems

| Symptom | Cause and fix |
| --- | --- |
| The app stops with `No service for type '...Controller' has been registered` | The class is not in a `*.Controllers` namespace, or it is [registered behind an interface](./controllers.md#controllers-and-interfaces) |
| The app stops with `No JetStream stream found` or `consumer not found` | [Create the stream and consumer](#_consumerid-optional) first |
| The app stops with `Duplicate consumer found for subject` | Two methods use the same subject. Keep one |
| `Can't process message ... Most likely the message is not of type` | The payload is not valid JSON for `T`, or an interceptor threw. The exception in the log tells which |
| A caller times out although the handler ran | The `NatsAck` has no reply, the handler threw, or the consumer is durable |
| Messages are handled twice | The handler is slower than `AckWait`: set `HeartbeatFor`. It can always happen after a crash, so guard the work with the [inbox](./inbox.md) |

To make messages survive crashes, read [Reliable Messaging](./reliable-messaging.md).

---

[Back to documentation index](./README.md)
