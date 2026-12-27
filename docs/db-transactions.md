# SQL Transactions

Part of [Making SQL Database Calls](./db.md).

Use a transaction when several statements must all succeed or all have no effect. It runs on one connection of the `CNSTR` database and cannot span two databases, NATS or HTTP calls. To publish an event together with a change, use the [outbox](./outbox.md); to handle a message only once, the [inbox](./inbox.md).

## RunInTransaction

```csharp
using CLOOPS.microservices;

namespace YourApp.Services;

public class TransferStockService(IDB db)
{
    public Task<bool> MoveAsync(long productId, long from, long to, int count, CancellationToken ct) =>
        db.RunInTransaction(async transaction =>
        {
            var taken = await transaction.ExecuteNonQueryAsync(
                "UPDATE stock SET count = count - @count WHERE product_id = @id AND store_id = @from AND count >= @count",
                DB.pars(("@id", productId), ("@from", from), ("@count", count)), cancellationToken: ct);
            if (taken == 0) return false; // commits, but nothing was changed

            var added = await transaction.ExecuteNonQueryAsync(
                "UPDATE stock SET count = count + @count WHERE product_id = @id AND store_id = @to",
                DB.pars(("@id", productId), ("@to", to), ("@count", count)), cancellationToken: ct);
            if (added == 0) throw new KeyNotFoundException($"Store {to} does not stock {productId}"); // rolls back

            return true;
        }, ct);
}
```

- **Returning commits**, whatever the value. **Throwing rolls back** and rethrows your exception. An error during the rollback never hides it.
- The action must return a value. Return `true` if you have none.
- Use `transaction`, not `db`, inside the action. `db` opens another connection: its writes are not rolled back, and it can wait forever for a lock your own transaction holds.
- The token you pass to `RunInTransaction` covers only the begin and the commit. Pass it to each statement as well.

## Manual control

`BeginTransactionAsync` lets you decide when to commit:

```csharp
await using var transaction = await db.BeginTransactionAsync(ct);

var deleted = await transaction.ExecuteNonQueryAsync("DELETE FROM sessions WHERE expired = 1", cancellationToken: ct);
if (deleted > 10_000)
{
    await transaction.RollbackAsync(ct); // undo without throwing
    return;
}

await transaction.CommitAsync(ct);
```

Always use `await using`. Disposing without a commit rolls back and returns the connection to the pool. A transaction that is never disposed keeps its locks and its connection.

`IDBTransaction` has `ExecuteReadAsync<T>`, `ExecuteScalarAsync<T>` and `ExecuteNonQueryAsync`, like `IDB` but without the message callback, plus `CommitAsync` and `RollbackAsync`. Write your methods against the interface; `DBTransaction` is the SDK's implementation, and you cannot create one yourself.

After `CommitAsync` or `RollbackAsync` the transaction is finished. Do not use it again: PostgreSQL throws, but SQL Server runs the statement without a transaction, and the SDK logs the warning `A statement runs outside its transaction`. For the same reason, do not call `RollbackAsync` inside `RunInTransaction`; throw instead.

## Sharing a transaction

To let several methods take part, pass the transaction along:

```csharp
public Task AddEventAsync(IDBTransaction transaction, long orderId, string name, CancellationToken ct) =>
    transaction.ExecuteNonQueryAsync(
        "INSERT INTO order_events (order_id, name) VALUES (@orderId, @name)",
        DB.pars(("@orderId", orderId), ("@name", name)), cancellationToken: ct);
```

Transactions do not nest. A `RunInTransaction` inside another one is a separate transaction on a second connection. It commits on its own, and can block on rows the outer one has locked.

One statement runs at a time. Do not start statements in parallel with `Task.WhenAll`, or run one inside an `await foreach` over the same transaction; both throw. Load the rows with `ToListAsync` first.

## When a statement fails

If you let the exception leave the action, everything is rolled back. Usually that is all you need.

If you catch it and carry on, the databases differ. SQL Server usually keeps the transaction, without the failed statement. With `XACT_ABORT ON` it rolls back and ends the transaction instead, so the next statement runs outside it, with the same warning as above. PostgreSQL has aborted all of it: every further statement fails, and so does the commit. The SDK makes sure that commit throws instead of silently rolling back.

To recover from an expected failure, set a savepoint first:

```csharp
await transaction.ExecuteNonQueryAsync("SAVEPOINT before_insert", cancellationToken: ct); // SQL Server: SAVE TRANSACTION before_insert
try
{
    await transaction.ExecuteNonQueryAsync(
        "INSERT INTO tags (name) VALUES (@name)", DB.pars(("@name", name)), cancellationToken: ct);
}
catch (DbException)
{
    // SQL Server: ROLLBACK TRANSACTION before_insert
    await transaction.ExecuteNonQueryAsync("ROLLBACK TO SAVEPOINT before_insert", cancellationToken: ct);
}
```

If the connection breaks **during the commit**, you cannot know whether it was saved. Make the work safe to repeat, for example with a unique key.

## Isolation level

There is no parameter for it, so transactions use the database's default, normally `READ COMMITTED`.

**PostgreSQL:** make this the first statement. It lasts for this transaction only.

```csharp
await transaction.ExecuteNonQueryAsync("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE", cancellationToken: ct);
```

**SQL Server:** avoid `SET TRANSACTION ISOLATION LEVEL`. It stays on the pooled connection after the transaction, so later queries that get this connection run with it too. Use a table hint on the statement instead:

```csharp
var balance = await transaction.ExecuteScalarAsync<decimal>(
    "SELECT balance FROM wallets WITH (UPDLOCK, HOLDLOCK) WHERE id = @id", DB.pars(("@id", walletId)), cancellationToken: ct);
```

On PostgreSQL the way to lock a row you are about to change is `SELECT ... FOR UPDATE`.

## Deadlocks and retries

Two transactions that lock the same rows in a different order can deadlock, and the database then ends one of them. The SDK does not retry. Repeat the whole transaction:

```csharp
using CLOOPS.microservices;
using Microsoft.Data.SqlClient;
using Npgsql;

namespace YourApp.Services;

public class RetryingTransaction(IDB db)
{
    public async Task<T> RunAsync<T>(Func<IDBTransaction, Task<T>> action, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await db.RunInTransaction(action, ct);
            }
            catch (Exception ex) when (attempt < 3 && IsConflict(ex))
            {
                await Task.Delay(attempt * 50, ct);
            }
        }
    }

    private static bool IsConflict(Exception ex) =>
        ex is SqlException { Number: 1205 }
        or PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected or PostgresErrorCodes.SerializationFailure };
}
```

The action runs again from the start, so it must not change anything outside the database.

## Keep them short

An open transaction holds a connection and its locks, and keeps the database from cleaning up old rows. Do not call other services inside one: fetch what you need first, or publish afterwards through the outbox. The transaction as a whole has no timeout; each statement has its own, 30 seconds by default.

On SQL Server, begin, commit and rollback each block a thread for one round trip, because SqlClient has no asynchronous version of them.

---

[Back to documentation index](./README.md)
