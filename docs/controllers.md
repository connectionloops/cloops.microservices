# Controllers

A controller is a class that holds your [NATS consumers](./consumer.md). It takes a message, calls a [service](./services.md), and returns the outcome. Keep it that thin.

```csharp
using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta;
using NATS.Client.Core;
using YourApp.Messages;
using YourApp.Services;

namespace YourApp.Controllers;

public class OrderController(OrderService orders)
{
    [NatsConsumer("orders.create")]
    public async Task<NatsAck> Create(NatsMsg<CreateOrder> msg, CancellationToken ct = default)
        => new NatsAck(true, await orders.CreateAsync(msg.Data!, ct));

    [NatsConsumer("orders.cancel")]
    public async Task<NatsAck> Cancel(NatsMsg<CancelOrder> msg, CancellationToken ct = default)
    {
        await orders.CancelAsync(msg.Data!.OrderId, ct);
        return new NatsAck(true);
    }
}
```

The SDK registers every class in a namespace ending with `Controllers`. It is created once, and all its handlers share that object, in parallel. Do not keep per-message data in fields.

One controller can have as many consumers as you like. Group them by subject area.

## What belongs where

| In the controller | In a service |
| --- | --- |
| `NatsMsg<T>`, headers, subjects | Plain C# parameters and results |
| Choosing the `NatsAck` | Business rules, database and HTTP calls |

This lets you test the rules without NATS, and use them from a [REST endpoint](./rest.md) or a [background job](./background-jobs.md) too.

Do not repeat permission checks and `try`/`catch` in every controller. Use [consumer hooks](./consumer-hooks.md).

## Controllers and interfaces

**Do not put an interface for a controller next to it.** This stops the app at startup:

```csharp
namespace YourApp.Controllers;

public interface IPaymentController;

public class PaymentController : IPaymentController
{
    [NatsConsumer("payments.create")]
    public Task<NatsAck> Create(NatsMsg<string> msg, CancellationToken ct = default) => Task.FromResult(new NatsAck(true));
}
```

```text
System.InvalidOperationException: No service for type 'YourApp.Controllers.PaymentController' has been registered.
```

The SDK registers a class behind an interface from [its own namespace](./di.md#which-interface-is-used), and only behind that. Consumers, however, are looked up by class.

Nothing normally injects a controller, so leave the interface out. If you do need one, put it in another namespace: the controller is then registered as itself.

## Testing a controller

A controller is a plain class. Create it and call the method:

```csharp
[Fact]
public async Task Create_ReturnsTheNewOrder()
{
    var controller = new OrderController(new OrderService());
    var msg = new NatsMsg<CreateOrder>("orders.create", null, 0, null, new CreateOrder("Ada"), null);

    var ack = await controller.Create(msg);

    Assert.True(ack.IsAcknowledged);
    Assert.IsType<Order>(ack.Reply);
}
```

To test against a real server, see [Testing](./testing.md).

## Troubleshooting

See [My handler is never called](./consumer.md#my-handler-is-never-called) and [Unable to resolve service](./di.md#unable-to-resolve-service-for-type).

[Back to documentation index](./README.md)
