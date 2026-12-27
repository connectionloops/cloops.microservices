# NimbusDb

**NimbusDb does not exist yet.** The SDK contains no code or settings for it. It is planned as a database for large documents, kept in object storage and looked up by ID; see the [roadmap](./roadmap.md).

Until then, use:

- [MinIO](./min-io.md) for large objects you fetch by key. Put it behind your own interface, so you can swap it later.
- [SQL Server or PostgreSQL](./mssql.md) if you need to query the documents.
- [NATS KV](./kv.md) if they are small (under 4 KB).

---

[Back to documentation index](./README.md)
