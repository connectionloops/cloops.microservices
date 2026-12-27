# Lightweight REST Endpoints

`cloops.microservices` is NATS-first, but it includes a small REST server for Kubernetes probes and webhook ingress. This is particularly use for 3p applications that want to invoke services on our platform.

REST endpoints are enabled by default. The SDK starts Kestrel on `REST_PORT` and maps built-in health endpoints plus any app endpoint classes in namespaces ending with `Rest`.

## Built-in endpoints

| Method | Path       | Auth   | Response                                                                                            |
| ------ | ---------- | ------ | --------------------------------------------------------------------------------------------------- |
| `GET`  | `/healthz` | Public | `200 OK` with `{ "status": "ok" }`                                                                  |
| `GET`  | `/readyz`  | Public | `200` with `{ "ready": true }`, otherwise `503` with `{ "ready": false, "reason": "sql not ready" }` |

## Readiness

`/readyz` only reads memory. A background prober checks each dependency you have configured:

| Check         | Exists when                                  | When it fails                                         |
| ------------- | -------------------------------------------- | ----------------------------------------------------- |
| `nats`        | `NATS_URL` is not empty (unset = localhost)  | `503`                                                 |
| `sql`         | `CNSTR` is set                               | `503`                                                 |
| `tigerbeetle` | `TB_ADDRESSES` is set                        | `503`                                                 |
| `redis`       | `REDIS_CONNECTION_STRING` is set             | `200` with `{ "ready": true, "degraded": "redis not ready" }` |

- Each check runs about every 10 seconds, or every 2 seconds while it is failing, with a 2 second timeout and some jitter.
- A pod is not ready until every required check has succeeded once. After that it takes 3 failures in a row to make it not ready, and one success to make it ready again.
- Redis is only the second cache level. The service still works without it, so it never takes pods out of rotation.
- If NATS is down at startup, the SDK keeps retrying and REST keeps serving. A service that does not use NATS must set `NATS_URL=""`, or it never becomes ready.

### Your own check

Add a class that implements `IReadinessCheck`, in any namespace. The SDK finds it, and constructor injection works. A service, worker or cache can implement it too: the instance that does the work is the one that is probed.

If you register such a class yourself, register it by type, for example `AddHostedService<Worker>()`, or as an object. The SDK cannot see what class a factory (`sp => new Worker(...)`) returns, so it would build and probe a second instance, or fail to start if it cannot build one. Only a factory registered as `IReadinessCheck` itself is recognised.

```csharp
using CLOOPS.microservices;

namespace my.app;

public class VendorApiCheck(IHttpClientFactory http) : IReadinessCheck
{
    public string Name => "vendor-api"; // shown in the public response

    public async Task<bool> IsReadyAsync(CancellationToken ct)
    {
        using var response = await http.CreateClient().GetAsync("https://vendor.example.com/health", ct);
        return response.IsSuccessStatusCode;
    }
}
```

Only require what the service cannot work without: when a shared dependency fails, every pod leaves rotation together. For anything else add `public bool IsRequired => false;`, which reports a failure as `degraded`.

## Shutdown

On `SIGTERM`, `/readyz` turns `503` with `"shutting down"`, then:

1. REST stops accepting connections and finishes running requests. NATS consumers drain at the same time, for up to `NATS_DRAIN_TIMEOUT_SECONDS`.
2. Background services and queues stop, in the time that is left.
3. The last traces and metrics are sent, if `OTELENDPOINT` is set.
4. NATS sends its last messages and closes.

Steps 1 and 2 share one window, `HostOptions.ShutdownTimeout`: 30 seconds, or `NATS_DRAIN_TIMEOUT_SECONDS` + 10 if that is longer. Consumers always end within the drain period + 5 seconds (25 by default), even if a handler hangs, which leaves queues and background services at least 5 seconds. Steps 3 and 4 take at most 5 seconds more each, so a stop takes up to 40 seconds. (If you pin `cloops.nats` below 2.1.0, there is no drain period: handlers are cancelled at once, and one that ignores that can use up the whole window.) Give Kubernetes longer than all of it:

```yaml
spec:
  terminationGracePeriodSeconds: 50 # preStop 5 + window 30 + telemetry 5 + NATS 5, and 5 spare; raise it with NATS_DRAIN_TIMEOUT_SECONDS
  containers:
    - name: my-service
      lifecycle:
        preStop:
          sleep:
            seconds: 5
```

The `preStop` sleep is needed if the pod receives HTTP traffic. Kubernetes removes a pod from its Service at the same time as it sends `SIGTERM`, so without the sleep a few requests still reach a port that has closed. Services that only use NATS do not need it.

Two things to watch in your own code:

- In `StopAsync`, pass the token to everything you await: `await nats.PublishAsync(subject, data, cancellationToken: ct)`. While NATS is down a publish without a token waits forever, and the host does not give up on a `StopAsync` that never returns, so the pod runs until Kubernetes kills it.
- Start the app with `App.RunAsync()`. An app that calls `builder.Build()` itself gets no NATS consumers and no readiness checks.

A stop requested while the app is still starting, for example during migrations, exits with code 0. A failed migration does not.

## Configuration

| Variable                | Default | Description                                                    |
| ----------------------- | ------- | -------------------------------------------------------------- |
| `ENABLE_REST_ENDPOINTS` | `True`  | Starts the REST server. When `False`, no port is opened        |
| `REST_PORT`             | `8080`  | Port Kestrel listens on                                        |
| `REST_API_SECRET`       | None    | Shared secret required by endpoints marked `RestAuth.Required` |

## Adding endpoints

Create a class in a namespace ending with `Rest` and mark public methods with `[RestEndpoint]`.

```csharp
using CLOOPS.microservices;
using Microsoft.AspNetCore.Http;

namespace my.app.Rest;

public class WebhookEndpoints
{
    [RestEndpoint(RestHttpMethod.Post, "/webhooks/vendor", RestAuth.Required)]
    public async Task<IResult> VendorWebhook(HttpContext context, CancellationToken ct)
    {
        var payload = await context.Request.ReadFromJsonAsync<VendorPayload>(ct);

        // Call your service here.

        return Results.Accepted();
    }
}
```

REST endpoint classes support the same constructor injection style as services and controllers.

## Authentication

Every app endpoint must choose its auth behavior in the attribute:

```csharp
[RestEndpoint(RestHttpMethod.Get, "/public-status", RestAuth.Public)]
[RestEndpoint(RestHttpMethod.Post, "/webhooks/vendor", RestAuth.Required)]
```

For `RestAuth.Required`, set `REST_API_SECRET` and send either header:

```http
Authorization: Bearer <REST_API_SECRET>
```

or:

```http
X-CLOOPS-REST-SECRET: <REST_API_SECRET>
```

If any endpoint requires auth and `REST_API_SECRET` is missing, the SDK fails startup instead of exposing the endpoint.

## Supported method shape

Supported parameters:

- `HttpContext`
- `CancellationToken`
- no parameters

Supported return values:

- `IResult` or `Task<IResult>`
- object or `Task<object>` as JSON `200`
- `string` as text `200`
- `void` or `Task` as `204`, unless the handler set another status or wrote a body itself

A handler may be a `static` method, but its class must not be `static`: the SDK skips static classes without a warning. Two endpoints that match the same requests, such as `/a/{x}` and `/a/{y}`, stop startup with an error that names both. So does a `REST_PORT` that is already in use.

Keep REST handlers thin. They should parse HTTP input, call services, and return an HTTP result.
