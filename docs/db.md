# Making SQL Database Calls

Part of [SQL Server and PostgreSQL](./mssql.md) in [Data Persistence](./data-persistence.md).

`IDB` runs raw SQL against SQL Server or PostgreSQL: streamed reads, writes, scalars, transactions and scripts, with rows mapped to your types. There is no ORM and no query translation, so the SQL you write must suit the database you use.

For balances, credits, debits and money movement, use [TigerBeetle](./tigerbeetle.md). For schema changes, use [Database Migrations](./migrations.md).

## Table of Contents

- [Connecting](#connecting)
- [Reading rows](#reading-rows)
- [Parameters](#parameters)
- [Result mapping](#result-mapping)
- [Writing](#writing)
- [Single values](#single-values)
- [Transactions](#transactions)
- [Scripts](#scripts)
- [Messages, timeouts and cancellation](#messages-timeouts-and-cancellation)
- [Database differences](#database-differences)
- [Best practices](#best-practices)

## Connecting

Set `CNSTR` and inject `IDB`. Without `CNSTR`, `IDB` is not registered.

```csharp
public class UserService(IDB db)
{
    public Task<int> CountAsync(CancellationToken ct) =>
        db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM users", cancellationToken: ct);
}
```

The connection string selects the database:

| `CNSTR` | Database |
| --- | --- |
| `postgres://user:password@host:5432/db?sslmode=require` (or `postgresql://`) | PostgreSQL |
| `Host=...;Database=...;Username=...;Password=...` (any `Host`, `Port` or `Username` key) | PostgreSQL |
| Anything else, e.g. `Server=...;Database=...;User Id=...;Password=...` | SQL Server |

`Server=...;User Id=...` on its own is valid for both drivers and means SQL Server; write `Host=` for PostgreSQL. In a URI, percent-encode special characters in the user name and password. An invalid connection string throws at startup; the message does not repeat it, because it may contain the password.

## Reading rows

`ExecuteReadAsync<T>` returns an `IAsyncEnumerable<T>` that streams rows as they arrive:

```csharp
const string query = "SELECT id, email, created_at FROM users WHERE status = @status";

await foreach (var user in _db.ExecuteReadAsync<User>(query, DB.pars(("@status", "active")), cancellationToken: ct))
{
    await ProcessAsync(user, ct);
}
```

Leaving the loop early, or taking only the first row, cancels the rest of the query on the server if it is a single `SELECT` that does not write. Anything else, such as `UPDATE ... OUTPUT`, a stored procedure or a batch of several statements, runs to completion, and its remaining rows are read and discarded. If it fails or times out after the first row, the error is raised when you leave the loop; it then replaces any exception thrown inside the loop. The same goes for every query inside a transaction, where a cancel could abort the transaction. Limit those with `TOP` or `LIMIT`.

A function that writes looks like a plain read. If you call one from a `SELECT` and stop early, its writes can be rolled back, so read all the rows or run it in a transaction.

To load everything, use `ToListAsync` or `ToArrayAsync`. To work in batches while still streaming, use `Chunk`:

```csharp
await foreach (var batch in _db.ExecuteReadAsync<User>("SELECT * FROM users", cancellationToken: ct).Chunk(100))
{
    await ProcessBatchAsync(batch, ct);
}
```

Only the first result set is returned. Later ones are still read, so an error in any statement is raised.

## Parameters

Always pass values as parameters. `DB.pars` builds them from tuples and works on both databases:

```csharp
var parameters = DB.pars(("@email", email), ("@since", since), ("@manager", null));
```

- `null` becomes `NULL`.
- The same array can be used again, for example in a retry, but not by two queries at once.
- You can also pass your own `SqlParameter[]`, or `NpgsqlParameter[]` on PostgreSQL.

### Lists

Never build an `IN (...)` list by joining values into the SQL: that is open to SQL injection, and compiles a new query plan for every list. Send the list as one parameter.

SQL Server, as JSON:

```csharp
const string query = """
    UPDATE jobs SET status = @status
    WHERE id IN (SELECT id FROM OPENJSON(@ids) WITH (id UNIQUEIDENTIFIER '$'))
    """;

await _db.ExecuteNonQueryAsync(query, DB.pars(("@status", 2), ("@ids", JsonSerializer.Serialize(ids))), cancellationToken: ct);
```

PostgreSQL, as an array:

```csharp
await _db.ExecuteNonQueryAsync(
    "UPDATE jobs SET status = @status WHERE id = ANY(@ids)",
    DB.pars(("@status", 2), ("@ids", ids)), cancellationToken: ct);
```

### SQL Server details

- **`DateTime` is sent as `datetime2(7)`.** Legacy `datetime` only has 3.33 ms resolution and would corrupt values and shift `WHERE` boundaries. Against a legacy `datetime` *column*, compare a range rather than testing equality, because the column cannot hold most millisecond values:

  ```csharp
  const string query = "SELECT * FROM settlements WHERE credit_dt >= @from AND credit_dt < @to";
  var parameters = DB.pars(("@from", at), ("@to", at.AddMilliseconds(4)));
  ```

- **Strings are sent as `nvarchar(4000)`, or `nvarchar(max)` if longer**, so different lengths share one query plan. If you change `Value` or `SqlDbType` on a parameter afterwards, set `Size` too, or a longer value is cut off silently. To seek an index on a `varchar` column, set the type yourself:

  ```csharp
  var parameters = DB.pars(("@code", code));
  parameters[0].SqlDbType = SqlDbType.VarChar;
  parameters[0].Size = 20;
  ```

- **A `null` for a `varbinary` column needs a type**, because an untyped `NULL` is sent as `nvarchar`. This form works on both databases:

  ```csharp
  var parameters = DB.pars(("@photo", (object?)photo ?? SqlBinary.Null));
  ```

### PostgreSQL details

- **Dates are UTC.** `DateTimeOffset`, and `DateTime` of kind `Utc` or `Local`, are sent as an instant (`timestamptz`); kind `Unspecified` is sent as a plain `timestamp`. The session time zone is set to UTC, so converting between the two is predictable. Override it with `Timezone=` in the connection string.
- **Text is sent as `text`.** Cast it where the column is another type: `@data::jsonb`, `@id::uuid`.
- **An optional filter needs a cast**, because PostgreSQL cannot infer a type from `IS NULL`: `WHERE (@status::int IS NULL OR status = @status::int)`.

## Result mapping

### Objects

Columns are matched to writable public properties, ignoring case. If no column has the property's exact name, underscores are ignored too, so `created_at` fills `CreatedAt`. Columns without a property are skipped. The type needs a parameterless constructor.

```csharp
public class User
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public UserStatus? Status { get; set; }     // enums map from numbers or names
    public byte[]? Photo { get; set; }
    public List<string> Tags { get; set; } = []; // parsed from a JSON column
}

public enum UserStatus { Active = 1, Blocked = 2 }
```

- `NULL` sets a property to its type's default, so make it nullable if the difference matters.
- `DateTime` and `DateTimeOffset` convert to each other in UTC: a time without an offset is taken as UTC, and a `DateTimeOffset` column read into a `DateTime` is converted to UTC.
- A value with a fraction does not fit an integer property and throws.
- Lists, arrays, `JsonObject` and your own classes are parsed from JSON text. `NULL` becomes an empty list or object, or `null` for `JsonObject`.

The mapping is compiled once per type and set of columns, then reused.

### Single values

Use the type itself when each row is one value: numbers, `bool`, `string`, `char`, `Guid`, enums, `byte[]`, date and time types, and their nullable forms. For `string`, `NULL` arrives as an empty string.

```csharp
List<Guid> ids = await _db.ExecuteReadAsync<Guid>("SELECT id FROM users", cancellationToken: ct).ToListAsync(ct);
```

### JsonObject

For results without a fixed shape. Text columns holding a JSON object or array are parsed, and `NULL` becomes a JSON `null`.

```csharp
await foreach (var row in _db.ExecuteReadAsync<JsonObject>("SELECT * FROM users", cancellationToken: ct))
{
    var email = row["email"]?.GetValue<string>();
}
```

## Writing

`ExecuteNonQueryAsync` returns the number of affected rows:

```csharp
int updated = await _db.ExecuteNonQueryAsync(
    "UPDATE users SET email = @email WHERE id = @id",
    DB.pars(("@id", id), ("@email", email)),
    cancellationToken: ct);

if (updated == 0)
{
    throw new KeyNotFoundException($"User {id} not found");
}
```

## Single values

`ExecuteScalarAsync<T>` returns the first column of the first row, converted to `T`; a fraction is rounded if `T` is an integer. When there is no row or the value is `NULL` it returns `default`, so ask for a nullable type to tell that apart from zero:

```csharp
int active = await _db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM users WHERE status = 1", cancellationToken: ct);

decimal? highest = await _db.ExecuteScalarAsync<decimal?>("SELECT MAX(amount) FROM orders", cancellationToken: ct);
```

To get a generated key, return it from the insert:

```csharp
// SQL Server
long orderId = await _db.ExecuteScalarAsync<long>(
    "INSERT INTO orders (amount) OUTPUT INSERTED.id VALUES (@amount)", DB.pars(("@amount", 99.99m)), cancellationToken: ct);

// PostgreSQL
long pgOrderId = await _db.ExecuteScalarAsync<long>(
    "INSERT INTO orders (amount) VALUES (@amount) RETURNING id", DB.pars(("@amount", 99.99m)), cancellationToken: ct);
```

## Transactions

`RunInTransaction` commits when the action returns and rolls back when it throws, then rethrows the original exception:

```csharp
long orderId = await _db.RunInTransaction(async transaction =>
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

If you catch a failed statement inside the action and carry on, SQL Server usually keeps the transaction, but PostgreSQL has aborted all of it and the commit throws. To recover from an expected failure on PostgreSQL, set a `SAVEPOINT` first and `ROLLBACK TO SAVEPOINT` after it.

Use `transaction`, not `_db`, inside the action: `_db` opens another connection that is not part of the transaction.

For manual control, use `BeginTransactionAsync`. Disposing without a commit rolls back:

```csharp
await using var transaction = await _db.BeginTransactionAsync(ct);
await transaction.ExecuteNonQueryAsync("DELETE FROM sessions", cancellationToken: ct);
await transaction.CommitAsync(ct);
```

Keep transactions short, and do not call other services inside one. On SQL Server, begin, commit and rollback each block a thread for one round trip, because SqlClient has no asynchronous version of them.

## Scripts

`ExecuteSQLScriptWithGo` splits a script on lines that contain only `GO` and runs the batches in order on one connection, so temporary tables and `SET` options carry over. It works on both databases. The result holds the rows of each batch's first result set, as strings.

```csharp
const string script = """
    CREATE TABLE #totals (name NVARCHAR(100), total INT);
    GO
    INSERT INTO #totals SELECT name, COUNT(*) FROM users GROUP BY name;
    GO
    SELECT COUNT(*) FROM #totals;
    """;

List<string> results = await _db.ExecuteSQLScriptWithGo(script, timeout: 600, cancellationToken: ct);
```

For schema changes, use [migrations](./migrations.md).

## Messages, timeouts and cancellation

```csharp
await _db.ExecuteNonQueryAsync(
    "EXEC rebuild_reports",
    infoMessageCallback: message => _logger.LogInformation("{Message}", message), // PRINT, or RAISE NOTICE on PostgreSQL
    timeout: 300, // seconds; the default is 30
    cancellationToken: ct);
```

A timeout asks the server to stop. If the statement finishes before that request arrives, PostgreSQL returns its result as a success; a timeout that is raised means the statement was stopped.

Pass the cancellation token everywhere so that shutdown is not held up by a running query.

## Database differences

| | SQL Server | PostgreSQL |
| --- | --- | --- |
| Parameters | `@name` | `@name` |
| First rows | `SELECT TOP 10 ...` | `... LIMIT 10` |
| Generated key | `OUTPUT INSERTED.id` | `RETURNING id` |
| List parameter | `OPENJSON(@ids)` | `= ANY(@ids)` |
| Current time | `SYSDATETIMEOFFSET()` | `now()` |
| Transaction calls | Block for one round trip | Asynchronous |

## Best practices

- Select the columns you need rather than `*`.
- Stream large results; do not collect them in memory first.
- Check the affected row count when an update must have matched.
- `WITH (NOLOCK)` can return uncommitted, duplicate or missing rows. Use it only where wrong answers are acceptable.

---

[Back to documentation index](./README.md)
