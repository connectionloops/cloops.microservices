# Inbox

The inbox remembers which messages were handled, in the same database transaction as the work. A second delivery then does nothing.

## The problem

NATS JetStream delivers a message *at least* once. Your handler adds 20 to Ada's balance, and the pod dies before NATS hears that it is done. NATS delivers the message again, and Ada pays 40.

With the inbox, the record and the work commit together:

```mermaid
flowchart LR
    M[Message arrives] --> Q{In the inbox already?}
    Q -->|yes| S[Skip and ack]
    Q -->|no| T
    subgraph T[Your transaction]
        R[Record it] --> W[Do the work]
    end
    T -->|commit| A[Ack]
    T -->|error: roll back both| N[Delivered again later]
```

It works on [SQL Server and PostgreSQL](./mssql.md).

You do not need it if handling a message twice gives the same result, or if the business has a natural unique key, such as `payment_id`. A unique constraint is simpler and lasts forever.

## Quick start

**1. Turn it on.** It needs `CNSTR`. The SDK creates its [table](#table):

```bash
ENABLE_INBOX=True
ENABLE_NATS_CONSUMERS=True   # or no handler runs
```

**2. Create the stream and a durable consumer.** The SDK does not:

```bash
nats stream add ORDERS --subjects "orders.>" --max-age 14d --defaults
nats consumer add ORDERS billing --pull --filter orders.created --defaults
```

**3. Record first, then work, in one transaction:**

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta; // NatsAck
using NATS.Client.Core;

namespace YourApp.Controllers;

public class BillingController(IDB db, IInbox inbox)
{
    [NatsConsumer("orders.created", "billing")]
    public async Task<NatsAck> Handle(NatsMsg<OrderCreated> msg, CancellationToken ct)
    {
        await db.RunInTransaction(async transaction =>
        {
            if (!await inbox.TryRecordAsync(transaction, msg, ct)) return false; // handled before

            await transaction.ExecuteNonQueryAsync(
                "INSERT INTO charges (order_id, amount) VALUES (@id, @amount)",
                DB.pars(("@id", msg.Data!.Id), ("@amount", msg.Data.Amount)), cancellationToken: ct);
            return true;
        }, ct);

        return new NatsAck(true); // also for a duplicate
    }
}
```

Two rules:

- **To have the message delivered again, throw** inside the transaction. Returning commits, and then the message counts as handled.
- **Use `transaction`, not `db`,** for all the work. Anything else is not rolled back with the record.

## What it guarantees

- The record commits or rolls back **with the work**. If the work fails, the next delivery does it.
- If two deliveries arrive at once, one does the work and the other waits for its outcome.
- **Only your database is covered.** An email or HTTP call inside the handler can still happen twice. Send the provider an idempotency key, or put the call behind the [outbox](./outbox.md).

## Which message is it?

`TryRecordAsync(transaction, msg)` picks the key for you:

- **Consumer:** the stream and durable consumer that delivered it. Two consumers of one message each handle it once and never wait for each other.
- **Message:** the subject plus `msg.GetStableId()`. That is the `Nats-Msg-Id` header, which stays the same when NATS redelivers, when a [dead letter](./dead-letters.md) is replayed *and* when an outbox publishes twice. Without the header it is the original stream, sequence and time, which does not cover a second publish.

A publisher that sets `Nats-Msg-Id` itself must never reuse a value for a different event on the same subject. The inbox would skip a message it never handled.

### Webhooks and other messages

A core NATS message has no durable consumer, so the call above throws an `ArgumentException` rather than guess. For those, for webhooks, and for a consumer without a durable name, pass both yourself:

```csharp
if (!await inbox.TryRecordAsync(transaction, "payment-webhook", payment.EventId, ct)) return false;
```

The name may have up to 250 characters, the ID up to 600. Neither may end in a space, because SQL Server ignores it when comparing.

## Retention

Entries are deleted after `INBOX_RETENTION_DAYS` (default 14), hourly and in small batches. A message that arrives again after that is handled again. So keep entries longer than all of these:

- **how long dead letters are kept**, since one can be replayed on its last day. That is the maximum age of the dead-letter stream. If it has none, set one;
- the stream's maximum age, if you ever replay the stream itself;
- the longest outage after which an outbox could publish again.

## Runbook: a message was skipped

The SDK does not log a skip, so log it yourself where `TryRecordAsync` returns `false`.

**1. Find the record.** The consumer is `<stream>/<consumer>`. The message is its `Nats-Msg-Id`, a space, and the subject. Without that header, the ID is `<stream>:<sequence>:<Unix ms>`:

```sql
SELECT * FROM cloops_inbox WHERE consumer = 'ORDERS/billing' AND message_id = '<Nats-Msg-Id> orders.created';
```

**2. Find out why it is there:**

- *The work was done at `handled_at`.* The skip is correct. Stop here.
- *The work was not done, and a different event has this ID.* The publisher reuses `Nats-Msg-Id`. Fix the publisher.
- *The work was not done, and it is the same event.* The handler returned instead of throwing, or it did the work outside `transaction`. Fix the handler.

**3. Handle it again,** once the cause is fixed. Delete the record, then replay the [dead letter](./dead-letters.md#look-at-them-and-replay-them) if there is one:

```sql
DELETE FROM cloops_inbox WHERE consumer = 'ORDERS/billing' AND message_id = '<Nats-Msg-Id> orders.created';
```

Without a dead letter, publish the message again with the same `Nats-Msg-Id`. Read it from its stream first:

```bash
nats stream get ORDERS 17
nats pub orders.created '<payload>' -H "Nats-Msg-Id:<Nats-Msg-Id>" --jetstream
```

**Every consumer of the subject gets this copy.** Those with an inbox recognise the ID and skip it. The others handle it again, and so does everyone if the message never had an ID. If the command prints `Duplicate: true`, the stream dropped it: wait until its duplicate window (2 minutes by default) has passed.

## Troubleshooting

| You see | Do this |
| --- | --- |
| `The inbox is off` | Set `ENABLE_INBOX=True` |
| `Not a JetStream message, so it has no consumer or stable ID` | Pass a [name and ID yourself](#webhooks-and-other-messages), or make the consumer durable |
| `Table cloops_inbox does not exist and could not be created` | Create it [yourself](#table) |
| A message is still handled twice | It arrived after the retention, was published twice without a `Nats-Msg-Id`, or the work ran outside `transaction` |

## Table

The SDK creates `cloops_inbox` in the same way as the [outbox table](./outbox.md#tables). To create it yourself:

**SQL Server** 2016 or later, with compatibility level 130 or higher:

```sql
CREATE TABLE cloops_inbox
(
    consumer   nvarchar(250) COLLATE Latin1_General_100_BIN2 NOT NULL,
    message_id nvarchar(600) COLLATE Latin1_General_100_BIN2 NOT NULL,
    handled_at datetime2(3) NOT NULL CONSTRAINT df_cloops_inbox_handled_at DEFAULT SYSUTCDATETIME(),
    CONSTRAINT pk_cloops_inbox PRIMARY KEY NONCLUSTERED (consumer, message_id),
    INDEX ix_cloops_inbox_handled_at CLUSTERED (handled_at)
);
```

**PostgreSQL:**

```sql
CREATE TABLE cloops_inbox
(
    consumer   text        NOT NULL,
    message_id text        NOT NULL,
    handled_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (consumer, message_id)
);
CREATE INDEX ix_cloops_inbox_handled_at ON cloops_inbox (handled_at);
```

---

[Back to documentation index](./README.md)
