# Tracing

A trace shows one request as it moves through your services: the REST call, the NATS messages it caused, and the SQL and HTTP calls in each handler. The SDK records this with OpenTelemetry, and puts the same trace ID [in your logs](./logging.md#following-one-request-across-services).

## Turn it on

Set `OTELENDPOINT` to send traces to a collector, as for [metrics](./metrics.md#configuration). There is nothing to add to your code.

Without `OTELENDPOINT` no traces are exported, but trace IDs still travel between services and appear in logs.

## What is traced

| Work | Span name | Notes |
| --- | --- | --- |
| REST request | `GET /orders/{id}` | Not `/healthz` and `/readyz` |
| NATS handler | `orders.created process` | Marked as failed when the handler throws or, on JetStream, does not acknowledge the message |
| NATS publish, request, receive | `orders.created publish`, `... request`, `... receive` | Includes JetStream, KV and acks, with names such as `$JS.ACK publish` |
| `HttpClient` call | `GET` | |
| SQL Server and PostgreSQL command | `select orders`, `postgresql` | Contains the SQL text |
| [Background queue](./background-work-queues.md) job | `queue <name>` | Part of the trace that enqueued it |
| [Outbox](./outbox.md) publish | `outbox publish` | Part of the trace that saved the event |
| Your own | You choose | See [below](#your-own-spans) |

Not traced: Redis, and [background jobs](./background-jobs.md) unless you start a span yourself.

> **SQL text can contain data.** SQL Server literals are replaced by `?`, but PostgreSQL text is exported as you wrote it. Pass values as [parameters](./db.md), which are not exported.

Each span carries the service name, version, pod and cluster, the same [attributes](./metrics.md#labels-that-identify-the-service) as metrics.

## How a trace crosses services

The trace travels in the standard `traceparent` header, over HTTP and NATS. A service continues the trace of its caller, or starts a new one. NATS handlers do this from `cloops.nats` 2.1.0 on; the SDK brings 2.2.0.

**Create a new `NatsHeaders` for each publish.** NATS.Net writes `traceparent` into the headers you pass. Sharing one object between publishes mixes up their traces and is not thread-safe.

## Your own spans

Create an `ActivitySource` named `appSettings.AssemblyName`, which the SDK already listens to. A span makes a slow step visible, and gives background work a trace ID:

```csharp
using System.Diagnostics;
using CLOOPS.microservices;
using Microsoft.Extensions.Logging;

namespace YourApp.Services.Background;

public sealed class CleanupJob(BaseAppSettings settings, ILogger<CleanupJob> logger)
    : CronBackgroundService("0 0 * * * *", logger) // every hour
{
    private readonly ActivitySource source = new(settings.AssemblyName);

    protected override async Task RunAsync(CancellationToken ct)
    {
        using var activity = source.StartActivity("cleanup"); // one trace per run
        activity?.SetTag("cleanup.kind", "expired-orders");
        logger.LogInformation("Cleaning up");
        await Task.Delay(100, ct); // your work
    }
}
```

`StartActivity` returns `null` if nobody listens, hence the `?.`. To mark a span as failed, call `activity?.SetStatus(ActivityStatusCode.Error, "reason")`. Exceptions don't do that by themselves in your own spans.

### Add another source

To export the spans of a library, add its source in `Program.cs`:

```csharp
using CLOOPS.microservices;
using OpenTelemetry.Trace;

var app = new App();
app.builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddSource("Some.Library"));
await app.RunAsync();
```

## Sampling

Every trace is exported by default. To keep fewer, use the standard OpenTelemetry variables. This keeps 10%:

```bash
OTEL_TRACES_SAMPLER=parentbased_traceidratio
OTEL_TRACES_SAMPLER_ARG=0.1
```

Prefer a `parentbased_*` sampler: a service then follows its caller's decision, so traces stay whole.

A trace that is not kept still has an ID, in logs and in the messages to the next service.

## Very high publish rates

Tracing allocates about 1.6 KB per NATS publish. If that matters, switch NATS tracing off at the start of `Program.cs`:

```csharp
using NATS.Client.Core;

NatsInstrumentationOptions.Default.Filter = _ => false;
```

This covers every NATS call in the process. Its messages then carry no trace ID, so logs no longer correlate across NATS.

## At shutdown

The last spans and metrics are sent after everything else has stopped. If the collector does not answer, exit is delayed by at most 5 seconds. Leave room for it in [`terminationGracePeriodSeconds`](./rest.md#shutdown).

## Troubleshooting

| Problem | Check |
| --- | --- |
| No traces at all | The same as for [metrics](./metrics.md#troubleshooting): variable name, gRPC port, `http://` |
| Some traces are missing | Is a sampler set here? With a `parentbased_*` sampler the caller decides: a `traceparent` header that ends in `-00` means "don't keep" |
| A trace stops at one service | Does that service export to the same collector? Does it switch NATS tracing off, or copy messages without their headers? |
| Your own spans are missing | The name of the `ActivitySource` must be the assembly name, or [added](#add-another-source) |
| Logs of a background job have no trace ID | Start a span for each run, as above |
| Unrelated work shares a trace | Is one `NatsHeaders` object used for several publishes? |

---

[Back to documentation index](./README.md)
