# Outbox

The outbox saves an event in the same database transaction as your data. The SDK publishes it to JetStream after the commit.

## The problem

You save an order, then publish `orders.created`. These are two steps, and the pod can die between them:

- **Commit, then publish:** the order exists, but nobody ever hears of it.
- **Publish, then commit:** if the commit fails, you announced an order that does not exist.

With the outbox there is only one step. The order and its event are saved together, or not at all:

```mermaid
flowchart LR
    subgraph T[Your transaction]
        A[INSERT order] --> B[INSERT event into cloops_outbox]
    end
    B -->|commit| C[SDK reads the event]
    C -->|publish| D[(JetStream)]
    D -->|stored| E[SDK deletes the event]
    D -->|refused or no answer| C
```

It works on [SQL Server and PostgreSQL](./mssql.md). An event can be published twice, so consumers often need an [inbox](./inbox.md). To see everything working together, run the [complete sample](./reliable-messaging.md#complete-sample).

## Quick start

**1. Turn it on.** It needs `CNSTR` and `NATS_URL`. The SDK creates its [table](#tables):

```bash
ENABLE_OUTBOX=True
```

**2. Create a stream** that captures the subject. The SDK does not:

```bash
nats stream add ORDERS --subjects "orders.>" --max-age 14d --defaults
```

**3. Enqueue inside your transaction:**

```csharp
using CLOOPS.microservices;

namespace YourApp.Services;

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

**4. Alert** on [`outbox_oldest_age`](#watch-it).

## What it guarantees

- **Commit means published, at least once.** That holds if the pod dies at any point, NATS or the database is down for hours, or the service shuts down.
- **Rollback means never published.**
- **Twice is possible.** If a pod dies after publishing but before deleting the event, it is published again with the same `Nats-Msg-Id`. The stream drops that copy within its duplicate window (2 minutes by default). After that, the consumer needs an [inbox](./inbox.md).
- **The payload is what the NATS client would send**, serialized when you enqueue it. The trace context is saved too, so the consumer's logs and spans join the original request's [trace](./tracing.md).

The pod that commits publishes right away, normally within milliseconds. Every pod also looks every 5 seconds for events left behind by a pod that died.

## When NATS does not accept an event

An event is refused if, for example, no stream captures its subject or it is too large. It is never dropped, and it does not hold up the others.

- It is retried after a second, then 2, then 4, up to every 5 minutes, forever. Between commits, the SDK looks only every 5 seconds.
- Each failure is logged as an error, and stored in the row's `last_error`.

While NATS is unreachable, nothing is tried. The events wait in their place.

## Watch it

| Metric | Type | Meaning |
| --- | --- | --- |
| `outbox_oldest_age` | Gauge, seconds | Age of the oldest event. **Alert on this one**, for example above 5 minutes |
| `outbox_backlog` | Gauge | Events waiting |
| `outbox_published_total` | Counter | Events stored by a stream |
| `outbox_failures_total` | Counter | Failed attempts |

Every pod reports the same two gauges, every 15 seconds. Use `max`, not `sum`. For example:

```yaml
- alert: OutboxStuck
  expr: max by (job) (outbox_oldest_age_seconds) > 300
```

Most collectors add the `_seconds`. See [names in Prometheus](./metrics.md#names-in-prometheus).

## Runbook

Start with what is waiting:

```sql
SELECT id, subject, attempts, last_error, created_at, due_at FROM cloops_outbox ORDER BY id;
```

### Events are not going out

- **No rows.** The outbox has done its job. Look at the consumer: `nats consumer report <stream>`. If the stream has no such message either, your transaction rolled back.
- **Rows with `attempts` = 0.** Nothing has tried to send them:
  1. Is a pod running with `ENABLE_OUTBOX=True`, on this database and schema?
  2. Does [`/readyz`](./rest.md#readiness) say `nats not ready`? Then repair the connection. The events go out by themselves.
  3. Does the log say `Outbox batch failed`? The error says why, usually something in the database.
- **Rows with `attempts` above 0.** NATS refused them, see below.

### An event is refused

| `last_error` | Cause and fix |
| --- | --- |
| `No responders` | No stream captures the subject. Create one, or correct the subject |
| `No response received from the server` | Usually the service may not publish on the subject. Allow it |
| `Payload size ... exceeds server's maximum payload size` | It can never go out. Delete the row, and send a smaller event that points to the data |
| Anything else | The stream's own reason, such as a limit that is reached |

After the fix, the event goes out within 5 minutes. To send it within seconds, make it due now:

```sql
UPDATE cloops_outbox SET due_at = '1970-01-01' WHERE id = 42;
```

If it can never succeed, delete it. Nobody will be told about this event, so check who needs to know:

```sql
DELETE FROM cloops_outbox WHERE id = 42;
```

### Other problems

| You see | Do this |
| --- | --- |
| `The outbox is off, so this event would never be published` | Set `ENABLE_OUTBOX=True` |
| `Table cloops_outbox does not exist and could not be created` | Create it [yourself](#tables) |
| `No answer from the stream of ...` in the log | The stream is silent, often because it elects a new leader. If it goes on, check the stream and the permissions |
| The table grows while events go out | Look for a transaction that has been open for hours. See [scale](#scale) |

## Order

Events are published in the order they were saved, **if the first transaction committed before the second one enqueued its event**. For two changes to the same row that is always so when you change the row *before* you enqueue: the row lock makes the second transaction wait.

Order is not kept:

- between transactions that overlap: the first to commit usually goes first;
- when a stream refuses an event: from the first refusal on, later events overtake it, also those on the same subject.

Consumers that run several handlers at once, or retry, lose the order anyway. If it matters, put a version or timestamp in the payload and ignore older ones.

A short interruption does not change the order. When a stream exists but nothing in the batch is answered, the batch keeps its place and is tried again every second. After 10 seconds without any answer, those events are treated as refused, so that one dead stream cannot stop the others. If other events in the same batch are accepted, that happens at once.

## Scale

One pod publishes at a time, 100 events per batch, using a lock in the database. It holds no row locks while it waits for NATS, so your inserts are never blocked. Published events are deleted, so the table stays small.

As a guide, one laptop running everything in containers published about 13,000 events of 1 KB per second from PostgreSQL and 5,000 from SQL Server, also with 200,000 waiting.

A transaction or snapshot that stays open for a long time, such as a big report or a forgotten session, stops the database from cleaning up deleted rows. The outbox must then step over them and gets slower, until it ends. This happens on PostgreSQL, and on SQL Server with snapshot isolation.

## Limits

- JetStream only. An event on a subject without a stream stays in the table.
- Use a transaction of the `CNSTR` database. The SDK reads no other.
- Services that use the same table publish each other's events, so they must use the same NATS account. To separate them, give each its own default schema (`Search Path` on PostgreSQL). Each table then has its own publisher.
- Each batch holds one pooled connection until NATS answers, up to 20 seconds if it does not. New events wait for that batch, so a stream that never answers makes them up to 5 seconds late now and then.

## Tables

The SDK creates `cloops_outbox` at startup, after your [migrations](./migrations.md), when the outbox is on and the table is missing. The [inbox](./inbox.md#table) does the same with `cloops_inbox`. Pods that start together take turns through the migration lock. This does not depend on `ENABLE_MIGRATIONS` and writes nothing to the migration journal.

If the app's database user may not create tables, startup fails and says so. Add the script to your own migrations, or run it by hand. The user then only needs to select, insert, update and delete.

**SQL Server** 2016 or later, with compatibility level 130 or higher:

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
```

**PostgreSQL:**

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
```

---

[Back to documentation index](./README.md)
