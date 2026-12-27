# Dependency Injection

The SDK registers your classes for you, based on their namespace. Put a class in the right namespace, then ask for it in a constructor.

```csharp
using YourApp.Services;

namespace YourApp.Rest;

public class ReportEndpoints(ReportService reports)
{
    public ReportService Reports => reports;
}
```

`Program.cs` stays this short:

```csharp
using CLOOPS.microservices;

var app = new App();
await app.RunAsync();
```

## What gets registered

| Kind | Namespace ends with | The class must also | Registered as |
| --- | --- | --- | --- |
| [Controller](./controllers.md) | `Controllers` | | Its interface, or else itself |
| [Service](./services.md) | `Services` | | Its interface, or else itself |
| [Background service](./services.md#background-services) | `Services.Background` | Be an `IHostedService` | `IHostedService` only, so it cannot be injected |
| [HTTP service](./api.calls.md) | Any | Inherit `BaseHttpService` | Its interface, or else itself |
| [REST endpoints](./rest.md) | `Rest` | | Itself, and its interface |
| [Cache service](./caching.md) | `.Cache` | Inherit `BaseCacheService<T>` and have `[CacheConfig]` | Itself, its interface, and `IHostedService` |
| [Readiness check](./rest.md#readiness) | Any | Implement `IReadinessCheck` | Itself. `/readyz` uses it |

Everything is a **singleton**: one object for the life of the app, shared by all threads.

[Consumer hooks](./consumer-hooks.md#registering) are not found this way. You register them.

### Matching the namespace

- Only the **end** counts. `YourApp.Services` and `YourApp.Orders.Services` match. `YourApp.Services.Orders` does not.
- Upper and lower case do not matter.
- Whole parts are compared. `YourApp.WebServices` does not match and logs a warning: `Classes in YourApp.WebServices are not registered: the namespace must end with .Services`. Other near misses are not reported, except [HTTP services](./api.calls.md) that do not inherit `BaseHttpService`.
- Folders do not matter, only the `namespace` line.

### What is skipped

- Abstract and static classes, structs and interfaces.
- Classes nested in another class.
- **Other projects.** Only the assembly that starts the app is searched. [Register](#registering-your-own-things) classes from libraries yourself.

Generic classes are not skipped. `Repository<T>` in `Services` works without an interface. With an interface in the same namespace it stops the app with `Cannot instantiate implementation type`: put that interface in another namespace and register the pair yourself.

> **Keep messages, records and options out of these namespaces.** The SDK registers them like any class. With `DOTNET_ENVIRONMENT=Development` the app then refuses to start, because it cannot create a record that needs a `string`. Use `YourApp.Messages` or `YourApp.Models`.

### Which interface is used

The SDK looks at the interfaces the class implements that are in the **same namespace** and start with `I`:

1. `I` + the class name wins: `OrderService` is registered as `IOrderService`.
2. Otherwise the first one is used, whatever its name.
3. If there is none, the class is registered as itself.

When 1 applies but another interface comes first, both resolve to the same object.

For controllers, services and HTTP services, only the interface can then be injected, not the class. [Controllers with consumers must not have one](./controllers.md#controllers-and-interfaces).

If two classes implement the same interface, injecting it gives you one of them, and which one is not defined. Inject `IEnumerable<IMyInterface>` to get all, or register the one you want.

## What you can inject

| Type | Available when |
| --- | --- |
| `ILogger<T>`, `IHttpClientFactory`, `HybridCache`, `IServiceProvider` | Always |
| `BaseAppSettings` and [your own `AppSettings`](./config.md#extending-appsettings) | Always |
| [`IBackgroundQueue`](./background-work-queues.md), [`IFeatureFlags`](./feature-flags.md) | Always |
| [`IOutbox`, `IInbox`](./outbox.md) | Always, but they work only when turned on |
| [`ICloopsNatsClient`](./calling-services.md) | `NATS_URL` is not empty |
| [`IDB`](./db.md) | `CNSTR` |
| [`IObjectStore`](./min-io.md) | `MINIO_ENDPOINT` and its keys |
| [`IManticore`](./manticore.md) | `MANTICORE_URL` |
| [`TigerBeetle.Client`](./tigerbeetle.md) | `TB_ADDRESSES` |
| [`IIdGenerator<long>`](./snowflake-id.md) | `ENABLE_SNOWFLAKE_ID` |
| [`INatsTokenMintingService`](./ui-jwt-auth.md) | Both of its variables |

## Registering your own things

Use `app.builder.Services` between `new App()` and `RunAsync()`. It is the normal .NET `IServiceCollection`.

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using YourApp.Models;

var app = new App();
app.builder.Services.AddSingleton(TimeProvider.System);
app.builder.Services.AddSingleton(new PricingOptions { Currency = "EUR" });
await app.RunAsync();
```

### Replacing a registration

The last registration wins, and yours come after the SDK's. So this replaces the automatic one:

```csharp
app.builder.Services.AddSingleton<IPriceService, FixedPriceService>();
```

`TryAdd...` methods do nothing here, because something is already registered.

Hosted services add up instead: registering another one runs both.

### Services that live shorter

Your classes are singletons, so they cannot take a scoped service in the constructor. Create a scope for each piece of work:

```csharp
using Microsoft.Extensions.DependencyInjection;
using YourApp.Models;

namespace YourApp.Services;

public class ReportService(IServiceScopeFactory scopes)
{
    public async Task RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<UnitOfWork>();
        await unitOfWork.SaveAsync(ct);
    }
}
```

## Suggested folders

```text
Program.cs
Messages/        records sent over NATS, or a shared schema package
Controllers/     NATS consumers
Rest/            HTTP endpoints
Services/        business logic
  Http/          external APIs
  Background/    scheduled and long-running work
Cache/           cache services
```

## Checking what was registered

The startup log has one line per class, for example:

```text
✅ Registered service: IPriceService -> PriceService
✅ Registered controller (no interface): OrderController
```

Run locally with `DOTNET_ENVIRONMENT=Development`. The app then checks at startup that every class can be created. In production, a missing dependency only shows when the class is first needed.

## Troubleshooting

### Unable to resolve service for type

The full message is `Unable to resolve service for type 'X' while attempting to activate 'Y'`: class `Y` asks for `X`, and nobody registered `X`. Look for `X` in the startup log.

| `X` is | Cause and fix |
| --- | --- |
| Your class, no log line | Wrong namespace, or it is abstract, nested or in another project. See [What gets registered](#what-gets-registered) |
| Your class, the log says `IX -> X` | It is registered behind its interface. Ask for the interface |
| Your class in `Services.Http` | It does not inherit `BaseHttpService`. The startup log says `... is not registered` |
| Your background service | Background services cannot be injected. Move the shared logic to a service |
| `System.String` or another simple type | `Y` is probably a record or options class in a scanned namespace. Move `Y` out |
| `IDB`, `ICloopsNatsClient`, `IObjectStore` ... | The feature is off. Set [its variable](#what-you-can-inject) |

### Other errors

| Message | Cause and fix |
| --- | --- |
| `No service for type '...Controller' has been registered` | A `[NatsConsumer]` class is outside `Controllers`, or [behind an interface](./controllers.md#controllers-and-interfaces) |
| `Cannot consume scoped service 'X' from singleton 'Y'` | [Create a scope](#services-that-live-shorter) |
| `A circular dependency was detected` | Two classes need each other. Move the shared part to a third |

[Back to documentation index](./README.md)
