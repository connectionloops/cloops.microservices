# Calling HTTP APIs

Use an HTTP service to call an API outside your platform, such as a payment provider. To call another service built with this SDK, use [NATS](./calling-services.md) instead.

There is nothing to turn on. `IHttpClientFactory` is always registered, and every client it creates has a 30-second [timeout](#timeouts).

## Create an HTTP service

Write one class per API and inherit from `BaseHttpService`:

```csharp
using System.Net;
using System.Net.Http.Json;
using CLOOPS.microservices;
using YourApp.Services;

namespace YourApp.Services.Http;

public class PaymentsApi(IHttpClientFactory factory, AppSettings settings) : BaseHttpService(factory)
{
    protected override void ConfigureClient(HttpClient client)
    {
        client.BaseAddress = new Uri("https://api.payments.example/v1/"); // end it with a slash
        client.DefaultRequestHeaders.Authorization = new("Bearer", settings.PaymentsApiKey);
    }

    public async Task<Payment?> GetAsync(string id, CancellationToken ct)
    {
        using var client = CreateClient();
        using var response = await client.GetAsync($"payments/{Uri.EscapeDataString(id)}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<Payment>(ct);
    }

    public async Task<Payment> CreateAsync(NewPayment payment, CancellationToken ct)
    {
        using var client = CreateClient();
        using var response = await client.PostAsJsonAsync("payments", payment, ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Payment>(ct))!;
    }
}

public record Payment(string Id, string Status, decimal Amount);
public record NewPayment(string OrderId, decimal Amount);
```

Then inject `PaymentsApi` where you need it.

Call `CreateClient()` in every method, and never keep the client in a field. Your service is a singleton, and a client kept for the life of the app would miss DNS changes. Creating one is cheap: the factory reuses the connections.

### Which classes are registered

The SDK registers a class as a singleton because it **inherits from `BaseHttpService`**, whatever its namespace. We recommend a namespace ending with `Services.Http`. An interface in the same namespace is used as the [service type](./services.md).

A class that takes `IHttpClientFactory` without inheriting is an ordinary service, so it must be in a namespace ending with `Services`. In `Services.Http` it is **not** registered, and the app logs a warning at startup: `YourApp.Services.Http.PaymentsApi is not registered`. A class you register yourself, for example with `AddHttpClient<T>()`, gives no warning.

### `BaseHttpService` members

| Member | What it does |
| --- | --- |
| `CreateClient()` | Returns a new `HttpClient` for one operation. Override it for full control |
| `ConfigureClient(client)` | Override it to set the base address, headers or timeout. Runs on every `CreateClient()` |
| `ClientName` | Name of the client in `IHttpClientFactory`. The default is the full type name, such as `YourApp.Services.Http.PaymentsApi` |
| `Logger` | The logger you passed to the base constructor, or `null`. Passing one is optional |

## Handlers, retries and tokens

Everything `IHttpClientFactory` offers works. Give the client a fixed name:

```csharp
using CLOOPS.microservices;

namespace YourApp.Services.Http;

public class ShippingApi(IHttpClientFactory factory) : BaseHttpService(factory)
{
    protected override string ClientName => "shipping";

    public async Task<string> TrackAsync(string id, CancellationToken ct)
    {
        using var client = CreateClient();
        return await client.GetStringAsync($"parcels/{Uri.EscapeDataString(id)}", ct);
    }
}
```

Then configure that name in `Program.cs`, before `RunAsync()`:

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using YourApp.Http;

var app = new App();
app.builder.Services.AddTransient<ShippingTokenHandler>();
app.builder.Services
    .AddHttpClient("shipping", client => client.BaseAddress = new Uri("https://api.shipping.example/"))
    .AddHttpMessageHandler<ShippingTokenHandler>();
await app.RunAsync();
```

The handler sees every request, so it is the place for a token that expires:

```csharp
using System.Net.Http.Headers;

namespace YourApp.Http;

public class ShippingTokenHandler(ShippingTokens tokens) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(ct));
        return await base.SendAsync(request, ct);
    }
}
```

Handlers must be **transient**.

**Retries.** The SDK does not retry HTTP calls. Add the package `Microsoft.Extensions.Http.Resilience` and call `.AddStandardResilienceHandler()` on the client. It repeats every method, including `POST`, unless you call `options.Retry.DisableForUnsafeHttpMethods()`. It also changes how the [timeout](#timeouts) works.

**Order.** The SDK default is applied first, then your `AddHttpClient(...)` settings, then `ConfigureClient`. The last one wins.

## Timeouts

Every client from `IHttpClientFactory`, including those from `BaseHttpService`, gives up after **30 seconds**. Change the default for the whole service with [`HTTP_TIMEOUT_SECONDS`](./config.md#outgoing-http-calls). A client with its own timeout keeps it, wherever you register it:

```csharp
// In the HTTP service
public class AiApi(IHttpClientFactory factory) : BaseHttpService(factory)
{
    protected override void ConfigureClient(HttpClient client) => client.Timeout = TimeSpan.FromMinutes(3);
}
```

```csharp
// Or in Program.cs, for a named client
app.builder.Services.AddHttpClient("ai", client => client.Timeout = TimeSpan.FromMinutes(3));
```

**What it covers:** the whole call, from connecting to the last byte of the body. Redirects count, and so do all attempts and waits of a retry handler: they share one timeout. The exception is `AddStandardResilienceHandler`: it switches `HttpClient.Timeout` off, so set its `TotalRequestTimeout` instead, and catch `TimeoutRejectedException`.

**What it doesn't cover:** a body you stream yourself, with `HttpCompletionOption.ResponseHeadersRead` or `GetStreamAsync`. The timeout ends when the headers arrive, and a stalled stream then waits forever. Pass the reads a token from a `CancellationTokenSource` with `CancelAfter`.

### Choosing a value

In a durable consumer, the whole handler must finish within the consumer's `AckWait`. Otherwise NATS delivers the message again while the first call is still running. Add up all calls the handler makes one after another, and leave room for the rest of its work.

A consumer also reads messages ahead, and `AckWait` already counts while they wait for a free worker. So when a provider hangs, a short timeout alone doesn't prevent duplicates. **Set [`HeartbeatFor`](./consumer.md#retries-and-long-handlers) on every durable consumer that makes slow HTTP calls:** it then takes one message per free worker.

- **`AckWait` of 30 seconds, the NATS default:** the 30-second timeout is too long. Set `HTTP_TIMEOUT_SECONDS=20` or lower, or raise `AckWait`.
- **Slow calls, such as AI providers:** give that client its own timeout, and set `HeartbeatFor` above it, for example a timeout of 3 minutes with `HeartbeatFor = "4m"`. `HeartbeatFor` only delays redelivery. It doesn't stop a hung call, so you need both.

## Errors

| What happened | What you get |
| --- | --- |
| The API answered 4xx or 5xx | A normal response. `EnsureSuccessStatusCode()`, `GetStringAsync` and `GetFromJsonAsync` turn it into an `HttpRequestException` with a `StatusCode` |
| No connection, DNS failure, TLS failure | `HttpRequestException` with `StatusCode` `null` |
| Timeout | `TaskCanceledException` with a `TimeoutException` inside |
| Your token was cancelled | `TaskCanceledException` without a `TimeoutException` inside |
| The body is not the JSON you expect | `JsonException` |

A timeout is not an `HttpRequestException`, and a [consumer exception handler](./consumer-hooks.md) that matches `TimeoutException` doesn't see it either. Catch it like this:

```csharp
try
{
    await payments.CreateAsync(payment, ct);
}
catch (TaskCanceledException ex) when (ex.InnerException is TimeoutException)
{
    logger.LogWarning("The provider did not answer in time");
    throw; // in a durable consumer, NATS delivers the message again
}
```

Let errors you cannot handle go up. Returning `null` for every failure hides an outage, and a durable consumer then acknowledges a message it did not handle.

A call that timed out may still have worked. Before you repeat a write, send the provider an idempotency key if it accepts one.

## Metrics, traces and logs

With [`OTELENDPOINT`](./config.md#app) set, you get without extra code:

- **Metrics:** .NET's own `http.client.request.duration`, by host, method and status code, plus open connections and active requests.
- **Traces:** one client span per attempt, inside the span of the message or request that caused it.

Every call carries a `traceparent` header while a trace is active, also without a collector. Third parties can see it. See [Tracing](./tracing.md).

The SDK writes no log line per call: .NET logs them at `Information`, and the SDK shows only `Warning` and above for `System.Net.Http`. Log failures yourself.

## Testing

Give the service a factory whose client uses your own handler. See [Unit testing](./unit-testing.md#http-services).

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `Unable to resolve service for type '...Api'` | The class doesn't inherit `BaseHttpService`, is `abstract` or is nested. Or you inject the class while it is registered behind its interface | Inherit from it, or inject the interface |
| Requests go to the wrong path | `BaseAddress` has no slash at the end, or the relative path starts with one | `https://host/v1/` with `payments/1` |
| `The 'InnerHandler' property must be null` | The same handler instance is used twice | Register it with `AddTransient` in `Program.cs` |
| Long calls fail after 30 seconds | The default timeout | [Set your own](#timeouts) |
| An enum or a 64-bit number doesn't fit | The API sends them as strings | Pass `BaseUtil.JsonSerializerOptions` to `ReadFromJsonAsync`. See [Utilities](./util.md#json) |

---

[Back to documentation index](./README.md)
