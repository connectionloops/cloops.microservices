# Services

Services are the primary components in cloops.microservices that contain your business logic. They are similar to services in classic DI-enabled REST applications like Spring and ASP.NET. Services work with **pure C# objects** (no NATS wrappers), making them testable, reusable, and independent of the transport layer.

Few examples of services are:

- `JobService` - A service that processes jobs and returns job results
- `WeatherService` - A service that makes a 3P API call to get weather information
- `DbBnRService` - A service that takes backup of databases on a regular schedule and also provides functions to restore a backup to a database

Services are further divided into three types:

- **Traditional**: Normal services containing business logic. These return pure C# objects.
- **Http**: Services that make third party (3P) HTTP API calls
- **Background**: Services that run in the background and do some activity continuously (typically on a schedule), e.g., some sort of cleanup

> **Important**: Services should **not** contain `[NatsConsumer]` attributes. NATS message handling belongs in **Controllers**. This separation allows services to be tested independently and reused across different contexts.

## Types of services

### Traditional Services

The default type. Traditional services contain your business logic and return pure C# objects. They are called by controllers (which handle NATS messages) or other services.

> **To register a class as a traditional service, it must belong to a namespace ending with `Services`. e.g. `Cljps.Services`**

**Key characteristics:**

- Return pure C# objects (no `NatsMsg<T>` wrappers)
- No `[NatsConsumer]` attributes (those belong in controllers)
- Can be easily unit tested without NATS infrastructure
- Can be reused across different controllers or contexts

Example of a traditional service:

```cs
using Microsoft.Extensions.Logging;

namespace cljps.scheduler.services;

public class HealthService
{
    private readonly ILogger<HealthService> _logger;
    private readonly AppSettings _appSettings;

    public HealthService(ILogger<HealthService> logger, AppSettings appSettings)
    {
        _logger = logger;
        _appSettings = appSettings;
    }

    // Returns pure C# object - no NATS wrappers
    public HealthStatus GetHealthStatus()
    {
        _logger.LogDebug("Getting health status");

        return new HealthStatus
        {
            AppName = _appSettings.AssemblyName,
            Status = "ok",
            Timestamp = DateTimeOffset.UtcNow
        };
    }
}

public class HealthStatus
{
    public string AppName { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTimeOffset Timestamp { get; set; }
}
```

This service would be called by a controller that handles the NATS message. See [Controllers](./controllers.md) for how to handle NATS messages.

#### Registering Services by Interface

Traditional services can be automatically registered with their interface in the dependency injection container. This allows you to inject the interface instead of the concrete implementation, which improves testability and follows dependency inversion principles.

**Convention:**

- The interface must start with "I" (e.g., `IMyService`, `IOrderHandler`, `IOrderProcessor`, etc.)
- The interface must be in the same namespace as the service class
- The service class must implement the interface
- If such an interface exists, the service will be registered as `AddSingleton<Interface, ConcreteType>()`
- If no matching interface is found, the concrete type will be registered directly

**Note:** The interface name does not need to match the service name. `I{ClassName}` is preferred when the class implements several interfaces from its namespace.

**Example:**

```cs
namespace gk.weather.services;

public interface IMyService
{
    public string Hello();
}

public class AutoRegisteredService : IMyService
{
    public AutoRegisteredService()
    {
    }

    public string Hello()
    {
        return "how are you";
    }
}
```

In this example, `AutoRegisteredService` will be automatically registered as `AddSingleton<IMyService, AutoRegisteredService>()` by cloops.microservices. You can then inject `IMyService` in your controllers or other services:

```cs
public class MyController
{
    private readonly IMyService _myService;

    public MyController(IMyService myService)
    {
        _myService = myService;
    }

    // Use _myService here
}
```

**Note:** If you don't want to use interface-based registration, simply omit the interface. The service will still be registered, but as the concrete type only.

### Background Services

These are the services that are continuously doing something in the background (typically on a schedule).

> **To register a class as a background service it has to belong to a namespace ending with `Services.Background` . e.g. `Cljps.Services.Background`**

For anything on a schedule, inherit from `CronBackgroundService`. See [Background jobs](./background-jobs.md).

```cs
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.Logging;

namespace cljps.scheduler.services.background;

/// <summary>Deletes finished jobs a day after they were last updated. One pod does the work.</summary>
public sealed class JobCleanupService(IDB db, ICloopsNatsClient nats, ILogger<JobCleanupService> logger)
    : CronBackgroundService("0 */10 * * * *", logger) // every 10 minutes
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        await using var handle = await nats.AcquireDistributedLockAsync("cljps.cleanup", TimeSpan.FromMilliseconds(500), ct: ct);
        if (handle is null) return; // another pod is cleaning up

        var deleted = await db.ExecuteNonQueryAsync(
            "DELETE FROM jobs WHERE status = @status AND updated_at < @cutoff",
            DB.pars(("@status", "done"), ("@cutoff", DateTime.UtcNow.AddDays(-1))),
            cancellationToken: ct);
        logger.LogInformation("Deleted {Count} old jobs", deleted);
    }
}
```

> If your project pins `cloops.nats` below 2.1.0, the lock is lost after about 30 seconds. See [Older versions](./distributed-locks.md#older-versions).

### Http Services

These are services that uses a http client to call third party (3P) http APIs.

HTTP services are registered as singleton services by the framework. This matters because NATS controllers/consumers are also singletons, so any dependency injected into a controller constructor can be held for the lifetime of the app.

Use `IHttpClientFactory` instead of storing one long-lived `HttpClient` instance. The factory creates fresh logical `HttpClient` instances while pooling the underlying handlers, which avoids port exhaustion and supports handler rotation. For the official Microsoft guidance, see [HTTP requests with IHttpClientFactory - basic usage](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/http-requests?view=aspnetcore-10.0#basic-usage).

People typically create one HTTP service for one coherent external API. e.g.

1. http client to make API calls to Azure.
2. http client to make API calls to GitHub

HTTP services in cloops.microservices should either inherit from `BaseHttpService` or inject `IHttpClientFactory` directly. It is recommended that you create one HTTP service per 3P REST API service. e.g. If you were to incorporate above example, you would create two HTTP services.

1. AzureService
2. GitHubService

each of these will create managed clients through `IHttpClientFactory`, and you wouldn't run into port exhaustion.

> Please note: you wouldn't use this to communicate with other microservices created using cloops.nats. It is mainly for talking to http services not nats based services.

> **To register a class as a http service it has to belong to a namespace ending with `Services.Http` . e.g. `Cljps.Services.Http`**

Example:

```cs
using System.Net.Http.Json;
using CLOOPS.microservices;
using Microsoft.Extensions.Logging;

namespace gk.weather.services.http;

public sealed record Forecast(string City, double TemperatureC);

public sealed class WeatherApiService(IHttpClientFactory httpClientFactory, ILogger<WeatherApiService> logger)
    : BaseHttpService(httpClientFactory, logger)
{
    public async Task<Forecast?> GetForecastAsync(string city, CancellationToken ct)
    {
        using var http = CreateClient();
        http.Timeout = TimeSpan.FromSeconds(10);
        return await http.GetFromJsonAsync<Forecast>($"https://api.example.com/forecast?city={Uri.EscapeDataString(city)}", ct);
    }
}
```

Without its own `Timeout`, a client gives up after 30 seconds. See [Timeouts](./api.calls.md#timeouts).

## Deciding which type of service you'd need

When creating a new service, use the following guidelines to determine which type of service to use:

1. **To make 3P API calls** → Use an **Http Service**

   - When you need to make HTTP requests to third-party REST APIs
   - Examples: Calling external APIs like GitHub, Azure, weather services, payment gateways
   - Remember: This is for external HTTP services, not for communicating with other cloops.nats microservices

2. **To do something continuous in background** → Use a **Background Service**

   - When you need to run scheduled tasks, periodic cleanup, or continuous monitoring
   - Examples: Job cleanup, health checks, scheduled backups, periodic data synchronization
   - These services run continuously and typically operate on a schedule (cron-based)

3. **For business logic** → Use a **Traditional Service**

   - When you need to implement business logic that can be called by controllers or other services
   - Services return pure C# objects (no NATS wrappers)
   - Examples: Order processing logic, data validation, business rule enforcement
   - **Note**: NATS message handling belongs in **Controllers**, not services

4. **For NATS message handling** → Use a **Controller** (not a service)

   - When you need to handle NATS messages using `[NatsConsumer]` attributes
   - Controllers receive `NatsMsg<T>` and return `NatsAck`
   - Controllers call services to perform business logic
   - See [Controllers](./controllers.md) for details

5. **Anything else** → Use a **Traditional Service**
   - Default choice for any business logic that doesn't fit the above categories
   - General-purpose services for your application logic
   - Examples: Data processing, business rule validation, internal utilities

---

[Back to documentation index](./README.md)
