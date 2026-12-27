# Manticore

Part of [Data Persistence](./data-persistence.md).

Use [Manticore Search](https://manual.manticoresearch.com/) for full-text search and for filtering entity masters by many properties. Treat an index as a copy you can rebuild: keep the source of truth in [SQL Server](./mssql.md).

## Setup

| Variable        | Description                                             | Default |
| --------------- | ------------------------------------------------------- | ------- |
| `MANTICORE_URL` | Manticore HTTP address, for example `http://localhost:9308` | None    |

When it is set, `App` registers `IManticore`. When it is empty, nothing is registered.

```bash
docker run -d -t --name manticore -p 127.0.0.1:9308:9308 manticoresearch/manticore:29.9.0
export MANTICORE_URL=http://localhost:9308
```

## Example

```csharp
using CLOOPS.microservices;

namespace yourapp.services;

public record Ticket(long Id, string Title, string Status, string CustomerId, DateTime CreatedAt)
{
    public string? TitleHighlight { get; init; }
}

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

## Methods

| Method              | Use it to                                                                    |
| ------------------- | ---------------------------------------------------------------------------- |
| `SearchAsync<T>`    | Get one page of matches, with the total                                      |
| `QueryAsync<T>`     | Run any other `SELECT`, such as a `GROUP BY`                                 |
| `ExecuteAsync`      | Run any other statement and get the number of affected documents             |
| `ReplaceAsync`      | Insert a document, or replace the whole document with the same `Id`          |
| `ReplaceManyAsync`  | Replace many documents, in batches of up to 1,000 documents or about 8 MB    |
| `UpdateAsync`       | Change some attributes of one document                                       |
| `DeleteAsync`       | Delete documents by id                                                       |
| `EnsureTableAsync`  | Create a table, or add its missing columns                                   |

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

Skip the match when the text is empty or only wildcards such as `?`: `@title` with nothing after it is a syntax error.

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

Every failure is a `ManticoreException`, including errors that Manticore sends with HTTP 200. `Rejected` tells you whether to retry:

- `true`: Manticore refused the request, for example because of an unknown column. Retrying will not help.
- `false`: Manticore was unreachable, overloaded or slower than the 30 second timeout. Also `false` when the reply does not fit your row type; retrying does not help then, so check the type.

`ReplaceManyAsync` leaves out the documents Manticore rejects, writes the others, then throws a `ManticoreBulkException` whose `Failures` list each rejected document and the reason:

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

## Changing a table

Call `EnsureTableAsync` at startup. It is safe on every replica. It returns `true` on the one replica that added a column to an existing table. Old documents have no value for that column, so reindex them then.

It never changes a column's type or removes a column.

`UpdateAsync` cannot change `text` columns, or arrays inside `json` columns. Replace the document instead.
