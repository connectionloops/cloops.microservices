# SQL Server and PostgreSQL

Part of [Data Persistence](./data-persistence.md).

Use a relational database for most application data: related tables, flexible queries, joins and transactions. The SDK gives you `IDB` for raw SQL and runs your migrations at startup. Both work with SQL Server and PostgreSQL.

For balances and money movement, use [TigerBeetle](./tigerbeetle.md).

## Which one?

Use the one your team already runs. The SDK supports both equally, with two small differences: PostgreSQL has fully asynchronous transactions, and it takes arrays as parameters. The SQL you write is specific to one of them, so changing later means rewriting queries.

## Turn it on

Set `CNSTR`. Its form [selects the database](./db.md#connecting), which must already exist:

```bash
CNSTR="postgres://app:password@localhost:5432/shop"                # PostgreSQL
CNSTR="Server=localhost;Database=shop;User Id=app;Password=..."    # SQL Server
```

For a local PostgreSQL:

```bash
docker run -d --name shop-db -p 127.0.0.1:5432:5432 \
  -e POSTGRES_USER=app -e POSTGRES_PASSWORD=password -e POSTGRES_DB=shop postgres:17
```

## First migration

Create `migrations/001.create.customers.sql`:

```sql
CREATE TABLE customers
(
    id    uuid PRIMARY KEY, -- UNIQUEIDENTIFIER on SQL Server
    email varchar(320) NOT NULL UNIQUE
);
```

Copy the folder to the build output, in your `.csproj`:

```xml
<ItemGroup>
  <Content Include="migrations/**/*.sql" CopyToOutputDirectory="PreserveNewest" />
</ItemGroup>
```

The script runs once, at the next start.

## First query

```csharp
using CLOOPS.microservices;

namespace YourApp.Services;

public class Customer
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
}

public class CustomerService(IDB db)
{
    public Task AddAsync(Customer customer, CancellationToken ct) =>
        db.ExecuteNonQueryAsync(
            "INSERT INTO customers (id, email) VALUES (@id, @email)",
            DB.pars(("@id", customer.Id), ("@email", customer.Email)), cancellationToken: ct);

    public Task<Customer?> FindAsync(string email, CancellationToken ct) =>
        db.ExecuteReadAsync<Customer>(
            "SELECT id, email FROM customers WHERE email = @email",
            DB.pars(("@email", email)), cancellationToken: ct).FirstOrDefaultAsync(ct).AsTask();
}
```

`/readyz` now includes the check `sql`, so the pod gets traffic only when the database answers.

## A second database

`CNSTR` is one database. Register others yourself in `Program.cs`, with a key:

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;

var app = new App();
app.builder.Services.AddKeyedSingleton<IDB>("reporting",
    new DB(Environment.GetEnvironmentVariable("REPORTING_CNSTR")!));
await app.RunAsync();
```

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;

namespace YourApp.Services;

public class ReportService([FromKeyedServices("reporting")] IDB reporting)
{
    public Task<int> CountAsync(CancellationToken ct) =>
        reporting.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM orders", cancellationToken: ct);
}
```

It can be another kind of database than `CNSTR`. Keep `CNSTR` set: with only a keyed `IDB`, the built-in readiness check finds no database to probe and startup fails. Migrations, the outbox and the inbox use `CNSTR` only, and `/readyz` checks only `CNSTR` unless you [add a check](./rest.md#your-own-check). A transaction cannot span two databases.

## Where to go next

- [Making SQL Database Calls](./db.md): reading, writing, parameters, scripts, timeouts and errors
- [Mapping SQL Results](./db-mapping.md): how columns become properties
- [SQL Transactions](./db-transactions.md): commit, rollback, isolation and deadlocks
- [Database Migrations](./migrations.md): order, failures and rolling deploys
- [Outbox](./outbox.md) and [Inbox](./inbox.md): publish an event only if a transaction commits, and handle a message once

---

[Back to documentation index](./README.md)
