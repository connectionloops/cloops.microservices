# REST Endpoints and Probes

Services talk to each other over NATS. The SDK also runs a small HTTP server for two things: Kubernetes probes, and outside systems that call you, such as webhooks.

It is on by default and listens on port 8080. Settings: [`ENABLE_REST_ENDPOINTS`, `REST_PORT` and `REST_API_SECRET`](./config.md#rest).

| Method | Path | Response |
| --- | --- | --- |
| `GET` | `/healthz` | `200` with `{"status":"ok"}`. The process is up. Use it as the liveness probe |
| `GET` | `/readyz` | `200` or `503`. See [Readiness](#readiness). Use it as the readiness probe |

Both are public, and answer `405` to anything but `GET`.

## Adding endpoints

Create a class in a namespace ending with `Rest`, and mark public methods with `[RestEndpoint]`:

```csharp
using CLOOPS.microservices;
using Microsoft.AspNetCore.Http;
using YourApp.Models;
using YourApp.Services;

namespace YourApp.Rest;

public class OrderEndpoints(OrderService orders)
{
    [RestEndpoint(RestHttpMethod.Get, "/orders/{id:int}", RestAuth.Required)]
    public async Task<IResult> Get(HttpContext context, CancellationToken ct)
    {
        var id = int.Parse((string)context.Request.RouteValues["id"]!);
        var order = await orders.FindAsync(id, ct);
        return order is null ? Results.NotFound() : Results.Ok(order);
    }

    [RestEndpoint(RestHttpMethod.Post, "/webhooks/payments", RestAuth.Required)]
    public async Task<IResult> PaymentWebhook(HttpContext context, CancellationToken ct)
    {
        PaymentEvent? payment;
        try
        {
            payment = await context.Request.ReadFromJsonAsync<PaymentEvent>(ct);
        }
        catch (System.Text.Json.JsonException)
        {
            return Results.BadRequest("Invalid JSON");
        }

        if (payment is null)
        {
            return Results.BadRequest("Empty body");
        }

        await orders.MarkPaidAsync(payment.OrderId, ct);
        return Results.Accepted();
    }
}
```

The class is a singleton, and constructor injection works. At startup the log shows `✅ Mapped REST endpoint: GET /orders/{id:int} -> OrderEndpoints.Get` for each endpoint.

> **Put models in another namespace**, such as `YourApp.Models`. The SDK registers every class in `YourApp.Rest`. In `Development`, .NET checks at startup that each of them can be built, so a `record PaymentEvent(int OrderId)` in there stops the app.

### The attribute

`[RestEndpoint(method, path, auth)]` has three required arguments:

- **`method`**: `RestHttpMethod.Get`, `Post`, `Put`, `Patch`, `Delete`, `Head` or `Options`. `Get` does not also answer `HEAD`.
- **`path`**: starts with `/`.
- **`auth`**: `RestAuth.Public` or `RestAuth.Required`. See [Authentication](#authentication).

Put several attributes on one method to serve several methods or paths.

### Reading the request

A method may take `HttpContext`, `CancellationToken`, both or neither. Nothing else is bound for you:

| What | How |
| --- | --- |
| Route value | `context.Request.RouteValues["id"]` |
| Query | `context.Request.Query["page"]` |
| Header | `context.Request.Headers["X-Signature"]` |
| JSON body | `await context.Request.ReadFromJsonAsync<T>(ct)` |
| Raw body | `await new StreamReader(context.Request.Body).ReadToEndAsync(ct)`. Verify webhook signatures on this |

The token is cancelled when the caller disconnects. For work that must finish anyway, use a [background queue](./background-work-queues.md).

Paths are ASP.NET Core routes, so constraints such as `{id:int}` work: `/orders/x` is then a `404`. **Do not use `{id:regex(...)}`:** the server does not include it, and one such route makes every request fail with `500`, `/healthz` too.

### Return values

| Return type | Response |
| --- | --- |
| `IResult`, `Task<IResult>` | Whatever the result says |
| `string`, `Task<string>` | `200`, `text/plain` |
| `object`, `Task<T>` of any other type | `200`, JSON |
| `void`, `Task` | `204` |
| Any of the above, when the value is `null` | `204`, **not** `404` |

- For `void`, `Task` and `null`, a status or body that the method set itself on `context.Response` is kept.
- A plain type is not supported: `Order Get()` stops startup. Use `object` or `Task<Order>`. `ValueTask` is not supported either.
- REST JSON uses ASP.NET Core's defaults, not the [SDK's options](./util.md#json) for NATS: enums and `long` values are numbers. Change it with `app.builder.Services.ConfigureHttpJsonOptions(...)`.
- A method may be `static`. Its class may not: static classes are skipped without a warning.

### Errors

An exception that leaves your method becomes a `500` with an empty body, and is logged at `Error`. In `Development` the body shows the exception. That includes a body that `ReadFromJsonAsync` cannot read: catch `JsonException` for invalid JSON, and `InvalidOperationException` for a wrong `Content-Type`, to answer `400`.

### Mistakes that stop startup

- Two endpoints that match the same requests, such as `/a/{x}` and `/a/{y}`, or `/a` and `/A/`. The error names both.
- An endpoint on `GET /healthz` or `GET /readyz`.
- A path without a leading `/`, or an unsupported parameter or return type.
- `RestAuth.Required` without `REST_API_SECRET`.
- A `REST_PORT` that is already in use.

## Authentication

There is one shared secret, `REST_API_SECRET`. An endpoint with `RestAuth.Required` accepts it in either header:

```http
Authorization: Bearer <REST_API_SECRET>
```

```http
X-CLOOPS-REST-SECRET: <REST_API_SECRET>
```

A missing or wrong secret gives `401` with an empty body, and your method is not called. If a `Bearer` token is present, only that one is checked.

If a vendor signs its webhooks instead, make the endpoint `Public` and check the signature in your method. There are no users or roles. The server speaks plain HTTP, so end TLS at your ingress.

## Readiness

`/readyz` tells Kubernetes whether the pod may receive traffic. It only reads memory. A background prober checks each dependency you have configured:

| Check | Exists when | When it fails |
| --- | --- | --- |
| `nats` | `NATS_URL` is not empty (unset = localhost) | `503` |
| `sql` | `CNSTR` is set | `503` |
| `tigerbeetle` | `TB_ADDRESSES` is set | `503` |
| `redis` | `REDIS_CONNECTION_STRING` is set | `200` with `{"ready":true,"degraded":"redis not ready"}` |

| State | Response |
| --- | --- |
| Ready | `200` with `{"ready":true}` |
| Not ready | `503` with `{"ready":false,"reason":"sql not ready"}`. Several are separated by `; ` |
| Stopping | `503` with `{"ready":false,"reason":"shutting down"}` |

- Each check runs about every 10 seconds, or every 2 seconds while it is failing, with a 2 second timeout and some jitter.
- A pod is not ready until every required check has succeeded once. After that it takes 3 failures in a row to make it not ready, and one success to make it ready again.
- Redis is only the second cache level. The service still works without it, so it never takes pods out of rotation.
- A service that does not use NATS must set `NATS_URL=""`, or it never becomes ready.

The log says `✅ Readiness check sql is ready`, and `⚠️ Readiness check sql failed (1/3): ...` with the error. After the third failure it stays silent until the check recovers.

### Your own check

Add a class that implements `IReadinessCheck`, in any namespace. The SDK finds it, and constructor injection works:

```csharp
using CLOOPS.microservices;

namespace YourApp.Checks;

public class VendorApiCheck(IHttpClientFactory http) : IReadinessCheck
{
    public string Name => "vendor-api"; // shown in the public response

    public async Task<bool> IsReadyAsync(CancellationToken ct)
    {
        using var client = http.CreateClient();
        using var response = await client.GetAsync("https://vendor.example.com/health", ct);
        return response.IsSuccessStatusCode;
    }
}
```

Returning `false`, throwing, or taking longer than 2 seconds counts as a failure.

Only require what the service cannot work without: when a shared dependency fails, every pod leaves rotation together. For anything else add `public bool IsRequired => false;`, which reports a failure as `degraded`.

A service, worker or cache can implement it too: the instance that does the work is the one that is probed. If you register such a class yourself, register it by type, for example `AddHostedService<Worker>()`, or as an object. The SDK cannot see what class a factory (`sp => new Worker(...)`) returns, so it would build and probe a second instance, or fail to start if it cannot build one. Only a factory registered as `IReadinessCheck` itself is recognised.

## Startup probe

The port opens **last**, after [migrations and blocking caches](./lifecycle.md#startup-order). Until then a probe gets "connection refused". If that can take longer than your liveness probe allows, Kubernetes restarts the pod in the middle of a migration. Add a startup probe, which holds the others back:

```yaml
startupProbe:
  httpGet: { path: /healthz, port: 8080 }
  periodSeconds: 5
  failureThreshold: 120 # up to 10 minutes
livenessProbe:
  httpGet: { path: /healthz, port: 8080 }
readinessProbe:
  httpGet: { path: /readyz, port: 8080 }
  periodSeconds: 5
```

## Shutdown

On `SIGTERM`, `/readyz` turns `503`, the server stops accepting connections and running requests finish. NATS consumers drain at the same time, and everything else stops after that. [Shutdown order](./lifecycle.md#shutdown-order) has each step and its limit.

By default a stop takes up to 40 seconds: a 30 second window, then 5 for telemetry and 5 for NATS. Give Kubernetes longer than that, because its own default is 30:

```yaml
spec:
  terminationGracePeriodSeconds: 50 # preStop 5 + window 30 + telemetry 5 + NATS 5, and 5 spare; raise it with NATS_DRAIN_TIMEOUT_SECONDS
  containers:
    - name: orders
      lifecycle:
        preStop:
          sleep:
            seconds: 5
```

The `preStop` sleep is needed if the pod receives HTTP traffic. Kubernetes removes a pod from its Service at the same time as it sends `SIGTERM`, so without the sleep a few requests still reach a port that has closed. Services that only use NATS do not need it.

## Turning it off

`ENABLE_REST_ENDPOINTS=False` opens no port at all. That also removes `/healthz` and `/readyz`, the readiness checks and their log lines, so give Kubernetes another kind of probe.

## Metrics and traces

Every endpoint has a duration metric and a trace span, named by its route, such as `/orders/{id:int}`. The probes have neither. See [REST metrics](./metrics.md) and [Tracing](./tracing.md).

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `404` for your endpoint | The namespace doesn't end with `.Rest`, the class is `static`, `abstract` or nested, or the method is not public | Look for `Mapped REST endpoint` in the log |
| `/readyz` stays `503` with `nats not ready` | The service doesn't use NATS, or cannot reach it | Set `NATS_URL=""`, or fix the address |
| `503` with `sql not ready` | The database refuses the connection | The warning in the log has the driver's error |
| `401` with the right secret | The value has a space or line break at its end, or another `Bearer` token is sent too | Compare them. The value of the variable is not trimmed |
| Starts in production, not locally: `Some services are not able to be constructed` | A model in a `Rest`, `Services` or `Controllers` namespace | Move it to another namespace |
| Pod restarts while it migrates | The liveness probe runs before the port is open | Add a [startup probe](#startup-probe) |

---

[Back to documentation index](./README.md)
