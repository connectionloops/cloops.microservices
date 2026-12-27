# Additional Setup

What a service needs in each environment that the SDK does not create for you.

| Need | Who creates it |
| --- | --- |
| Database tables | The SDK, from your [migration scripts](./migrations.md) |
| The database itself, and its user | You |
| [Outbox](./outbox.md) and [inbox](./inbox.md) tables | The SDK, when the feature is on. You only if the app's database user may not create tables |
| [Streams and consumers](#streams-and-consumers) | You |
| The `locks` bucket and other [KV buckets](./kv.md) | You: `nats kv add locks` |
| [MinIO](./min-io.md) buckets, [TigerBeetle](./tigerbeetle.md) clusters, Redis | You |
| Environment variables and secrets | You. See [Secret management](./config.md#secret-management) |
| Probes and shutdown time in Kubernetes | You. See [Startup probe](./rest.md#startup-probe) and [Shutdown](./rest.md#shutdown) |

## Streams and consumers

A `[NatsConsumer]` with a consumer ID reads from a JetStream stream, through a durable consumer with that ID. **Both must exist before the service starts.** If one is missing, the process stops with `CLOOPS NATS Subscription Failed`.

A `[NatsConsumer]` without a consumer ID needs nothing.

For local development, create them with the CLI:

```bash
nats stream add ORDERS --subjects "orders.>" --storage file --defaults
nats consumer add ORDERS orders-worker --pull --filter "orders.created" --ack explicit --wait 30s --max-deliver 10 --defaults
```

This matches `[NatsConsumer("orders.created", "orders-worker")]`.

For shared environments, keep the definitions in Git and let a tool apply them. In Kubernetes that is [NACK](https://github.com/nats-io/nack), the NATS controller.

What to decide:

- **Subjects:** each subject belongs to one stream only. Don't include subjects you use for [request-reply](./calling-services.md#request-reply): the stream answers those requests too.
- **How long to keep messages:** `--max-age`, `--max-bytes`. The default keeps them forever.
- **Ack wait:** longer than your slowest handler, or set [`HeartbeatFor`](./consumer.md#retries-and-long-handlers).
- **Max deliver:** higher than the consumer's `MaxAttempts`, or the server gives up first and nothing is logged.
- **Duplicate window:** how long a repeated [`MsgId`](./calling-services.md#deduplication) is recognised. 2 minutes by default.
- **Dead letters:** they need a stream too. See [Dead letters](./consumer.md#dead-letters).

## Deploying a schema change

During a rolling deploy, old pods run on the new schema. Add columns and tables first, and remove old ones in a later release. See [Database migrations](./migrations.md).

---

[Back to documentation index](./README.md)
