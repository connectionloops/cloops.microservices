# Manticore

Part of [Data Persistence](./data-persistence.md).

Use [Manticore Search](https://manual.manticoresearch.com/) for full-text search and for filtering entity masters by many properties. Treat an index as a copy you can rebuild: keep the source of truth in [SQL](./mssql.md).

## Setup

Set `MANTICORE_URL` and inject `IManticore`. Without it, nothing is registered.

```bash
docker run -d -t --name manticore -p 127.0.0.1:9308:9308 manticoresearch/manticore:29.9.0
export MANTICORE_URL=http://localhost:9308   # the HTTP port, not the MySQL port 9306
```

## Example

```csharp
namespace YourApp.Models;

public record Ticket(long Id, string Title, string Status, string CustomerId, DateTime CreatedAt)
{
    public string? TitleHighlight { get; init; }
}
```

```csharp
using CLOOPS.microservices;
using YourApp.Models;

namespace YourApp.Services;

public class TicketIndex(IManticore manticore)
{
    public Task<bool> CreateAsync(CancellationToken ct) => manticore.EnsureTableAsync("tickets",
    [
        ("title", "text"),
        ("status", "string"),
        ("customer_id", "string"),
        ("created_at", "timestamp"),
    ], ct: ct);

    public Task SaveAsync(Ticket ticket, CancellationToken ct) => manticore.ReplaceAsync("tickets", ticket, ct);

    public Task<ManticorePage<Ticket>> SearchAsync(string text, string customerId, string[] statuses, int page, CancellationToken ct)
    {
        var search = new ManticoreQuery("tickets")
        {
            Match = Manticore.EscapeMatch(text),
            Where = { $"customer_id = {customerId}" },
            Highlight = ["title"],
            OrderBy = "WEIGHT() DESC, id DESC",
            Offset = page * 20,
            Limit = 20,
        };
        if (statuses.Length > 0) search.Where.Add($"status IN ({statuses})");

        return manticore.SearchAsync<Ticket>(search, ct);
    }
}
```

`ManticorePage<T>` has `Items` for the page and `Total` for all matches.

### Search options

`ManticoreQuery` takes the table, and:

| Property | Default | Meaning |
| --- | --- | --- |
| `Match` | None | Full-text expression. Empty matches every document |
| `Where` | None | Filters, joined with `AND` |
| `Columns` | `*` | Columns to return |
| `Highlight` | None | Text columns to mark matches in. `title` comes back as `title_highlight` |
| `OrderBy` | None | Sort order. End with `id`, so that pages never overlap |
| `Offset`, `Limit` | `0`, `20` | The page |
| `Options` | None | More query options, such as `field_weights=(title=3)`. `max_matches` and `cutoff` are already set |

## Methods

| Method              | Use it to                                                                    |
| ------------------- | ---------------------------------------------------------------------------- |
| `SearchAsync<T>`    | Get one page of matches, with the total                                      |
| `QueryAsync<T>`     | Run any other `SELECT`, such as a `GROUP BY`                                 |
| `ExecuteAsync`      | Run any other statement and get the number of affected documents             |
| `ReplaceAsync`      | Insert a document, or replace the whole document with the same `Id`          |
| `ReplaceManyAsync`  | Replace many documents, in batches of up to 1,000 documents or about 8 MB    |
| `UpdateAsync`       | Change some attributes of one document. `false` if it does not exist or already has these values |
| `DeleteAsync`       | Delete documents by id, and get how many existed                             |
| `EnsureTableAsync`  | Create a table, or add its missing columns                                   |

```csharp
bool changed = await manticore.UpdateAsync("tickets", id, new { Status = "CLOSED" }, ct);
long deleted = await manticore.DeleteAsync("tickets", [id], ct);
```

`QueryAsync` reads any columns into any class or record, and also into `JsonObject`:

```csharp
public record StatusCount(string Status, long Count);

public Task<IReadOnlyList<StatusCount>> CountByStatusAsync(CancellationToken ct) =>
    manticore.QueryAsync<StatusCount>($"SELECT status, COUNT(*) AS count FROM tickets GROUP BY status", ct);
```

The SQL must be an interpolated string (`$"..."`), even without values.

## Writing safe queries

There are two kinds of escaping, and they do different jobs.

**SQL values** are always escaped for you. Write the value in braces, without quotes. A list fills an `IN (...)`.

```csharp
await manticore.ExecuteAsync($"UPDATE tickets SET status = {status} WHERE customer_id = {customerId}", ct);
```

If a table or column name is in a variable, write `{table:name}`. Only letters, digits and `_` are accepted.

Quotes around a value, as in `'{status}'`, throw an `ArgumentException`. So do `null` and an empty list.

**Full-text operators** such as `-`, `"` and `@` have a meaning inside a match expression. Pass user text through `Manticore.EscapeMatch`, then add your own operators around it:

```csharp
// At least 30% of the words must match, in the title or the description.
var match = $"@(title,description) \"{Manticore.EscapeMatch(text)}\"/0.3";

var search = new ManticoreQuery("tickets") { Match = match };
var rows = await manticore.QueryAsync<Ticket>($"SELECT * FROM tickets WHERE MATCH({match}) LIMIT 50", ct);
```

`EscapeMatch` replaces the wildcards `*`, `?` and `%` with spaces. Skip the match when the text is empty or only wildcards such as `?`: `@title` with nothing after it is a syntax error.

`Columns`, `OrderBy` and `Options` on `ManticoreQuery`, and the column types and options of `EnsureTableAsync`, are plain SQL. Never build them from user input. Highlights are not HTML-encoded, so encode or sanitize them before showing them in a page.

## How types map

- Names are snake_case: `CreatedAt` is `created_at`. Use `[JsonPropertyName]` for anything else.
- `DateTime` and `DateTimeOffset` are stored as unix seconds, in a `timestamp` or `bigint` column. Fractions of a second are dropped.
- A `timestamp` column only holds dates from 1970 to 2106. Other dates, including `default(DateTime)`, are silently stored as a wrong date. Use `bigint` if they can occur, for example for a date of birth.
- Enums are stored by name. Objects and string arrays need a `json` column. Integer arrays need `multi` or `multi64`.
- Manticore has no `NULL`. A null property is left out and reads back as `0`, `""` or an empty value. In `UpdateAsync` a null leaves the column unchanged; pass `""` or `0` to clear it.
- `int` columns are unsigned. Use `bigint` if a value can be negative.
- `Id` is filled when the query selects `id` or `*`. Set it yourself when writing: without it, or with `0`, each write adds a new document.

## Paging

`SearchAsync` raises Manticore's `max_matches` to cover the requested page, so pages past row 1,000 work, but each one costs more memory. To read a whole table, page by id instead:

```csharp
long last = 0;
while (true)
{
    var page = await manticore.SearchAsync<Ticket>(
        new ManticoreQuery("tickets") { Where = { $"id > {last}" }, OrderBy = "id ASC", Limit = 500 }, ct);
    if (page.Items.Count == 0) break;
    last = page.Items[^1].Id;
}
```

`QueryAsync` sends your SQL as it is, so Manticore's own limits apply: 20 rows without a `LIMIT`, and nothing past row 1,000 without `OPTION max_matches`.

## Errors

Every failure of a call is a `ManticoreException`, including errors that Manticore sends with HTTP 200. Only cancelling your own token throws `OperationCanceledException`. `Rejected` tells you whether to retry:

- `true`: Manticore refused the request, for example because of an unknown column. Retrying will not help.
- `false`: Manticore was unreachable, overloaded or slower than the 30 second timeout. Also `false` when the reply does not fit your row type; retrying does not help then, so check the type.

`ReplaceManyAsync` leaves out the documents Manticore rejects, writes the others, then throws a `ManticoreBulkException`. Its `Failures` list a `ManticoreBulkFailure` for each: the `Document` you passed in and the `Error`, Manticore's reason. `ReplaceAsync` throws the same exception, with one failure.

```csharp
try
{
    await manticore.ReplaceManyAsync("tickets", tickets, ct);
}
catch (ManticoreBulkException ex)
{
    foreach (var failure in ex.Failures)
        logger.LogError("Ticket {Id} was not indexed: {Error}", ((Ticket)failure.Document).Id, failure.Error);
}
```

After 100 rejected documents it stops and sets `StoppedEarly`, because the table probably does not fit them. If Manticore becomes unreachable part way, it stops with a plain `ManticoreException`. In both cases, fix the cause and run the whole call again.

Repeating a write is only safe when every document has an `Id`. Without one, each attempt adds the document again. This also applies inside one `ReplaceManyAsync` call, which resends a batch after a dropped connection.

The SDK does not retry. To change the 30 second timeout or add headers, configure the HTTP client by its name in `Program.cs`:

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;

var app = new App();
app.builder.Services.AddHttpClient(Manticore.ClientName, client => client.Timeout = TimeSpan.FromSeconds(60));
await app.RunAsync();
```

`HTTP_TIMEOUT_SECONDS` does not affect it.

## Creating and changing a table

Call `EnsureTableAsync` at startup, before the first write: writing to a missing table fails. It creates the table, or adds the columns it lacks. Do not list `id`; every table has it. Table options go in `options`, for example `"min_infix_len='2'"` to search for parts of words. They only apply when the table is created.

It is safe on every replica. It returns `true` on the one replica that added a column to an existing table. Old documents have no value for that column, so reindex them then.

It never changes a column's type or removes a column. For that, create a table under a new name, fill it, and switch.

`UpdateAsync` cannot change `text` columns, or arrays inside `json` columns. Replace the document instead.

## Keeping the index in step

A search sees a document as soon as the write returns. But the index is a second store, so it can lag behind your database or miss a change when a write fails in between. To avoid that:

- Write to the database first. Save an event in the same transaction with the [outbox](./outbox.md), and let a consumer update the index. It retries until the write succeeds.
- In the consumer, read the current row from the database and replace the whole document. Then a late or repeated event does no harm.
- Keep a job that reindexes everything with `ReplaceManyAsync`, for new columns and for repairs.

If a decision depends on the value, read it from the database.

## Watching it

- `✅ Configured Manticore` at startup means `MANTICORE_URL` was found. The SDK does not connect at that point.
- Calls appear as outgoing HTTP spans and in the HTTP client metrics, see [Tracing](./tracing.md). The SQL is not recorded.
- `/readyz` does not check Manticore. [Add your own check](./rest.md#your-own-check) if the service is useless without it.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `Remove the quotes around the value` | Write `{status}`, not `'{status}'` |
| `Manticore does not accept an empty IN list` | Leave the filter out when the list is empty |
| A property is always empty | The column has another name. `CustomerId` reads `customer_id` |
| Only 20 rows | Add a `LIMIT`, or set `Limit` |
| Part of a word finds nothing | Create the table with `min_infix_len` |
| `Manticore is unreachable or timed out` | Wrong host, or port 9306 instead of 9308 |

---

[Back to documentation index](./README.md)
