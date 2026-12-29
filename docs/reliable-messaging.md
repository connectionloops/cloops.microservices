# Reliable Messaging

Three patterns keep a message from being lost or handled twice when something crashes. Each solves one problem, and you can use them separately.

| I need ... | Use ... |
| --- | --- |
| my event published if, and only if, my data was saved | [Outbox](./outbox.md), in the service that publishes |
| a message that arrives twice to be handled once | [Inbox](./inbox.md), in the service that consumes |
| a message that keeps failing to be kept, with its error, so I can replay it | [Dead letters](./dead-letters.md), on the consumer |

New to all this? Read the stories, then run the [complete sample](#complete-sample).

## What goes wrong without them

A shop has two parts. *Orders* saves an order and publishes `orders.created`. *Billing* receives that event and adds the amount to the customer's balance.

**Saved, but never announced.** Orders commits Ada's order. The pod is killed before it publishes the event. The order exists, but Billing never hears of it, and Ada is never charged. → *Outbox*

**Announced, but rolled back.** So you publish first and commit after. Now the commit fails. Ada is charged for an order that does not exist. → *Outbox*

**Handled twice.** Billing adds 20 to Ada's balance. The pod dies before it can tell NATS that it is done, so NATS delivers the message again. Ada pays 40. → *Inbox*

**Failed forever, and nobody knows.** Bob has no billing account, so his message fails every time. After five attempts the consumer gives up, and the message is not delivered again. The only trace is a line in a log. → *Dead letters*

Retrying more often does not help with the first three. A crash can always fall between two steps, unless both steps are one database transaction. A retry loop of your own around a stream publish can even [store the event twice](./calling-services.md#do-not-write-your-own-retry-loop).

## How they fit together

```mermaid
flowchart TD
    subgraph T1[One transaction in Orders]
        A[Save the order] --> B[Save the event in the outbox]
    end
    B -->|after the commit| S[(ORDERS stream)]
    S --> H{Billing: in the inbox already?}
    H -->|yes| K[Skip and ack]
    subgraph T2[One transaction in Billing]
        W[Record in the inbox] --> C[Charge the customer]
    end
    H -->|no| W
    C -->|commit| K2[Ack]
    C -->|fails: roll back| R{Attempts left?}
    R -->|yes| S
    R -->|no| D[(DLQ stream)]
    D -->|you fix the cause, then replay| S
```

1. The **outbox** saves the event in the same transaction as the order. The SDK publishes it after the commit, and tries again until a stream has it.
2. The **inbox** records the message in the same transaction as the charge. A second delivery finds the record and does nothing.
3. The **dead letter** keeps a message that failed for good. You fix the cause and replay it. Only the consumer that failed gets it.

The outbox and dead letters deliver a message *at least* once, so they can deliver it twice. The inbox makes the effect happen once.

## When you do not need them

Each one adds a table or a stream to look after. Leave out what you do not need.

- **No outbox** if you publish without saving anything, or if losing an event now and then is fine, such as "user is typing". Publish directly.
- **No inbox** if handling a message twice gives the same result. Setting a status to `paid` twice is harmless. Adding 20 twice is not.
- **No inbox** if your data has a natural unique key, such as `payment_id`. A unique constraint is simpler and never expires.
- **No dead letters** if an old message is worthless, such as a position that is replaced every second.
- **None of them** for request-reply. The caller is waiting, sees the error, and can ask again.

The outbox and inbox need [SQL Server or PostgreSQL](./mssql.md). Dead letters need only NATS.

## Complete sample

Both halves of the shop in one service, for PostgreSQL. In real life they are often two services, and nothing in the code changes.

### 1. Create the streams and the consumer

The SDK does not create them:

```bash
nats stream add ORDERS --subjects "orders.>,replay.ORDERS.>" --max-age 14d --defaults
nats stream add DLQ --subjects "dlq.>" --max-age 30d --dupe-window 5m --defaults
nats consumer add ORDERS billing --pull --wait 30s \
  --filter orders.created --filter "replay.ORDERS.billing.*" --defaults
```

The `replay.` subjects are for [replays](./dead-letters.md#why-replay-needs-its-own-subject).

### 2. Write the service

[Install the SDK](./installation.md), and [copy the `migrations` folder to the output](./migrations.md#quick-start).

`migrations/001.create.shop.sql` (on SQL Server, write `uniqueidentifier` instead of `uuid`):

```sql
CREATE TABLE orders (id uuid PRIMARY KEY, customer varchar(100) NOT NULL, amount decimal(18, 2) NOT NULL);
CREATE TABLE accounts (customer varchar(100) PRIMARY KEY, balance decimal(18, 2) NOT NULL);
```

`Program.cs`:

```csharp
using CLOOPS.microservices;

await new App().RunAsync();
```

`Messages.cs`:

```csharp
namespace shop.messages; // not in "services": the SDK would register these records in DI, and startup would fail

public record NewOrder(string Customer, decimal Amount);
public record OrderCreated(Guid Id, string Customer, decimal Amount);
```

`OrderService.cs` saves the order and the event together:

```csharp
using CLOOPS.microservices;
using shop.messages;

namespace shop.services;

public class OrderService(IDB db, IOutbox outbox)
{
    public Task<Guid> CreateAsync(NewOrder order, CancellationToken ct) => db.RunInTransaction(async transaction =>
    {
        var id = Guid.CreateVersion7();
        await transaction.ExecuteNonQueryAsync(
            "INSERT INTO orders (id, customer, amount) VALUES (@id, @customer, @amount)",
            DB.pars(("@id", id), ("@customer", order.Customer), ("@amount", order.Amount)), cancellationToken: ct);

        await outbox.EnqueueAsync(transaction, "orders.created", new OrderCreated(id, order.Customer, order.Amount), ct);
        return id;
    }, ct);
}
```

`BillingController.cs` charges once, and gives up after three attempts:

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;
using shop.messages;

namespace shop.controllers;

public class BillingController(IDB db, IInbox inbox, ILogger<BillingController> logger)
{
    [NatsConsumer("orders.created", "billing", MaxAttempts = 3, RetryBackoff = "1s,5s", DeadLetter = "dlq.billing")]
    public async Task<NatsAck> Charge(NatsMsg<OrderCreated> msg, CancellationToken ct)
    {
        var order = msg.Data!;
        await db.RunInTransaction(async transaction =>
        {
            if (!await inbox.TryRecordAsync(transaction, msg, ct))
            {
                logger.LogInformation("Order {Id} was charged before, skipping", order.Id);
                return false;
            }

            var updated = await transaction.ExecuteNonQueryAsync(
                "UPDATE accounts SET balance = balance + @amount WHERE customer = @customer",
                DB.pars(("@amount", order.Amount), ("@customer", order.Customer)), cancellationToken: ct);
            if (updated == 0) throw new InvalidOperationException("The customer has no account");
            return true;
        }, ct);

        return new NatsAck(true);
    }
}
```

`ShopEndpoints.cs` takes orders and replays what failed. For more control, see [these endpoints](./dead-letters.md#look-at-them-and-replay-them).

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.AspNetCore.Http;
using shop.messages;
using shop.services;

namespace shop.Rest;

public class ShopEndpoints(OrderService orders, ICloopsNatsClient nats)
{
    [RestEndpoint(RestHttpMethod.Post, "/orders", RestAuth.Required)]
    public async Task<IResult> Create(HttpContext context, CancellationToken ct)
    {
        var order = await context.Request.ReadFromJsonAsync<NewOrder>(ct);
        return Results.Ok(new { id = await orders.CreateAsync(order!, ct) });
    }

    [RestEndpoint(RestHttpMethod.Post, "/admin/replay-billing", RestAuth.Required)]
    public async Task<IResult> Replay(CancellationToken ct) =>
        Results.Ok(new { replayed = await new NatsDeadLetterQueue(nats, "dlq.billing").ReplayAllAsync(ct: ct) });
}
```

### 3. Run it

```bash
export NATS_URL=nats://localhost:4222 CNSTR=postgres://postgres:pgpass@localhost:5432/shop
export ENABLE_OUTBOX=True ENABLE_INBOX=True ENABLE_NATS_CONSUMERS=True
export INBOX_RETENTION_DAYS=35      # longer than the 30 days of the DLQ stream
export REST_API_SECRET=local-secret
dotnet run
```

### 4. Watch it fail and recover

In a second terminal. Ada has an account and Bob does not:

```bash
export CNSTR=postgres://postgres:pgpass@localhost:5432/shop
psql $CNSTR -c "INSERT INTO accounts VALUES ('ada', 0)"

order() { curl -X POST localhost:8080/orders -H "Authorization: Bearer local-secret" --json "$1"; }
order '{"customer":"ada","amount":20}'
order '{"customer":"bob","amount":50}'
```

Ada's balance is 20 at once. Bob's message fails three times in about six seconds, and then waits in the DLQ stream:

```bash
nats stream get DLQ 1    # the order, and in the headers: The customer has no account
```

Fix the cause, then replay:

```bash
psql $CNSTR -c "INSERT INTO accounts VALUES ('bob', 0)"
curl -X POST localhost:8080/admin/replay-billing -H "Authorization: Bearer local-secret"
psql $CNSTR -c "SELECT * FROM accounts"    # ada 20, bob 50
```

## Next steps

- [Outbox](./outbox.md), [inbox](./inbox.md) and [dead letters](./dead-letters.md): guarantees, limits and a runbook for each
- [Retries and long handlers](./consumer.md#retries-and-long-handlers)
- [Back to documentation index](./README.md)
