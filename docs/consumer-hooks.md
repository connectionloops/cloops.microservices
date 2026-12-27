# Consumer Hooks

A hook runs around **every** `[NatsConsumer]` method in the service, so shared rules live in one place.

| Hook | Runs | Use it to |
| --- | --- | --- |
| [Interceptor](#interceptors) | Before the handler | Check permissions or tenants, normalise the payload |
| [Exception handler](#exception-handlers) | After the handler throws, or the payload fails validation | Turn an exception into an error reply or a retry decision |

The order for each message is: read the payload, run the interceptors, [validate](./schema.md#validation), run the handler, and run the exception handlers if something failed.

## Registering

Hooks are not found by namespace. Register them in `Program.cs`, between `new App()` and `RunAsync()`:

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS;
using YourApp.Hooks;

var app = new App();
app.builder.Services.AddNatsConsumerInterceptor<OrderAccessInterceptor>();
app.builder.Services.AddNatsConsumerExceptionHandler<DomainExceptionHandler>();
await app.RunAsync();
```

Hooks of the same kind run in the order you register them. They are singletons and can inject anything in the container.

Put them in a namespace such as `YourApp.Hooks`. In a `Services` namespace they would be registered a second time, on their own.

## Interceptors

This one lets a user read only their own orders, and trims the id before the handler sees it:

```csharp
using CLOOPS.NATS;
using YourApp.Messages;
using YourApp.Services;

namespace YourApp.Hooks;

public sealed class OrderAccessInterceptor(OrderAccessService access) : INatsConsumerInterceptor
{
    public async ValueTask<NatsConsumerInterceptorResult> InterceptAsync(
        NatsConsumerInterceptorContext context, CancellationToken ct = default)
    {
        if (context.PayloadType != typeof(GetOrder))
            return NatsConsumerInterceptorResult.Continue();

        var order = context.GetMessage<GetOrder>().Data;
        var userId = context.Headers is { } headers && headers.TryGetValue("x-user-id", out var value)
            ? value.ToString()
            : null;

        if (order is null || userId is null || !await access.CanReadAsync(userId, order.OrderId, ct))
            return NatsConsumerInterceptorResult.Reject(
                reason: $"User {userId} may not read order {order?.OrderId}",
                reply: new ErrorReply("FORBIDDEN", "You may not read this order"));

        context.ReplaceData(order with { OrderId = order.OrderId.Trim() });
        return NatsConsumerInterceptorResult.Continue();
    }
}
```

> **A header is only a claim.** Any caller can write any `x-user-id`. Trust one only if every caller that may publish to the subject is trusted. For browsers, take the user from the subject: see [JWT auth for UI](./ui-jwt-auth.md).

`Continue()` goes on to the next interceptor, then the handler. `Reject(...)` stops: neither runs.

### What a reject does

| | JetStream (durable) | Core NATS |
| --- | --- | --- |
| `Reject(reason)` | Terminated: not delivered again | Dropped |
| `shouldRetryDelivery: true` | Delivered again at once. `RetryBackoff` and `MaxAttempts` do not apply | Ignored |
| `reply: ...` | Ignored | Sent to the caller. Without it, a requester waits until its timeout |

With [`DeadLetter`](./consumer.md#dead-letters) set, a message that would be terminated is stored there first.

Each reject logs a warning with the subject, the reason and the flags.

### Changing the message

| Method | Replaces |
| --- | --- |
| `context.ReplaceData(payload)` | The payload. Subject, headers and reply subject stay |
| `context.ReplaceMessage(msg)` | The whole `NatsMsg<T>` |

The new payload must have the handler's payload type, or the call throws. Validation runs on the replaced payload.

### Limits

- **Keep interceptors fast.** Each consumer runs them one message at a time, before its parallel workers. One that takes 10 ms caps that consumer at 100 messages a second in each pod.
- **An interceptor that throws does not reach the exception handlers.** The error is logged as `Can't process message ...`. A core message is dropped. A durable one is delivered again after `AckWait`, without end unless the server's `MaxDeliver` or a `DeadLetter` with `MaxAttempts` stops it.
- Interceptors run before the handler's trace span and duration metric, so neither includes them.

## Exception handlers

With this in place, handlers can throw instead of each having its own `try`/`catch`:

```csharp
using CLOOPS.NATS;
using CLOOPS.NATS.Meta;
using YourApp.Messages;

namespace YourApp.Hooks;

public sealed class DomainExceptionHandler : INatsConsumerExceptionHandler
{
    public ValueTask<NatsAck?> HandleExceptionAsync(
        NatsConsumerExceptionContext context, CancellationToken ct = default)
    {
        NatsAck? ack = context.Exception switch
        {
            // The caller's mistake: answer it, and do not retry.
            ArgumentException e => new NatsAck(false, new ErrorReply("BAD_REQUEST", e.Message), _shouldRetryDelivery: false),

            // Not ours: let the next handler, or the SDK, decide.
            _ => null
        };
        return ValueTask.FromResult(ack);
    }
}
```

The first handler that returns a `NatsAck` wins. If all return `null`, the SDK does what it does [without a handler](./consumer.md#what-each-result-does).

### What the returned `NatsAck` does

| You return | JetStream (durable) | Core NATS |
| --- | --- | --- |
| `new NatsAck(true)` | Acked: done | Nothing |
| `new NatsAck(false)` | Delivered again at once, or after `AckOpts.NakDelay`. `RetryBackoff` and `MaxAttempts` are skipped | Nothing |
| `new NatsAck(false, _shouldRetryDelivery: false)` | Terminated, and dead-lettered if `DeadLetter` is set | Nothing |
| Any of them with a reply | Reply ignored | Reply sent if the caller waits for one |

> To keep `RetryBackoff` and `MaxAttempts` working for an exception, return `null` for it. A plain `new NatsAck(false)` retries at once and without a limit.

### Validation failures

A payload that fails its own `Validate()` also comes here, with `context.IsValidationFailure` set to `true`. The handler never ran. `context.Exception` is what `Validate()` threw.

On JetStream, asking for a retry of such a message terminates it instead, because it cannot become valid. A payload that is not readable JSON does **not** come here: see [failures](./consumer.md#what-each-result-does).

### An error stays visible

Returning `new NatsAck(true)` for an exception settles the message, but does not hide the error:

- The exception is logged at `Warning`, with the consumer, the hook and the result.
- The [duration metric](./metrics.md) counts the message as `status="fail"`, and the trace span is marked as failed.

If an exception handler itself throws, that is logged at `Error` and the next one runs with the original exception. Cancellation at shutdown is never passed to exception handlers.

On the ack that was applied, `IsExceptionMapped`, `MappedException` and `MappedByHandlerType` record where it came from. The SDK sets them for its own use; you do not need to.

## What the context tells you

Both contexts have these members:

| Member | Meaning |
| --- | --- |
| `MatchedSubject` | The subject in `[NatsConsumer]`, such as `orders.*.get` |
| `Subject` | The message's real subject, such as `orders.42.get` |
| `PayloadType` | The `T` of the handler's `NatsMsg<T>` |
| `GetMessage<T>()` | The typed message. Throws if `T` is not `PayloadType` |
| `Message` | The same message as an `object` |
| `RawData` | The original bytes. `ReplaceData` does not change them |
| `Headers`, `ReplyTo` | From the message |
| `HandlerType`, `HandlerMethod` | The controller class and method. Use them to read your own attributes |
| `IsJetStream` | `false` on core NATS |
| `JetStream` | [Delivery details](#delivery-details), or `null` on core NATS |

The exception context adds `Exception` and `IsValidationFailure`.

An interceptor's result has `ShouldContinue`, `ShouldRetryDelivery`, `Reason` and `Reply`, which is what your tests check.

### Delivery details

| `context.JetStream` member | Meaning |
| --- | --- |
| `NumDelivered` | Attempt number, starting at 1 |
| `IsRedelivery` | `NumDelivered` is above 1 |
| `NumPending` | Messages still waiting for this consumer |
| `StreamSequence`, `ConsumerSequence` | Sequence numbers, useful in logs |
| `Timestamp` | When the stream stored the message |
| `Stream`, `Consumer`, `Domain` | Where it came from. `Domain` can be `null` |

```csharp
logger.LogWarning("Order message {Sequence} failed on attempt {Attempt}",
    context.JetStream?.StreamSequence, context.JetStream?.NumDelivered ?? 1);
```

Do not build a retry limit from `NumDelivered`. Set [`MaxAttempts`](./consumer.md#retries-and-long-handlers) instead.

## Testing hooks

Both contexts have public constructors, so a test needs no NATS server:

```csharp
[Fact]
public async Task BadInput_IsAnsweredAndNotRetried()
{
    var context = new NatsConsumerExceptionContext(
        matchedSubject: "orders.get",
        payloadType: typeof(GetOrder),
        handlerType: typeof(OrderController),
        handlerMethod: typeof(OrderController).GetMethod(nameof(OrderController.Get))!,
        message: new NatsMsg<GetOrder>(
            subject: "orders.get", replyTo: "inbox", size: 0, headers: null,
            data: new GetOrder("42"), connection: null, flags: default),
        exception: new ArgumentException("bad id"),
        rawData: null);

    var ack = await new DomainExceptionHandler().HandleExceptionAsync(context);

    Assert.False(ack!.ShouldRetryDelivery);
    Assert.Equal("BAD_REQUEST", Assert.IsType<ErrorReply>(ack.Reply).Code);
}
```

`message` must be a `NatsMsg<T>` of `payloadType`, or the constructor throws `ArgumentException`. Two optional arguments follow: `jetStream`, to simulate a durable delivery, and `isValidationFailure`, which needs `jetStream` too (pass `null` for core NATS).

`NatsConsumerInterceptorContext` takes the same arguments without `exception` and `isValidationFailure`.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| The hook never runs | It is not registered, or it is registered after `RunAsync()` |
| Startup fails with `Unable to resolve service` | Something the hook injects is not registered. See [DI](./di.md#unable-to-resolve-service-for-type) |
| Your error reply never arrives | The consumer is durable. JetStream has no caller to answer |
| Log says `Interceptor requested NatsMsg<...>` | `GetMessage<T>()` was called for another consumer's payload. Check `PayloadType` first |
| One consumer became slow after adding an interceptor | Interceptors run one message at a time. Cache what they look up |

[Back to documentation index](./README.md)
