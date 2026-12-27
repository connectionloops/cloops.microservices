# SQL Server and PostgreSQL

Use a relational database for application data: flexible queries, joins, reporting, and general persistence. The SDK exposes a lean `IDB` helper for raw SQL and runs [DbUp](https://github.com/DbUp/DbUp) migrations at startup. Both work the same way on SQL Server and PostgreSQL; the `CNSTR` environment variable [selects the database](./db.md#connecting).

For ledger-shaped workloads such as balances, credits, debits, and money movement, use [TigerBeetle](./tigerbeetle.md) instead.

## Guides

- [Making SQL Database Calls](./db.md) — query execution, streaming, transactions, and result mapping
- [Database Migrations](./migrations.md) — versioned `.sql` scripts applied once at startup, however many pods start together

---

[Back to documentation index](./README.md)
