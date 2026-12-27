# Database Migrations

Part of [SQL Server and PostgreSQL](./mssql.md) in [Data Persistence](./data-persistence.md).

`cloops.microservices` can run SQL Server or PostgreSQL schema migrations at startup using [DbUp](https://github.com/DbUp/DbUp). The SDK looks for a `migrations` directory next to the app binary, takes a lock in the database, and applies any pending `.sql` scripts before caches, background jobs, and Kestrel start.

## Quick Start

Create a `migrations` folder in the consuming project:

```text
your-service/
  migrations/
    001.create.users.sql
    002.add.user.status.sql
```

Each migration is a SQL file, written for your database, that DbUp runs once and records in its journal table. For SQL Server:

```sql
CREATE TABLE dbo.users
(
    user_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT pk_users PRIMARY KEY,
    email NVARCHAR(320) NOT NULL,
    display_name NVARCHAR(200) NULL,
    created_at DATETIMEOFFSET NOT NULL CONSTRAINT df_users_created_at DEFAULT SYSDATETIMEOFFSET()
);

CREATE UNIQUE INDEX ux_users_email ON dbo.users(email);
```

Make sure the folder is copied to the build output so it sits at the same level as the app binary in `bin`:

```xml
<ItemGroup>
  <Content Include="migrations/**/*.sql" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

Set the connection string in Doppler. It also [selects the database](./db.md#connecting):

```bash
CNSTR="Server=localhost;Database=mydb;User Id=sa;Password=..."   # SQL Server
CNSTR="postgres://user:password@localhost:5432/mydb"             # PostgreSQL
```

The database itself must already exist.

When the app starts, the SDK checks `AppContext.BaseDirectory/migrations`. If the directory exists and `ENABLE_MIGRATIONS` is not `False`, pending scripts are applied through DbUp.

## Migration Ordering

The effective order is based on script names, not file timestamps or SQL contents.

The SDK recursively loads every `*.sql` file under the output `migrations` directory and gives DbUp a script name based on the file path relative to that directory. Directory separators are normalized to `/`, so nested folders participate in the name sort:

```text
migrations/
  001.create.users.sql              -> 001.create.users.sql
  002.orders/001.create.orders.sql  -> 002.orders/001.create.orders.sql
```

DbUp then applies its upstream default ordering: scripts are sorted first by `RunGroupOrder`, then by script name using DbUp's configured `ScriptNameComparer`. The default comparer is ordinal and case-sensitive. This SDK uses `WithScripts(sqlScripts)` without custom `SqlScriptOptions`, run groups, or a custom script sorter, so all migrations are in the same run group and the practical order is lexicographic by relative script name.

Use zero-padded prefixes such as `001`, `002`, `010`, and avoid relying on case differences for ordering. DbUp does not perform natural numeric sorting, so `10.add.sql` sorts before `2.add.sql` unless the numbers are padded. DbUp journals the script name after it runs, and already-journaled scripts are skipped; adding a new lower-numbered file later only affects the order among pending scripts, not migrations that have already run.

## Startup Behavior

Migrations run before cache services, user background services and Kestrel start.

When several pods start together, one takes a lock in the database and migrates. The others wait for it, then check again, find nothing pending, and start on the finished schema. The lock is `sp_getapplock` on SQL Server and `pg_advisory_lock` on PostgreSQL, so NATS is not involved. It belongs to a database session: if the migrating pod dies, the database releases it and the next pod takes over.

There is one lock per database, so services that share a database also wait for each other's migrations.

Startup fails, and the pod restarts, when:

- a script fails;
- the connection holding the lock is lost, which is checked after every script;
- a single command runs for more than 10 minutes;
- another pod still holds the lock after 15 minutes.

Give the pod a startup probe that allows for your longest migration, so Kubernetes does not kill it midway.

A shutdown request takes effect after the script that is running.

On PostgreSQL, connect directly or through a pooler in *session* mode. PgBouncer in transaction mode breaks session locks.

### Upgrading from an SDK that locked through NATS

Older versions take a NATS lock and this one takes a database lock, so the two do not exclude each other. Do not ship a new migration in the deploy that upgrades the SDK; add it in the next one.

## Configuration

| Variable            | Required                 | Default | Meaning                                                                     |
| ------------------- | ------------------------ | ------- | --------------------------------------------------------------------------- |
| `CNSTR`             | Yes, when migrations run | None    | SQL Server or PostgreSQL connection string.                                 |
| `ENABLE_MIGRATIONS` | No                       | `True`  | Set to `False` to skip migrations even when the `migrations` folder exists. |

No extra setting is needed to enable migrations. The presence of the output `migrations` directory is the convention.

## Best Practices

- Use forward-only, ordered filenames such as `001_create_table.sql`, `002_add_column.sql`.
- Do not edit scripts that may already have run in any shared environment. Add a new migration instead.
- Keep migrations backward compatible with the currently deployed application version. During a rolling deploy, old pods keep serving on the new schema.
- Prefer additive changes first: create nullable columns, deploy compatible code, backfill, then tighten constraints in a later migration.
- Keep destructive changes explicit and delayed until old app versions are gone.
- Test migrations against a disposable database before shipping.
- Keep scripts small enough that startup does not block for a long time.
- Scripts are not wrapped in a transaction. A script that fails halfway is run again from the top, so keep each one to a single change or make it safe to repeat.
- Do not use DbUp `$variables$`; they are turned off so that PostgreSQL function bodies such as `$body$` work.
- On PostgreSQL, quote function bodies with `$$`. DbUp cannot run the `BEGIN ATOMIC` form, because it splits scripts on semicolons.
- Remember that DbUp journals script names. Renaming an already-applied script makes it look new.
- Append new migrations (create new file) instead of inserting files into an already-shipped sequence.

## Upstream DbUp Docs

- [DbUp GitHub](https://github.com/DbUp/DbUp)
- [DbUp documentation](https://dbup.readthedocs.io/)
- [Script providers](https://dbup.readthedocs.io/en/latest/more-info/script-providers/)
- [Run group order](https://dbup.readthedocs.io/en/latest/more-info/run-group-order/)
- [Logging](https://dbup.readthedocs.io/en/latest/more-info/logging/)
- [Journaling](https://dbup.readthedocs.io/en/latest/more-info/journaling/)
