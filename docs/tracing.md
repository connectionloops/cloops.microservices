# Tracing

The SDK traces each request across services with OpenTelemetry. Set `OTELENDPOINT` (see [Metrics](./metrics.md#configuration)) to export the spans.

## What is traced

| Work | Notes |
| --- | --- |
| Inbound REST | Named by route, e.g. `GET /orders/{id}`. `/healthz` and `/readyz` are excluded |
| NATS publish, request and receive | From NATS.Net's own `NATS.Net` source, including JetStream and KV calls |
| Outbound HTTP | `HttpClient` |
| SQL Server | `Microsoft.Data.SqlClient` |
| PostgreSQL | `Npgsql` |
| Your own spans | From the source named after your assembly |

Trace context travels in the standard `traceparent` header, over both HTTP and NATS. Redis is not traced.

## Your own spans

Create an `ActivitySource` named `appSettings.AssemblyName`. Background work needs this to get a trace ID in its logs:

```csharp
using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace YourApp.Services.Background;

public class CleanupService(BaseAppSettings settings, ILogger<CleanupService> logger) : BackgroundService
{
    private readonly ActivitySource source = new(settings.AssemblyName);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            using var activity = source.StartActivity("cleanup"); // one trace per run
            logger.LogInformation("Cleaning up");
        }
    }
}
```

## NATS consumers on cloops.nats 2.0.0

The SDK brings `cloops.nats` 2.2.0. Since 2.1.0 it makes the message's trace current before it calls your handler. Only if your project pins 2.0.0, do it yourself in the first line:

```csharp
[NatsConsumer("orders.process")]
public Task<NatsAck> ProcessOrder(NatsMsg<string> msg, CancellationToken ct)
{
    using var activity = msg.StartActivity(nameof(ProcessOrder));
    logger.LogInformation("Processing order");
    return Task.FromResult(new NatsAck(_isAck: true));
}
```

## Sampling

Every trace is kept by default. Use the standard OpenTelemetry variables to keep fewer, e.g. 10%:

```bash
OTEL_TRACES_SAMPLER=parentbased_traceidratio
OTEL_TRACES_SAMPLER_ARG=0.1
```

Prefer a `parentbased_*` sampler, so a service follows the decision of its caller and traces stay whole. Logs keep their trace IDs whether or not a trace is sampled: a dropped trace still sends its ID to the next service, but is not exported.

## Hot NATS publishers

Tracing allocates about 1.6 KB per publish. A service that publishes very large volumes can switch NATS tracing off at startup:

```csharp
using NATS.Client.Core;

NatsInstrumentationOptions.Default.Filter = _ => false;
```

This covers every NATS call in the process. Its messages then carry no trace ID, so logs no longer correlate across NATS.

## Do not share `NatsHeaders`

NATS.Net writes `traceparent` into the headers you pass. Create a new `NatsHeaders` for each publish: sharing one between concurrent publishes is not thread-safe and mixes up their traces.

## At shutdown

At shutdown the last spans and metrics are sent after everything else has stopped. If the collector does not answer, exit is delayed by at most 5 seconds, so leave room for it in [`terminationGracePeriodSeconds`](./rest.md#shutdown).

## Without a collector

When `OTELENDPOINT` is not set, no OpenTelemetry pipeline is created. Only the trace IDs are kept, for [logs](./logging.md#following-one-request-across-services).

---

[Back to documentation index](./README.md)
