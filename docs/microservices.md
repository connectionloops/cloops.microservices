# Introduction

`cloops.microservices` is a .NET SDK for services that talk to each other over [NATS](https://nats.io/). You write classes with your logic. The SDK handles connections, consumers, dependency injection, health checks, metrics and shutdown.

Want to try it first? [Build a consumer](./first-consumer.md) in a few minutes.

## Do you need microservices?

A microservice owns one part of the business, with its own data and its own deployment. Other services reach it only through messages.

| You gain | You pay |
| --- | --- |
| Teams release on their own | Calls cross the network: slower, and they can fail |
| You scale only the busy part | No single database transaction across services |
| A failure stays in one service | Following a request needs [tracing](./tracing.md) |
| A smaller codebase to understand | Messages are contracts you cannot change freely |

Split when parts really need to be released, scaled or owned separately. For a small app with one team, one service is simpler. This SDK works well for that too.

## How services talk

There are three ways. Choose per message, not per service.

| | Request-reply | Publish-subscribe | Streams (JetStream) |
| --- | --- | --- | --- |
| **Use it when** | You need the answer to continue | Others may want to know, and missing one is fine | The message must not be lost |
| **Example** | "Give me order 42" | "Price changed", to refresh a screen | "Order placed", so it gets billed |
| **Receiver is down** | The caller gets an error or timeout | The message is lost | It waits, and is delivered later |
| **Receiver fails** | The caller gets an error or timeout | The message is lost | It is retried |
| **Can arrive twice** | No | No | Yes: [handle that](./inbox.md) |
| **Extra setup** | None | None | A stream and a consumer on the server |

Two questions decide it:

1. **Does the sender need an answer now?** Use request-reply.
2. **If not, does it matter when a message is lost?** If yes, use a stream. If no, publish-subscribe is enough.

When a message must be sent if, and only if, a database change is saved, also use the [outbox](./outbox.md).

To send, see [Calling other services](./calling-services.md). To receive, see [Consumers](./consumer.md).

### Prefer events for side effects

Suppose placing an order must also send an email and update stock. If the order service calls both, it has to know them, and it fails when they fail. If it publishes `orders.created` instead, others react on their own, and you can add a fourth service without touching the first.

The price is that the others catch up a moment later. Do not use events where the user must see the result at once.

## Messages are contracts

Several services depend on each message, so define them once, in a shared package, with validation. See [Schema](./schema.md).

## Next

1. [Installation](./installation.md)
2. [Your first consumer](./first-consumer.md)
3. [Dependency injection](./di.md)

[Back to documentation index](./README.md)
