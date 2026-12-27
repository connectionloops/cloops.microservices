# Services

Services hold your business logic. They take and return plain C# objects and know nothing about NATS messages.

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.Logging;

namespace YourApp.Services;

public class CustomerService(IDB db, ILogger<CustomerService> logger)
{
    public async Task<int> DeactivateAsync(string customerId, CancellationToken ct)
    {
        var changed = await db.ExecuteNonQueryAsync(
            "UPDATE customers SET active = 0 WHERE id = @id",
            DB.pars(("@id", customerId)),
            cancellationToken: ct);
        logger.LogInformation("Deactivated customer {CustomerId}", customerId);
        return changed;
    }
}
```

Put the class in a namespace ending with `Services` and ask for it in any constructor. There is nothing to register.

## Which kind do you need?

| You want to | Write | Where |
| --- | --- | --- |
| Hold business logic | A plain class | `YourApp.Services` |
| Call an external HTTP API | A class that inherits [`BaseHttpService`](./api.calls.md) | `YourApp.Services.Http` |
| Run on a schedule | A class that inherits [`CronBackgroundService`](./background-jobs.md) | `YourApp.Services.Background` |
| Run all the time | A class that inherits .NET's `BackgroundService` | `YourApp.Services.Background` |
| Receive NATS messages | A [controller](./controllers.md) | `YourApp.Controllers` |
| Receive HTTP requests | A [REST endpoint](./rest.md) | `YourApp.Rest` |
| Cache data | A [cache service](./caching.md) | `YourApp.Cache` |

To call another NATS service, inject `ICloopsNatsClient` into a plain service. See [Calling other services](./calling-services.md).

The exact rules are in [Dependency injection](./di.md#what-gets-registered).

## Services are shared

Each service is created once and used by all messages at the same time. So:

- Do not keep data about one message or user in fields.
- Use thread-safe types, such as `ConcurrentDictionary`, for state you do keep.
- Do not hold on to things that live shortly, such as an `HttpClient` or a database connection.

## Hiding a service behind an interface

Declare the interface in the **same namespace**. The SDK then registers the service behind it:

```csharp
namespace YourApp.Services;

public interface IPriceService
{
    decimal PriceOf(string sku);
}

public class PriceService : IPriceService
{
    public decimal PriceOf(string sku) => 9.99m;
}
```

From now on ask for `IPriceService`. Asking for `PriceService` fails, because only the interface is registered. See [Which interface is used](./di.md#which-interface-is-used).

An interface is worth it when you want a fake in tests or have more than one implementation. Otherwise use the class directly.

## HTTP services

```csharp
using System.Net.Http.Json;
using CLOOPS.microservices;

namespace YourApp.Services.Http;

public record Forecast(string City, double TemperatureC);

public class WeatherApi(IHttpClientFactory factory) : BaseHttpService(factory)
{
    public async Task<Forecast?> GetAsync(string city, CancellationToken ct)
    {
        using var http = CreateClient();
        return await http.GetFromJsonAsync<Forecast>($"https://api.example.com/forecast?city={Uri.EscapeDataString(city)}", ct);
    }
}
```

> **Inheriting `BaseHttpService` is what registers it, not the namespace.** A class in `Services.Http` that only injects `IHttpClientFactory` is not registered, and the startup log warns about it. Inherit `BaseHttpService`, or move the class to `Services`.

Timeouts, headers and errors: [Calling HTTP APIs](./api.calls.md).

## Background services

They start with the app and run beside it. A class in `Services.Background` is registered only if it is an `IHostedService`, which `CronBackgroundService` and `BackgroundService` both are.

Other classes cannot inject a background service. Put shared logic in a plain service and let both use it. An exception that leaves `ExecuteAsync` of a `BackgroundService` stops the whole app.

See [Background jobs](./background-jobs.md), and [Lifecycle](./lifecycle.md) for the order of starting and stopping.

[Back to documentation index](./README.md)
