# Utilities

`BaseUtil` has the SDK's static helpers for JSON, cron and the NATS connection. Give your project its own `Util` that inherits from it, so the SDK's helpers and yours are in one place:

```csharp
using CLOOPS.microservices;

namespace YourApp;

public class Util : BaseUtil
{
    public static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength] + "…";
}
```

```csharp
var json = Util.Serialize(order);         // from the SDK
var title = Util.Truncate(order.Title, 40); // yours
```

New projects from the template already have this class. You can also call `BaseUtil.Serialize(...)` directly. The JSON members come from `BaseNatsUtil` in `cloops.nats`, which `BaseUtil` inherits.

## JSON

| Member | What it does |
| --- | --- |
| `Serialize<T>(obj)` | Returns the JSON, or `null` when `obj` is `null` |
| `Deserialize<T>(json)` | Returns the object. **Throws `JsonException`** when the text is not valid JSON or doesn't fit `T`. Returns `null` only for the JSON `null` |
| `JsonSerializerOptions` | The options both use. NATS messages use them too |

What the options do:

- Property names are written in camelCase and read in any case.
- Enums are written as their names: `"Shipped"`. Names and numbers are both read.
- `long` and `ulong` are written as **strings**, because JavaScript rounds large numbers. Strings and numbers are both read.
- Numbers of any type are also read from strings.
- `null` values are written.

```csharp
Util.Serialize(new { Id = 5L, Day = DayOfWeek.Friday, Note = (string?)null });
// {"id":"5","day":"Friday","note":null}
```

`JsonSerializerOptions` is one shared object. Don't change it: that would change every NATS message of the service. For other rules, copy it:

```csharp
var indented = new JsonSerializerOptions(Util.JsonSerializerOptions) { WriteIndented = true };
```

To call an API that uses the same style, pass it to .NET's own methods: `response.Content.ReadFromJsonAsync<Order>(Util.JsonSerializerOptions, ct)`.

## Cron

| Member | What it does |
| --- | --- |
| `GetCronExpression(cron)` | Parses five fields, six with seconds first, or a macro such as `@hourly`. Throws `CronFormatException` when it is invalid |
| `AwaitUntilNextOccurrenceAsync(...)` | An extension method on the result, in the namespace `CLOOPS.microservices.Extensions`. Waits for the next occurrence. See [Writing the loop yourself](./background-jobs.md#writing-the-loop-yourself) |

```csharp
var schedule = Util.GetCronExpression("0 9 * * *"); // every day at 09:00
DateTimeOffset? next = schedule.GetNextOccurrence(DateTimeOffset.UtcNow, TimeZoneInfo.Local);
```

To run a job on a schedule, use [`CronBackgroundService`](./background-jobs.md) instead.

## NATS connection

For code that needs NATS while the app is starting. Handlers and requests don't need these.

| Member | What it does |
| --- | --- |
| `IsNatsConnected(client)` | `true` when the connection is open now. `false` for a `null` client |
| `WaitForNatsConnectionAsync(client, ct, timeout, pollInterval)` | Waits for an open connection. Returns `false` on a timeout, on cancellation or for a `null` client. It does not throw |
| `NatsConnectionWaitTimeout` | The default `timeout`: 60 seconds |
| `NatsConnectionPollInterval` | The default `pollInterval`: 250 ms |

```csharp
if (!await Util.WaitForNatsConnectionAsync(nats, ct, timeout: TimeSpan.FromSeconds(10)))
{
    logger.LogWarning("NATS is not connected yet");
}
```

## Types

`IsAssignableToOpenGeneric(type, openGenericType)` tells whether a class inherits from an open generic class, also through its base classes. It does not look at interfaces.

```csharp
var isCache = Util.IsAssignableToOpenGeneric(typeof(OrderCache), typeof(BaseCacheService<>)); // true
```

---

[Back to documentation index](./README.md)
