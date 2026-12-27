# Data Persistence

`cloops.microservices` supports several persistence backends. Choose the store that matches your data shape and access pattern.

| Use case                                                                                           | Choose                              |
| -------------------------------------------------------------------------------------------------- | ----------------------------------- |
| **Business Process**                                                                               | \*\*\*                              |
| Data has business relations meaningful to app functionality; multiple tables are modified together | [SQL Server or PostgreSQL](./mssql.md) |
| Money, ledger, and accounting — balances, transfers, double-entry                                  | [TigerBeetle](./tigerbeetle.md)     |
| **Documents**                                                                                      | \*\*\*                              |
| Fast document retrieval by exact key; value < 4KB (lowest latency < 20ms); OCC / sequences         | [NATS KV](./kv.md)                  |
| Resource or entity masters searchable by many properties (low latency. < 50ms)                     | [Manticore](./manticore.md) |
| Massive-sized objects retrieved by ID (decent latency may be around 100ms)                         | [NimbusDb](./nimbusdb.md) _(WIP)_   |
| **Blob**                                                                                           | \*\*\*                              |
| Files and other blobs, streamed or transferred by browsers with presigned URLs                       | [MinIO](./min-io.md)                |

---

[Back to documentation index](./README.md)
