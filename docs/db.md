# Making SQL Database Calls

Part of [SQL Server and PostgreSQL](./mssql.md) in [Data Persistence](./data-persistence.md).

`IDB` runs raw SQL against SQL Server or PostgreSQL and maps the rows to your types. There is no ORM and no query translation: you write the SQL for the database you use.

Two topics have their own page: [Result mapping](./db-mapping.md) and [Transactions](./db-transactions.md). For schema changes, use [migrations](./migrations.md). To use more than one database, see [A second database](./mssql.md#a-second-database).

## Connecting

Set `CNSTR` (see [config](./config.md#sql-database)) and inject `IDB`. Without `CNSTR`, `IDB` is not registered.

```csharp
using CLOOPS.microservices;

namespace YourApp.Services;

public class CustomerService(IDB db)
{
    public Task<int> CountAsync(CancellationToken ct) =>
        db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM customers", cancellationToken: ct);
}
```

The connection string selects the database:

| `CNSTR` | Database |
| --- | --- |
| `postgres://user:password@host:5432/db?sslmode=require` (or `postgresql://`) | PostgreSQL |
| `Host=...;Database=...;Username=...;Password=...` (any `Host`, `Port` or `Username` key) | PostgreSQL |
| Anything else, e.g. `Server=...;Database=...;User Id=...;Password=...` | SQL Server |

`Server=...;User Id=...` is valid for both drivers and means SQL Server. Write `Host=` for PostgreSQL.

In a URI, percent-encode special characters in the user name and password. After the `?` you can use the usual options such as `sslmode`, `sslrootcert`, `application_name` and `connect_timeout`, or any Npgsql keyword, for example `Maximum%20Pool%20Size=50`.

An invalid connection string stops the app at startup. The error does not repeat the string, because it may contain the password. The app does not connect at that point: a wrong host or password shows up in [migrations](./migrations.md), [`/readyz`](./rest.md#readiness) or the first query.

`IDB.cnstr` returns the connection string in the driver's own format, for a library that opens its own connection. A `postgres://` URI is returned converted. It contains the password, so never log it.

## Methods

| Method | Returns |
| --- | --- |
| `ExecuteReadAsync<T>` | The rows, streamed as `IAsyncEnumerable<T>` |
| `ExecuteScalarAsync<T>` | The first column of the first row |
| `ExecuteNonQueryAsync` | The number of affected rows |
| `RunInTransaction<T>`, `BeginTransactionAsync` | See [Transactions](#transactions) |
| `ExecuteSQLScriptWithGo` | The rows of each batch, as strings. See [Scripts](#scripts) |

The first three also take `parameters`, `infoMessageCallback`, `timeout` and `cancellationToken`, all optional. Each call takes a connection from the pool and gives it back when it ends. `IDB` is a singleton and safe to use from many threads.

## Reading rows

`ExecuteReadAsync<T>` streams rows as they arrive:

```csharp
const string query = "SELECT id, email, created_at FROM customers WHERE status = @status";

await foreach (var customer in db.ExecuteReadAsync<Customer>(query, DB.pars(("@status", "active")), cancellationToken: ct))
{
    await ProcessAsync(customer, ct);
}
```

[Result mapping](./db-mapping.md) explains how columns become properties.

To load everything, use `ToListAsync`. To work in batches while still streaming, use `Chunk`. Both come with .NET:

```csharp
await foreach (var batch in db.ExecuteReadAsync<Customer>("SELECT * FROM customers", cancellationToken: ct).Chunk(100))
{
    await ProcessBatchAsync(batch, ct);
}
```

The query starts when the loop starts, and the connection is held until the loop ends. If each row takes long to process, load the rows first.

Only the first result set is returned. Later ones are still read, so an error in any statement is raised.

### Leaving a loop early

You may `break`, throw, or take only the first row. The connection goes back to the pool in every case. What happens to the statement depends on what it is:

| Statement | When you leave |
| --- | --- |
| One `SELECT` that does not write | It is cancelled on the server |
| Anything else: `UPDATE ... OUTPUT`, `INSERT ... RETURNING`, a stored procedure, several statements | It runs to completion. The remaining rows are read and discarded |
| Any statement inside a transaction | It runs to completion, because a cancel could abort the transaction |

So a write is never undone because you only wanted its first row. If the statement fails or times out after that row, the error is raised when you leave the loop, and replaces any exception thrown inside the loop.

- Limit big reads with `TOP` or `LIMIT` when you cannot rely on the cancel.
- The SDK looks for words such as `UPDATE` or `EXEC` anywhere in the text, also in comments and strings. A false match only costs reading the remaining rows.
- A function that writes looks like a plain read. If you call one from a `SELECT`, read all the rows or use a transaction: cancelling can roll its writes back.

## Parameters

Always pass values as parameters. `DB.pars` builds them from tuples and works on both databases:

```csharp
var parameters = DB.pars(("@email", email), ("@since", since), ("@manager", null));
```

- `null` becomes `NULL`. Enums are sent as numbers; use `status.ToString()` for a text column.
- The same array can be used again, for example in a retry, but not by two queries at once.
- An object is not converted for you. Send it as JSON text: `("@data", BaseUtil.Serialize(order))`.
- You can also pass your own `SqlParameter[]`, or `NpgsqlParameter[]` on PostgreSQL.

### Lists

Never build an `IN (...)` list by joining values into the SQL: that is open to SQL injection, and compiles a new query plan for every list. Send the list as one parameter.

SQL Server, as JSON:

```csharp
const string query = """
    UPDATE jobs SET status = @status
    WHERE id IN (SELECT id FROM OPENJSON(@ids) WITH (id UNIQUEIDENTIFIER '$'))
    """;

await db.ExecuteNonQueryAsync(query, DB.pars(("@status", 2), ("@ids", JsonSerializer.Serialize(ids))), cancellationToken: ct);
```

PostgreSQL, as an array or `List<T>`:

```csharp
await db.ExecuteNonQueryAsync(
    "UPDATE jobs SET status = @status WHERE id = ANY(@ids)",
    DB.pars(("@status", 2), ("@ids", ids)), cancellationToken: ct);
```

### SQL Server details

- **`DateTime` is sent as `datetime2(7)`.** Legacy `datetime` only has 3.33 ms resolution and would corrupt values and shift `WHERE` boundaries. Against a legacy `datetime` *column*, compare a range rather than testing equality, because the column cannot hold most millisecond values:

  ```csharp
  const string query = "SELECT * FROM settlements WHERE credit_dt >= @from AND credit_dt < @to";
  var parameters = DB.pars(("@from", at), ("@to", at.AddMilliseconds(4)));
  ```

- **Strings are sent as `nvarchar(4000)`, or `nvarchar(max)` if longer**, so different lengths share one query plan. Byte arrays work the same way, with 8000. If you change `Value` or `SqlDbType` on a parameter afterwards, set `Size` too, or a longer value is cut off silently. To seek an index on a `varchar` column, set the type yourself:

  ```csharp
  var parameters = DB.pars(("@code", code));
  parameters[0].SqlDbType = SqlDbType.VarChar;
  parameters[0].Size = 20;
  ```

- **A `null` for a `varbinary` column needs a type**, because an untyped `NULL` is sent as `nvarchar`. This form works on both databases:

  ```csharp
  var parameters = DB.pars(("@photo", (object?)photo ?? System.Data.SqlTypes.SqlBinary.Null));
  ```

### PostgreSQL details

- **Dates are UTC.** `DateTimeOffset`, and `DateTime` of kind `Utc` or `Local`, are sent as an instant (`timestamptz`); kind `Unspecified` is sent as a plain `timestamp`. The session time zone is set to UTC, so converting between the two is predictable. Override it with `Timezone=` in the connection string.
- **Text is sent as `text`.** Cast it where the column is another type: `@data::jsonb`, `@id::uuid`.
- **An optional filter needs a cast**, because PostgreSQL cannot infer a type from `IS NULL`: `WHERE (@status::int IS NULL OR status = @status::int)`.

## Writing

`ExecuteNonQueryAsync` returns the number of affected rows. Check it when an update must have matched:

```csharp
int updated = await db.ExecuteNonQueryAsync(
    "UPDATE customers SET email = @email WHERE id = @id",
    DB.pars(("@id", id), ("@email", email)),
    cancellationToken: ct);

if (updated == 0) throw new KeyNotFoundException($"Customer {id} not found");
```

Several statements in one call return the sum. `CREATE TABLE`, a `SELECT`, or `SET NOCOUNT ON` return `-1`.

## Single values

`ExecuteScalarAsync<T>` returns the first column of the first row. When there is no row or the value is `NULL` it returns `default`, so ask for a nullable type to tell that apart from zero:

```csharp
decimal? highest = await db.ExecuteScalarAsync<decimal?>("SELECT MAX(amount) FROM orders", cancellationToken: ct);
```

A fraction is rounded if `T` is an integer. The whole result is read, so that late errors are raised: add `TOP 1` or `LIMIT 1` if the query can return many rows.

To get a generated key, return it from the insert:

```csharp
// SQL Server
long orderId = await db.ExecuteScalarAsync<long>(
    "INSERT INTO orders (amount) OUTPUT INSERTED.id VALUES (@amount)", DB.pars(("@amount", 99.99m)), cancellationToken: ct);

// PostgreSQL
long pgOrderId = await db.ExecuteScalarAsync<long>(
    "INSERT INTO orders (amount) VALUES (@amount) RETURNING id", DB.pars(("@amount", 99.99m)), cancellationToken: ct);
```

## Transactions

`RunInTransaction` commits when the action returns, and rolls back and rethrows when it throws:

```csharp
long orderId = await db.RunInTransaction(async transaction =>
{
    var newId = await transaction.ExecuteScalarAsync<long>(
        "INSERT INTO orders (amount) OUTPUT INSERTED.id VALUES (@amount)",
        DB.pars(("@amount", 99.99m)), cancellationToken: ct);

    await transaction.ExecuteNonQueryAsync(
        "INSERT INTO order_events (order_id, name) VALUES (@orderId, 'created')",
        DB.pars(("@orderId", newId)), cancellationToken: ct);

    return newId;
}, ct);
```

Inside the action use `transaction`, not `db`: `db` opens another connection that is not part of the transaction. [Transactions](./db-transactions.md) covers manual control, rollback, isolation levels, savepoints and deadlocks.

## Scripts

`ExecuteSQLScriptWithGo` splits a script on lines that contain only `GO` and runs the batches in order on one connection, so temporary tables and `SET` options carry over. It works on both databases.

```csharp
const string script = """
    CREATE TABLE #totals (name NVARCHAR(100), total INT);
    GO
    INSERT INTO #totals SELECT name, COUNT(*) FROM customers GROUP BY name;
    GO
    SELECT COUNT(*) FROM #totals;
    """;

List<string> results = await db.ExecuteSQLScriptWithGo(script, timeout: 600, cancellationToken: ct);
```

- The result holds one string per row of each batch's first result set. Select one column: with several, you get the last. `NULL` is an empty string.
- The timeout is per batch and defaults to 600 seconds.
- There is no transaction around the script. When a batch fails, the earlier ones stay applied.
- It takes no parameters, so never put user input in the script.

## Messages, timeouts and cancellation

```csharp
await db.ExecuteNonQueryAsync(
    "EXEC rebuild_reports",
    infoMessageCallback: message => logger.LogInformation("{Message}", message), // PRINT, or RAISE NOTICE on PostgreSQL
    timeout: 300, // seconds; the default is 30
    cancellationToken: ct);
```

A timeout asks the server to stop. If the statement finishes before that request arrives, PostgreSQL returns its result as a success. A timeout that is raised means the statement was stopped.

Pass the cancellation token everywhere, so that a running query does not hold up shutdown. Cancelling usually throws `OperationCanceledException`, but SQL Server may throw a `SqlException` for a statement that was already running. Check the token rather than the type: `catch (Exception) when (ct.IsCancellationRequested)`.

## Errors

The SDK does not wrap errors and does not retry statements. You get the driver's exception, and both kinds derive from `DbException`:

```csharp
using CLOOPS.microservices;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace YourApp.Services;

public class SignUpService(IDB db)
{
    public async Task<bool> TryAddAsync(string email, CancellationToken ct)
    {
        try
        {
            await db.ExecuteNonQueryAsync(
                "INSERT INTO customers (email) VALUES (@email)", DB.pars(("@email", email)), cancellationToken: ct);
            return true;
        }
        catch (SqlException ex) when (ex.Number is 2601 or 2627) { return false; }                              // SQL Server
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation) { return false; } // PostgreSQL
    }
}
```

## Watching it

- **`/readyz`** runs `SELECT 1` as the check `sql` and answers `503` while it [keeps failing](./rest.md#readiness).
- **Log:** `✅ Configured DB` at startup means `CNSTR` was found. Queries are not logged.
- **Traces:** each statement is a span, from `Microsoft.Data.SqlClient` or `Npgsql`. PostgreSQL spans contain the SQL text but not the parameter values, one more reason to use parameters.
- **Metrics:** both report `db.client.operation.duration`. PostgreSQL also reports its pool, for example `db.client.connection.count` and `db.client.connection.npgsql.pending_requests`.

Traces and metrics need `OTELENDPOINT`. See [Tracing](./tracing.md) and [Metrics](./metrics.md).

## Database differences

| | SQL Server | PostgreSQL |
| --- | --- | --- |
| First rows | `SELECT TOP 10 ...` | `... LIMIT 10` |
| Generated key | `OUTPUT INSERTED.id` | `RETURNING id` |
| List parameter | `OPENJSON(@ids)` | `= ANY(@ids)` |
| Current time | `SYSDATETIMEOFFSET()` | `now()` |
| After a failed statement in a transaction | [Usually still usable](./db-transactions.md#when-a-statement-fails) | Aborted |

Parameters are written `@name` on both.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| Startup fails: cannot resolve `IDB` | `CNSTR` is empty |
| `Invalid ... connection string (CNSTR)` at startup | A misspelled key, or a special character in the password. Quote it, or percent-encode it in a URI |
| SQL Server errors although you use PostgreSQL | The string has `Server=` and `User Id=`. Write `Host=` |
| Timeouts while getting a connection, database idle | The pool (100 connections by default) is used up. Look for slow work inside `await foreach` loops and transactions |
| `could not determine data type of parameter` | PostgreSQL needs a cast, see [above](#postgresql-details) |
| `column is of type jsonb but expression is of type text` | Write `@data::jsonb` |
| `does not have a default constructor` | The row type is a positional record, see [Objects](./db-mapping.md#objects) |

---

[Back to documentation index](./README.md)
