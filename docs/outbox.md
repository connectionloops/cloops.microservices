# Outbox and Inbox

- **Outbox:** save an event in the same database transaction as your data. The SDK publishes it to JetStream afterwards, so a crash can never lose it or announce something that was rolled back.
- **Inbox:** remember which messages were handled, in the same transaction as the work, so a second delivery does nothing.

Both work on [SQL Server and PostgreSQL](./mssql.md). Use them together: the outbox delivers *at least* once, and the inbox makes the effect happen once.

## Quick start

```bash
ENABLE_OUTBOX=True   # in the service that publishes; needs CNSTR and NATS_URL
ENABLE_INBOX=True    # in the service that consumes; needs CNSTR and NATS_URL
ENABLE_NATS_CONSUMERS=True   # in the service that consumes, or no handler runs
```

Create the stream and its durable consumer first; the SDK does not. This example needs a stream that captures `orders.created`, with a durable consumer named `billing`.

**Publish.** `IOutbox` takes the open transaction, a subject that a stream captures, and the payload:

```csharp
using CLOOPS.microservices;

public class OrderService(IDB db, IOutbox outbox)
{
    public Task<Guid> CreateAsync(decimal amount, CancellationToken ct) => db.RunInTransaction(async transaction =>
    {
        var id = Guid.CreateVersion7();
        await transaction.ExecuteNonQueryAsync(
            "INSERT INTO orders (id, amount) VALUES (@id, @amount)",
            DB.pars(("@id", id), ("@amount", amount)), cancellationToken: ct);

        await outbox.EnqueueAsync(transaction, "orders.created", new OrderCreated(id, amount), ct);
        return id;
    }, ct);
}
```

A subject may have up to 500 characters. With a subject builder, pass its `SubjectName`.

**Consume.** `IInbox` says whether this is the first time:

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta; // NatsAck
using NATS.Client.Core;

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

To make NATS deliver the message again, **throw** inside the transaction. Returning commits, and then the message counts as handled.

## Outbox

### What it guarantees

- **Commit means published, at least once.** That holds if the pod dies at any point, NATS or the database is down for hours, or the service shuts down. Rollback means never published.
- **Twice is possible.** If a pod dies after publishing but before removing the event, it is published again with the same `Nats-Msg-Id`. The stream drops that copy within its duplicate window (2 minutes by default). After that, the consumer needs an inbox.
- **The payload is what the NATS client would send**, serialized when you enqueue it. The trace context is saved too, so the consumer's logs and spans join the original request's [trace](./tracing.md).

### Order

Events are published in the order they were saved, **if the first transaction committed before the second one enqueued its event**. For two changes to the same row that is always so when you change the row *before* you enqueue: the row lock makes the second transaction wait.

Order is not kept:

- between transactions that overlap: the first to commit usually goes first;
- when a stream refuses an event: from the first refusal on, later events overtake it, also those on the same subject.

A short interruption does not change the order. While NATS is unreachable, nothing is tried. When a stream exists but nothing in the batch is answered, for example while it elects a new leader, the batch keeps its place and is tried again every second. After 10 seconds without any answer, those events are treated as refused, so that one dead stream cannot stop the others. If other events in the same batch are accepted, that happens at once.

Consumers that run several handlers at once, or retry, lose the order anyway. If it matters, put a version or timestamp in the payload and ignore older ones.

### Timing and scale

The pod that commits publishes right away, normally within milliseconds; commits in quick succession share a batch. Every pod also looks every 5 seconds for events left behind by a pod that died.

One pod publishes at a time, 100 events per batch, using a lock in the database. While it waits for NATS it holds no row locks, so your inserts are never blocked. Published events are deleted, so the table stays small.

A transaction or snapshot that stays open for a long time, such as a big report or a forgotten session, stops the database from cleaning up deleted rows. The dispatcher must then step over them and gets slower, until it ends. This happens on PostgreSQL, and on SQL Server with snapshot isolation.

As a guide, one laptop running everything in containers published about 13,000 events of 1 KB per second from PostgreSQL and 5,000 from SQL Server, also with 200,000 waiting.

### Events NATS does not accept

An event is refused if, for example, no stream captures its subject or it is too large. It does not hold up the others and is never dropped:

- It is set aside and retried after a second, then 2, then 4, up to every 5 minutes, forever. Between commits, the dispatcher looks only every 5 seconds.
- Each failure is logged as an error, and stored in the row's `last_error`.

Fix the cause, such as a missing stream, and the event goes out within 5 minutes. If it can never succeed, delete the row:

```sql
SELECT id, subject, attempts, last_error, created_at FROM cloops_outbox WHERE attempts > 0;
```

### Watch it

| Metric | Type | Meaning |
| --- | --- | --- |
| `outbox_oldest_age` | Gauge, seconds | Age of the oldest event. **Alert on this one**, for example above 5 minutes |
| `outbox_backlog` | Gauge | Events waiting |
| `outbox_published_total` | Counter | Events stored by a stream |
| `outbox_failures_total` | Counter | Failed attempts |

Every pod reports the same two gauges, every 15 seconds. Use `max`, not `sum`.

### Limits

- JetStream only. An event on a subject without a stream stays in the table.
- Use the transaction of the `CNSTR` database. The dispatcher reads no other.
- Services that use the same table publish each other's events, so they must use the same NATS account. To separate them, give each its own default schema (`Search Path` on PostgreSQL). Each table then has its own dispatcher.
- Each batch holds one pooled connection until NATS answers, up to 20 seconds if it does not. New events wait for that batch, so a stream that never answers makes them up to 5 seconds late now and then.

## Inbox

### Which message is it?

`TryRecordAsync(transaction, msg)` picks the key for you:

- **Consumer:** the stream and durable consumer that delivered it. Two consumers of one message each handle it once and never wait for each other.
- **Message:** the subject plus `msg.GetStableId()`. That is the `Nats-Msg-Id` header, which stays the same when NATS redelivers, when a dead letter is replayed *and* when an outbox publishes twice. Without the header it is the original stream, sequence and time, which does not cover a second publish.

A publisher that sets `Nats-Msg-Id` itself must never reuse a value for a different event on the same subject, or the inbox skips a message it never handled.

A core NATS message has no durable consumer, so this call throws an `ArgumentException` rather than guess. For those, for webhooks, and for a consumer without a durable name, pass both yourself:

```csharp
if (!await inbox.TryRecordAsync(transaction, "payment-webhook", payment.EventId, ct)) return false;
```

Neither may end in a space, because SQL Server ignores it when comparing.

### What it guarantees

- The record commits or rolls back **with the work**. If the work fails, the next delivery does it.
- If two deliveries arrive at once, one does the work and the other waits for its outcome.
- **Only your database is covered.** An email or HTTP call inside the handler can still happen twice. Send the provider an idempotency key, or put the call behind the outbox.
- If the business has a natural unique key, such as `payment_id`, a unique constraint on it is simpler and lasts forever.

### Retention

Entries are deleted after `INBOX_RETENTION_DAYS` (default 14), hourly and in small batches. A message that arrives again after that is handled again, so keep it longer than all of these:

- **how long dead letters are kept**, since one can be replayed on its last day: the maximum age of the dead-letter stream. If that stream has no maximum age, set one;
- the stream's maximum age, if you ever replay the stream itself;
- the longest outage after which an outbox could publish again.

To replay on purpose, first delete the consumer's rows from `cloops_inbox`.

## Tables

The SDK creates `cloops_outbox` and `cloops_inbox` at startup, after your [migrations](./migrations.md), when the feature is on and its table is missing. Pods starting together take turns through the migration lock. It does not depend on `ENABLE_MIGRATIONS` and writes nothing to the migration journal.

If the app's database user may not create tables, startup fails and says so. Add the script to your own migrations, or run it by hand. The user then only needs to select, insert, update and delete.

### SQL Server

Needs 2016 or later, with compatibility level 130 or higher.

```sql
CREATE TABLE cloops_outbox
(
    id          bigint IDENTITY  NOT NULL CONSTRAINT pk_cloops_outbox PRIMARY KEY,
    message_id  uniqueidentifier NOT NULL,
    subject     nvarchar(500)    NOT NULL,
    payload     varbinary(max)   NOT NULL,
    traceparent varchar(55)      NULL,
    created_at  datetime2(3)     NOT NULL CONSTRAINT df_cloops_outbox_created_at DEFAULT SYSUTCDATETIME(),
    due_at      datetime2(3)     NOT NULL CONSTRAINT df_cloops_outbox_due_at DEFAULT '19700101',
    attempts    int              NOT NULL CONSTRAINT df_cloops_outbox_attempts DEFAULT 0,
    last_error  nvarchar(1000)   NULL,
    INDEX ix_cloops_outbox_due_at (due_at, id)
);

CREATE TABLE cloops_inbox
(
    consumer   nvarchar(250) COLLATE Latin1_General_100_BIN2 NOT NULL,
    message_id nvarchar(600) COLLATE Latin1_General_100_BIN2 NOT NULL,
    handled_at datetime2(3) NOT NULL CONSTRAINT df_cloops_inbox_handled_at DEFAULT SYSUTCDATETIME(),
    CONSTRAINT pk_cloops_inbox PRIMARY KEY NONCLUSTERED (consumer, message_id),
    INDEX ix_cloops_inbox_handled_at CLUSTERED (handled_at)
);
```

### PostgreSQL

```sql
CREATE TABLE cloops_outbox
(
    id          bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    message_id  uuid        NOT NULL,
    subject     text        NOT NULL,
    payload     bytea       NOT NULL,
    traceparent text        NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    due_at      timestamptz NOT NULL DEFAULT 'epoch',
    attempts    int         NOT NULL DEFAULT 0,
    last_error  text        NULL
);
CREATE INDEX ix_cloops_outbox_due_at ON cloops_outbox (due_at, id);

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
