# Data Persistence

Choose the store that fits the shape of your data. If you are not sure, start with SQL.

| You need | Use | Turn it on with |
| --- | --- | --- |
| Related data, queries on many columns, changes to several tables together | [SQL Server or PostgreSQL](./mssql.md) | `CNSTR` |
| Balances, transfers, double-entry accounting | [TigerBeetle](./tigerbeetle.md) | `TB_ADDRESSES` |
| Small values (under 4 KB) by exact key, very fast; optimistic locking, counters | [NATS KV](./kv.md) | `NATS_URL` |
| Full-text search, or filtering by many properties | [Manticore](./manticore.md) | `MANTICORE_URL` |
| Files and other blobs of any size | [MinIO](./min-io.md) | `MINIO_ENDPOINT`, `MINIO_ACCESS_KEY`, `MINIO_SECRET_KEY` |

A store without its setting is not registered. Injecting it then fails with an error that the service cannot be resolved. NATS is the exception: it is on by default, at `nats://localhost:4222`. All settings are in [Config](./config.md#environment-variables).

## When two stores fit

- **Keep one source of truth.** Usually that is SQL. Treat a Manticore index, a cache or a KV entry as a copy you can rebuild.
- **SQL or TigerBeetle?** If the numbers must always add up, use TigerBeetle for the amounts, and SQL for everything around them, such as names and invoices.
- **SQL or KV?** Use KV when you only ever look up by key and speed matters. As soon as you want to filter or join, use SQL.
- **SQL or Manticore?** An indexed SQL column is enough for exact filters. Add Manticore for text search or many free combinations of filters.
- **Files:** store the file in MinIO and its key in SQL.
- **Only want fewer reads of the same data?** Add a [cache](./caching.md) instead of a second store.

No transaction covers two stores. To update another store after a SQL change, save an event with the [outbox](./outbox.md) in the same transaction, and update the second store from a consumer.

[NimbusDb](./nimbusdb.md), for very many large documents, does not exist yet.

---

[Back to documentation index](./README.md)
