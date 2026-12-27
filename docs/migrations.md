# Database Migrations

Part of [SQL Server and PostgreSQL](./mssql.md) in [Data Persistence](./data-persistence.md).

Put `.sql` files in a `migrations` folder and the SDK applies the new ones at startup, once, however many pods start together. It uses [DbUp](https://dbup.readthedocs.io/), on SQL Server and PostgreSQL.

## Quick start

```text
your-service/
  migrations/
    001.create.customers.sql
    002.add.customer.status.sql
```

Write each script for your database. For SQL Server:

```sql
CREATE TABLE dbo.customers
(
    customer_id UNIQUEIDENTIFIER NOT NULL CONSTRAINT pk_customers PRIMARY KEY,
    email NVARCHAR(320) NOT NULL,
    created_at DATETIMEOFFSET NOT NULL CONSTRAINT df_customers_created_at DEFAULT SYSDATETIMEOFFSET()
);

CREATE UNIQUE INDEX ux_customers_email ON dbo.customers(email);
```

Copy the folder next to the app binary:

```xml
<ItemGroup>
  <Content Include="migrations/**/*.sql" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

Set `CNSTR`, whose form [selects the database](./db.md#connecting). The database itself must already exist, and the user must be allowed to change the schema.

That is all. The folder in the output is what turns migrations on:

| Situation | What happens |
| --- | --- |
| No `migrations` folder, or no `.sql` files in it | Nothing; logged as information |
| `ENABLE_MIGRATIONS=False` | Scripts are skipped, with a warning |
| Folder and `ENABLE_MIGRATIONS`, but no `CNSTR` | Startup fails |

## Names and order

Scripts run in the order of their path below `migrations`, compared character by character. File dates do not matter. Subfolders are included, and their name is part of the script's name:

```text
001.create.customers.sql
002.orders/001.create.orders.sql
010.add.index.sql
```

- **Pad numbers with zeros.** `10.sql` sorts before `2.sql`.
- Use lower case only. Upper case sorts before lower case.
- Always add a new script at the end. A script with a lower number still runs, but on databases that already have the later ones it runs after them.

Applied scripts are recorded **by name** in a journal table: `dbo.SchemaVersions` on SQL Server, `schemaversions` on PostgreSQL. The content is not compared.

## Writing scripts

- **There is no transaction around a script.** If it fails halfway, the first half stays, and the next start runs the script again from the top. Keep each script to one change, or add your own transaction:

  ```sql
  -- PostgreSQL. On SQL Server: SET XACT_ABORT ON; BEGIN TRANSACTION; ... COMMIT;
  BEGIN;
  ALTER TABLE customers ADD COLUMN status int;
  UPDATE customers SET status = 1;
  COMMIT;
  ```

- **SQL Server:** separate batches with a line `GO`, for example before `CREATE PROCEDURE`.
- **PostgreSQL:** scripts are split on semicolons; `GO` is a syntax error. Quote function bodies with `$$`, because the `BEGIN ATOMIC` form is cut in pieces. `CREATE INDEX CONCURRENTLY` works, outside your own transaction.
- DbUp `$variables$` are off. Text such as `$body$` is sent as written.
- DbUp logs what a script prints or selects. Do not select secrets.

**During a rolling deploy, old pods run on the new schema.** So make changes in steps: add a nullable column, deploy code that writes it, fill the old rows, and only then make it `NOT NULL`. Drop a column one release after the last code that used it.

## Startup behavior

Migrations run after the SDK has started connecting to NATS, and before everything that uses the database: outbox, caches, background services, REST and NATS consumers. See [the startup order](./lifecycle.md).

When several pods start together, one takes a lock in the database and migrates. The others wait for it, then check again, find nothing pending, and start on the finished schema. The lock is `sp_getapplock` on SQL Server and `pg_try_advisory_lock` on PostgreSQL, so NATS is not involved. It belongs to a database session: if the migrating pod dies, the database releases it and the next pod takes over.

There is one lock per database, so services that share a database also wait for each other's migrations. They share the journal too, so give their scripts different names.

Until migrations are done, the pod does not listen on its REST port: `/healthz` and `/readyz` refuse the connection. Give the pod a startup probe that allows for your longest migration, or Kubernetes kills it midway:

```yaml
startupProbe:
  httpGet: { path: /healthz, port: 8080 }
  periodSeconds: 5
  failureThreshold: 180 # 15 minutes
```

A shutdown request takes effect after the script that is running. The next start continues with the rest.

On PostgreSQL, connect directly or through a pooler in *session* mode. PgBouncer in transaction mode breaks session locks.

### Upgrading from an SDK that locked through NATS

SDK 1.x takes a NATS lock and 2.0 takes a database lock, so the two do not exclude each other. Do not ship a new migration in the deploy that upgrades the SDK; add it in the next one.

## When it fails

The app logs `❌ Database migration failed` with the database error, exits with an error, and Kubernetes restarts it. During a rolling deploy the old pods keep serving. Startup fails when:

- a script fails; the scripts before it stay applied;
- one command runs for more than 10 minutes;
- another pod still holds the lock after 15 minutes;
- the connection that holds the lock is lost, which is checked after every script.

**To fix a failed script:** it is not in the journal, so you may edit it. Undo by hand what its first half did, or make the script repeatable, for example with `IF NOT EXISTS`. Then deploy.

**To change a script that was applied somewhere:** do not edit it, because it will not run again there. Add a new script.

**If you renamed an applied script,** it counts as new and runs again. Give it its old name back, or rename it in the journal first:

```sql
UPDATE SchemaVersions SET ScriptName = '002.add.status.sql' WHERE ScriptName = '002.add.stauts.sql';
```

**To start using migrations on an existing database,** deploy first with a single harmless script such as `SELECT 1`, which creates the journal. Then insert the names of the scripts that database already has, before you deploy those.

There are no down scripts. To undo a change, add a script that reverses it.

## Running locally

Start the app with `CNSTR` pointing at a local, empty database: the scripts build it from nothing, which also tests them. To begin again, drop and create the database. Set `ENABLE_MIGRATIONS=False` when your local app points at a shared database that someone else migrates.

## Watching it

| Log line | Meaning |
| --- | --- |
| `Waiting for the database migration lock` | Trying to take the lock. If nothing follows, another pod is migrating |
| `Applying 2 database migration(s): ...` | The names of the pending scripts |
| `Successfully applied 2 database migration(s)` | Done |
| `Database schema is up to date; no migrations to apply` | Nothing pending |
| `Database migrations directory not found at ...` | The folder was not copied to the output. Check the `.csproj` |

To see what was applied, and when: `SELECT * FROM SchemaVersions`.

---

[Back to documentation index](./README.md)
