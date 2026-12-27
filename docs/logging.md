# Logging

Inject `ILogger<T>` and log. The SDK writes JSON in production and readable text during development, and adds a trace ID so that you can follow one request through several services. It uses [Serilog](https://serilog.net/) underneath, and is always on.

```csharp
using Microsoft.Extensions.Logging;

namespace YourApp.Services;

public sealed class OrderService(ILogger<OrderService> logger)
{
    public async Task ProcessAsync(Order order, CancellationToken ct)
    {
        try
        {
            await ShipAsync(order, ct);
            logger.LogInformation("Shipped order {OrderId} to {CustomerId}", order.Id, order.CustomerId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to ship order {OrderId}", order.Id);
            throw;
        }
    }

    private static Task ShipAsync(Order order, CancellationToken ct) => Task.CompletedTask; // your work
}
```

## Write logs you can search

**Use placeholders, not string interpolation.** Each placeholder becomes a field that you can filter on:

```csharp
logger.LogInformation("Order {OrderId} was paid", order.Id);  // field OrderId
logger.LogInformation($"Order {order.Id} was paid");          // only text
```

**Pass the exception as the first argument**, not as a placeholder. Otherwise the stack trace is lost.

**Use a scope** to add a field to every line inside it, including lines from other classes:

```csharp
using (logger.BeginScope(new Dictionary<string, object> { ["OrderId"] = order.Id }))
{
    logger.LogInformation("Checking stock");
    logger.LogInformation("Reserving stock");
}
```

Scope fields appear in JSON, not in the readable output.

**Keep secrets and personal data out.** `{@Order}`, with an `@`, writes every property of the object, so use it only on types you know, and never on settings. The SDK does not mask anything in your own messages. It does hide the credentials in `NATS_URL` when it prints it at startup.

## Log levels

| Level | Written by default | With `DEBUG=true` |
| --- | --- | --- |
| `LogTrace` | No | No |
| `LogDebug` | No | Yes |
| `LogInformation`, `LogWarning`, `LogError`, `LogCritical` | Yes | Yes |

Categories that start with `Microsoft` or `System` are only written from `Warning` up, also with `DEBUG=true`. The category is the full name of the `T` in `ILogger<T>`.

`DEBUG=true` also shows more of the SDK itself, such as cache refreshes and the next run of background jobs. It is read at startup, so a change needs a restart.

### Quiet one namespace

Set an environment variable named `Logging__Serilog__LogLevel__` plus the start of the category:

```yaml
env:
  - name: Logging__Serilog__LogLevel__YourApp.Services.Import
    value: Warning
```

Or in `Program.cs`:

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.Logging;
using Serilog.Extensions.Logging;

var app = new App();
app.builder.Logging.AddFilter<SerilogLoggerProvider>("YourApp.Services.Import", LogLevel.Warning);
await app.RunAsync();
```

The usual .NET ways, `Logging__LogLevel__...` and `AddFilter` without `<SerilogLoggerProvider>`, **have no effect** here. A shell cannot `export` a name with a dot; use `env NAME=value dotnet run`.

This can only reduce output. It cannot show `Debug` for one namespace, or `Information` from `Microsoft`.

### Show more of one namespace

For that, replace the SDK's logger:

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

var app = new App();
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("System", LogEventLevel.Warning)
    .MinimumLevel.Override("YourApp.Services.Import", LogEventLevel.Debug)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", app.appSettings.AssemblyName)
    .WriteTo.Console(new CompactJsonFormatter())
    .CreateLogger();
app.builder.Logging.ClearProviders();
app.builder.Logging.AddSerilog(dispose: true);
await app.RunAsync();
```

Everything is then up to you: `DEBUG` and the readable output no longer apply. Lines written inside `new App()` still use the SDK's logger. You can add other Serilog sinks the same way.

## Output

`DOTNET_ENVIRONMENT` chooses the format. It is `Production` when not set, which gives JSON. Any other value, such as `Development`, gives readable text:

```text
[16:55:52 INF 83128869] Shipped order 42 to c-7
```

The parts are time, level, first 8 characters of the trace ID, and message.

In production each line is one JSON object on stdout:

```json
{"@t":"2026-12-25T00:55:45.13Z","@mt":"Shipped order {OrderId} to {CustomerId}","@tr":"618e42cdeacd4c1a5cd5c63a02126a92","@sp":"0bf7239e2c9e684e","OrderId":"42","CustomerId":"c-7","SourceContext":"YourApp.Services.OrderService","ThreadId":23,"ThreadName":".NET TP Worker","Application":"orders"}
```

| Field | Meaning |
| --- | --- |
| `@t` | Time, UTC |
| `@mt` | Message template, with the placeholders not filled in |
| `@l` | Level. **Missing for `Information`** |
| `@x` | Exception with stack trace |
| `@tr`, `@sp` | Trace ID and span ID |
| `SourceContext` | Category, usually the class that logged |
| `Application` | Assembly name |
| `ThreadId`, `ThreadName` | Thread |
| Others | Your placeholders and scopes. Inside requests and NATS handlers, .NET also adds `TraceId`, `SpanId` and `ParentId` |

Any collector that reads container output and parses JSON works, for example [Grafana Alloy](https://grafana.com/docs/alloy/latest/) with Loki. The SDK does not send logs over OTLP, so `OTELENDPOINT` has no effect on them.

The startup banner and `Boostrapping app...` are plain text, not JSON. Remove the banner with `new App((_, _) => "")`.

## Following One Request Across Services

Search your logs for a **trace ID**. Every line written while handling a request carries it, and it travels to other services in HTTP and NATS headers. There is nothing to configure, and it works without a telemetry collector.

```text
[16:55:52 INF 83128869] service A handling REST
[16:55:52 INF 83128869] service B handling NATS
```

| Code running in | Trace ID |
| --- | --- |
| REST handler | Automatic. Continues the caller's `traceparent` header if there is one |
| NATS consumer | Automatic |
| [Background queue](./background-work-queues.md) job | Automatic, from the code that enqueued it |
| Background service or cron job | Start a [span](./tracing.md#your-own-spans) for each run |

If you also export [traces](./tracing.md), the same ID opens the trace.

## Troubleshooting

| Problem | Cause and fix |
| --- | --- |
| `LogDebug` lines are missing | Set `DEBUG=true` and restart |
| `LogTrace` lines are missing | They are never written. Use `LogDebug` |
| No lines from ASP.NET Core or `HttpClient` | They are limited to `Warning`. [Replace the logger](#show-more-of-one-namespace) |
| Local output is JSON | Set `DOTNET_ENVIRONMENT=Development` |
| `LogLevel` in `appsettings.json` is ignored | Put it under `Logging:Serilog:LogLevel`, see [above](#quiet-one-namespace) |
| A filter on level `Information` finds nothing | JSON lines without `@l` are `Information` |
| Your collector reports invalid JSON | The banner and `Boostrapping app...` are plain text |

---

[Back to documentation index](./README.md)
