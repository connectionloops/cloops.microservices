# Mapping SQL Results

Part of [Making SQL Database Calls](./db.md).

`ExecuteReadAsync<T>` turns each row into a `T`. `T` can be your own type, a single value, or a `JsonObject`. The rules are the same on SQL Server and PostgreSQL, on `IDB` and inside a transaction.

## Objects

```csharp
public class Customer
{
    public Guid Id { get; set; }
    public string Email { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }   // from created_at
    public CustomerStatus? Status { get; set; }     // from a number or a name
    public byte[]? Photo { get; set; }
    public List<string> Tags { get; set; } = [];    // parsed from a JSON column
}

public enum CustomerStatus { Active = 1, Blocked = 2 }
```

**The type needs a parameterless constructor.** Records work if they have properties instead of constructor parameters:

```csharp
public record OrderRow // not: record OrderRow(long Id, decimal Amount)
{
    public required long Id { get; init; }
    public decimal Amount { get; init; }
}
```

A positional record throws `ArgumentException` (`does not have a default constructor`) on the first row. A query that returns no rows hides the mistake.

**Columns match properties by name**, ignoring case. If no column has the property's exact name, underscores are ignored too, so `created_at` fills `CreatedAt`. The property must be public and have a setter; `init` and `private set` count.

| Case | Result |
| --- | --- |
| Column without a property | Ignored |
| Property without a column | Keeps its initial value, even if it is `required`. No error, so check for typos |
| Same column name twice, for example in a join | The last one wins. Give columns an alias |

`[JsonPropertyName]` has no effect on columns. Use an SQL alias: `SELECT cust_nm AS name`.

The mapping is compiled once per type and set of columns, then reused.

## Nulls

`NULL` sets the property to its type's default, also when it has an initial value: `0`, `false`, or `null` for a `string`. Make the property nullable if the difference matters.

There are two exceptions:

- A property parsed from JSON becomes an empty list or object. See [JSON columns](#json-columns).
- With `string` itself as `T`, `NULL` arrives as an empty string.

## Conversions

A column is converted when its type differs from the property's:

| To | From |
| --- | --- |
| Number | Any number that fits. A fraction into an integer throws `InvalidCastException`, and too large a value `OverflowException` |
| `string` | Any simple type, in invariant format |
| Enum | A number, or a name in any case. An unknown name throws; an unknown number does not |
| `Guid` | `uniqueidentifier`, `uuid` or text |
| `DateTimeOffset` | An offset type, or a time without offset, which is taken as UTC |
| `DateTime` | A date, a time without offset, or an offset type, which is converted to UTC |
| `DateOnly`, `TimeOnly` | A `date` or `time` column. For a timestamp, write `CAST(created_at AS date)` |
| `byte[]` | `varbinary` or `bytea` |

`ExecuteScalarAsync<int>` rounds a fraction instead of throwing.

The `Kind` of a `DateTime` depends on the column: `Utc` from `datetimeoffset` and `timestamptz`, `Unspecified` from types without offset. Prefer `DateTimeOffset`, which has no such trap.

## JSON columns

Lists, arrays, dictionaries, `JsonObject` and your own classes are parsed from a text, `json` or `jsonb` column. Names are matched in any case, and enums can be names or numbers.

`NULL` becomes an empty list or object, or `null` for `JsonObject`. For lists, declare the property as `List<T>` or an array: other list types, such as `IReadOnlyList<T>`, throw a `JsonException` on `NULL`.

Text that is not valid JSON throws a `JsonException`.

To write such a column, send the text: `("@tags", BaseUtil.Serialize(tags))`, with `@tags::jsonb` in the SQL on PostgreSQL.

## Single values

Use the type itself when each row is one value: numbers, `bool`, `string`, `char`, `Guid`, enums, `byte[]`, date and time types, and their nullable forms.

```csharp
List<Guid> ids = await db.ExecuteReadAsync<Guid>("SELECT id FROM customers", cancellationToken: ct).ToListAsync(ct);
```

Select exactly one column. With several, `ExecuteReadAsync` takes the last and [`ExecuteScalarAsync`](./db.md#single-values) the first.

## JsonObject

Use it for results without a fixed shape:

```csharp
using System.Text.Json.Nodes;
using CLOOPS.microservices;

namespace YourApp.Services;

public class ExportService(IDB db)
{
    public async Task PrintAsync(CancellationToken ct)
    {
        await foreach (var row in db.ExecuteReadAsync<JsonObject>("SELECT * FROM customers", cancellationToken: ct))
        {
            Console.WriteLine(row["email"]?.GetValue<string>());
        }
    }
}
```

- Keys are the column names as the database returns them. PostgreSQL lowercases names that are not quoted.
- `NULL` becomes a JSON `null`, and bytes become base64 when written as JSON.
- Text that starts with `{` and ends with `}`, or the same with `[` and `]`, is parsed as JSON. If it is not valid JSON, reading throws. Use a typed `string` property for free text such as `[draft]`.
- Two columns with the same name throw an `ArgumentException`. Give them aliases.

---

[Back to documentation index](./README.md)
