# Metrics

Every service exports metrics for its NATS handlers, REST calls, HTTP and database calls, caches, queues and the .NET runtime. You only write code for your own business numbers.

## Turn it on

### Configuration

Set `OTELENDPOINT` to the OTLP **gRPC** address of a collector such as [Alloy](https://grafana.com/docs/alloy/latest/), for example `http://alloy:4317`. If the collector needs headers, set `OTELHEADERS` to `key1=value1,key2=value2`. See [settings](./config.md#app).

The collector passes the metrics on to VictoriaMetrics, Prometheus or another store. There is no `/metrics` endpoint to scrape. The same endpoint receives [traces](./tracing.md).

Without `OTELENDPOINT` nothing is collected or exported.

Metrics are sent every 60 seconds, and once more at [shutdown](./lifecycle.md). The standard variable `OTEL_METRIC_EXPORT_INTERVAL` changes the interval, in milliseconds.

## What to alert on

| Metric | Alert when |
| --- | --- |
| `nats_consumer_dead_letters` | It increases: a message needs attention |
| `nats_consumer_terminations` | It increases, for consumers without a dead-letter subject: a message was given up |
| `nats_consumer_pending` | It keeps growing: handlers are too slow or stuck |
| `nats_sub_msg_process` | The share with `status="fail"` is high |
| `http.server.request.duration` | The share of 5xx responses is high, or p95 is too slow |
| `outbox_oldest_age` | It keeps growing: events are not being published |
| `background_queue_depth` | It stays near the capacity of the queue |
| `cache_refresh_failures_total` | It keeps increasing |

## Every metric

These are the names the service sends. Your store [may show them differently](#names-in-prometheus).

### NATS Metrics

From `cloops.nats`, on the meter `NatsMetrics`. `consumer` is the durable consumer ID, or `{subject}-{queue group}` for a core subscription. `fn` is the name of the handler method.

| Metric | Type | Meaning |
| --- | --- | --- |
| `nats_sub_msg_process` | Histogram, ms | Time a handler took, in whole milliseconds. Labels: `fn`, `status` (`success` or `fail`), `retryable` (`true` if the message will come again) |
| `nats_consumer_pending` | Gauge | Messages waiting in the stream, as of the last message received. JetStream only |
| `nats_consumer_in_flight` | Gauge | Handlers running now |
| `nats_consumer_retries` | Counter | JetStream messages that will be delivered again after a failure. Also has `fn` |
| `nats_consumer_terminations` | Counter | JetStream messages given up on. Also has `fn`. Alert on this one, unless the consumer sets `DeadLetter` |
| `nats_consumer_dead_letters` | Counter | JetStream messages stored on a [dead-letter](./dead-letters.md#alert-on-it) subject. Also has `fn`. Alert on this one |

The last five have the label `consumer`. A histogram also counts, so `nats_sub_msg_process` gives you the number of messages per handler.

### REST Metrics

From ASP.NET Core:

| Metric | Type | Labels |
| --- | --- | --- |
| `http.server.request.duration` | Histogram, seconds | `http.request.method`, `http.route`, `http.response.status_code`, `url.scheme`, `network.protocol.version`, `error.type` |
| `http.server.active_requests` | UpDownCounter | `http.request.method`, `url.scheme` |

`http.route` is the route template (`/orders/{id}`), never the actual path, so label values stay bounded. `/healthz` and `/readyz` are left out of the duration histogram.

### Outbox Metrics

On the `AppMetrics` meter, when the [outbox](./outbox.md) is on:

| Metric | Type | Meaning |
| --- | --- | --- |
| `outbox_oldest_age` | Gauge, seconds | Age of the oldest event. [Alert on this one](./outbox.md#watch-it) |
| `outbox_backlog` | Gauge | Events waiting |
| `outbox_published_total` | Counter | Events stored by a stream |
| `outbox_failures_total` | Counter | Failed attempts to publish an event |

Every pod reports the same gauges for the shared table, so use `max`, not `sum`.

### Queue Metrics

On the `AppMetrics` meter, with the label `queue`. See [background work queues](./background-work-queues.md).

| Metric | Type | Meaning |
| --- | --- | --- |
| `background_queue_depth` | Gauge | Jobs waiting, not counting the ones running |
| `background_queue_job` | Histogram, ms | Time a job took, including failed ones |
| `background_queue_failures` | Counter | Jobs that threw |

### Cache Metrics

On the `AppMetrics` meter, with the label `cache`. See [caching](./caching.md).

| Metric | Type | Meaning |
| --- | --- | --- |
| `cache_requests_total` | Counter | Calls to `GetAsync` |
| `cache_misses_total` | Counter | Reads that ran `HydrateSingleAsync`. L1 and L2 hits are not told apart |
| `cache_refresh` | Histogram, ms | Time a bulk refresh took, loading included |
| `cache_refresh_entries` | Gauge | Entries the last bulk refresh returned |
| `cache_refresh_failures_total` | Counter | Refreshes that failed, could not reach the lock service, or did not store every entry |

### HTTP client metrics

From .NET, for every `HttpClient`. The exporter's own calls to the collector are included, so filter on `server.address`.

| Metric | Type | Labels |
| --- | --- | --- |
| `http.client.request.duration` | Histogram, seconds | `http.request.method`, `http.response.status_code`, `server.address`, `server.port`, `url.scheme`, `network.protocol.version`, `error.type` |
| `http.client.active_requests` | UpDownCounter | `http.request.method`, `server.address`, `server.port`, `url.scheme` |
| `http.client.open_connections` | UpDownCounter | `http.connection.state` (`active` or `idle`), `server.address`, `network.peer.address` and others |
| `http.client.connection.duration` | Histogram, seconds | `server.address`, `network.peer.address` and others |
| `http.client.request.time_in_queue` | Histogram, seconds | Time spent waiting for a free connection. `server.address`, `http.request.method` and others |
| `dns.lookup.duration` | Histogram, seconds | `dns.question.name`, `error.type` |

### Database metrics

SQL Server reports one metric:

| Metric | Type | Labels |
| --- | --- | --- |
| `db.client.operation.duration` | Histogram, seconds | `db.system.name` = `microsoft.sql_server`, `db.namespace` (database), `db.query.summary` (such as `select orders`), `server.address`, `server.port`; on errors `error.type` and `db.response.status_code` |

PostgreSQL metrics come from Npgsql, when `CNSTR` is set. All have `db.client.connection.pool.name`, which is the connection string without the password:

| Metric | Type | Meaning |
| --- | --- | --- |
| `db.client.operation.duration` | Histogram, seconds | Time a command took. `db.system.name` = `postgresql` |
| `db.client.operation.failed` | Counter | Commands that failed |
| `db.client.operation.npgsql.executing` | UpDownCounter | Commands running now |
| `db.client.connection.count` | UpDownCounter | Connections by `db.client.connection.state` (`idle` or `used`) |
| `db.client.connection.max` | UpDownCounter | Largest number of connections the pool allows |
| `db.client.connection.npgsql.create_time` | Histogram, seconds | Time to open a connection |
| `db.client.operation.npgsql.bytes_read`, `.bytes_written` | Counter | Network traffic |
| `db.client.operation.npgsql.prepared_ratio` | Gauge | Share of commands that were prepared |

If `db.client.connection.count` in state `used` stays at `db.client.connection.max`, calls wait for a connection.

### Runtime metrics

From .NET. The most useful ones:

| Metric | Type | Meaning |
| --- | --- | --- |
| `dotnet.process.cpu.time` | Counter, seconds | CPU used, by `cpu.mode` |
| `dotnet.process.memory.working_set` | UpDownCounter, bytes | Memory of the process |
| `dotnet.gc.last_collection.heap.size` | UpDownCounter, bytes | Managed heap, by `gc.heap.generation` |
| `dotnet.gc.pause.time` | Counter, seconds | Time the process was paused by garbage collection |
| `dotnet.gc.heap.total_allocated` | Counter, bytes | Memory allocated |
| `dotnet.thread_pool.queue.length` | UpDownCounter | Work waiting for a thread. If it stays above 0, something blocks threads |
| `dotnet.thread_pool.thread.count` | UpDownCounter | Threads in the pool |
| `dotnet.exceptions` | Counter | Exceptions thrown, also handled ones, by `error.type` |
| `dotnet.monitor.lock_contentions` | Counter | Times a thread had to wait for a `lock` |

The rest covers garbage collections (`dotnet.gc.collections`, `dotnet.gc.last_collection.*`), the JIT compiler (`dotnet.jit.*`), assemblies, timers, CPU count and completed thread-pool work. See [.NET runtime metrics](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/built-in-metrics-runtime).

## Names in Prometheus

Most collectors rename metrics for Prometheus: dots become `_`, the unit is added, and counters end in `_total`. These names were checked with the OpenTelemetry Collector's Prometheus exporter:

| Sent | In Prometheus |
| --- | --- |
| `nats_sub_msg_process` | `nats_sub_msg_process_milliseconds_count`, `_sum` and `_bucket` |
| `nats_consumer_retries` | `nats_consumer_retries_total` |
| `nats_consumer_pending` | `nats_consumer_pending` |
| `http.server.request.duration` | `http_server_request_duration_seconds_count`, `_sum` and `_bucket` |
| `cache_refresh` | `cache_refresh_milliseconds_count`, `_sum` and `_bucket` |
| `cache_requests_total` | `cache_requests_total` |
| `outbox_oldest_age` | `outbox_oldest_age_seconds` |

A store that does not add units keeps the name as sent. If a query finds nothing, search your store for the first words of the name.

Histogram buckets of the metrics in milliseconds end at 10 seconds. Anything slower is only known to be "more than 10 seconds".

### Labels that identify the service

The SDK describes the service with these resource attributes:

| Attribute | Value |
| --- | --- |
| `service.name`, `app`, `job` | Your assembly name |
| `service.version` | Your assembly version |
| `service.instance.id` | Machine name, which is the pod name in Kubernetes |
| `cluster` | The `CLUSTER` setting |

Prometheus shows them as the labels `job` and `instance` on every metric. The others are on the metric `target_info`, unless your collector copies them to all.

## Useful queries

These use the Prometheus names above.

```promql
# Messages per second, by handler
sum by (fn) (rate(nats_sub_msg_process_milliseconds_count{job="orders"}[5m]))

# Share of failed messages, by handler
sum by (fn) (rate(nats_sub_msg_process_milliseconds_count{job="orders", status="fail"}[5m]))
  / sum by (fn) (rate(nats_sub_msg_process_milliseconds_count{job="orders"}[5m]))

# p95 of a REST route, in seconds
histogram_quantile(0.95, sum by (le, http_route) (rate(http_server_request_duration_seconds_bucket{job="orders"}[5m])))

# Backlog per consumer. All pods report the same stream, so use max
max by (consumer) (nats_consumer_pending{job="orders"})

# Hit ratio of each cache
1 - sum by (cache) (rate(cache_misses_total{job="orders"}[5m]))
  / sum by (cache) (rate(cache_requests_total{job="orders"}[5m]))
```

## Your own metrics

First check that no metric above already has the answer. The number of processed messages, for example, is in `nats_sub_msg_process`.

Create instruments on a meter named `AppMetrics`, which the SDK exports. A class in a [`.Services` namespace](./services.md) is registered for you:

```csharp
using System.Diagnostics.Metrics;

namespace YourApp.Services;

public sealed class OrderMetrics
{
    private readonly Counter<long> placed;
    private readonly Histogram<double> value;

    public OrderMetrics(IMeterFactory meters)
    {
        var meter = meters.Create("AppMetrics");
        placed = meter.CreateCounter<long>("orders_placed", description: "Orders placed");
        value = meter.CreateHistogram<double>("order_value", "EUR", "Value of an order");
    }

    public void OrderPlaced(string channel, double amount)
    {
        placed.Add(1, new KeyValuePair<string, object?>("channel", channel));
        value.Record(amount, new KeyValuePair<string, object?>("channel", channel));
    }
}
```

Inject `OrderMetrics` where the event happens and call `OrderPlaced("web", 49.95)`.

| Use | For |
| --- | --- |
| `CreateCounter` | Things you count. Only goes up |
| `CreateHistogram` | Durations and sizes, when you want percentiles |
| `CreateObservableGauge` | A current value, read by a callback at each export |
| `CreateUpDownCounter` | A current value that you add to and subtract from |

- **Label values must come from a small, fixed set**, such as a status or a channel. A customer or order ID creates a new series each time.
- **Leave out the unit for plain counts** and don't put `_total` in the name; Prometheus adds it.

The default buckets, 0 to 10000, suit milliseconds. For other ranges, set your own:

```csharp
var meter = meters.Create("AppMetrics");
var size = meter.CreateHistogram<long>("order_lines", advice: new InstrumentAdvice<long> { HistogramBucketBoundaries = [1, 2, 5, 10, 50, 100] });
```

### Another meter

To export a library's meter, or your own under another name, add it in `Program.cs`:

```csharp
using CLOOPS.microservices;
using OpenTelemetry.Metrics;

var app = new App();
app.builder.Services.ConfigureOpenTelemetryMeterProvider(metrics => metrics.AddMeter("YourApp.Billing"));
await app.RunAsync();
```

### `INatsMetricsService`

This is the service that records the NATS metrics. It is registered when `NATS_URL` is set, and `[NatsConsumer]` handlers use it for you. Two cases need it:

- **You read messages without `[NatsConsumer]`**, for example with your own subscription. Inject it and call `RecordNatsSubMsgProcessMs(duration, fn, status, retryable)`, so this work appears next to your other handlers. `RecordRetry`, `RecordTermination` and `RecordDeadLetters` add to the counters, and `TrackConsumer` supplies the values of the two gauges.
- **You want to record handler results differently**, or not at all. Register your own implementation after `new App()` with `app.builder.Services.AddSingleton<INatsMetricsService, YourMetrics>()`. It replaces the SDK's. The methods you don't implement do nothing, except `RecordNatsSubMsgProcessMs` and the `natsSubMsgProcessMs` histogram, which are required. Name your meter `NatsMetrics` or `AppMetrics`, or it is not exported.

## Troubleshooting

| Problem | Check |
| --- | --- |
| No metrics arrive | Does the log say `OTELENDPOINT is not set`? The name has no underscore, and `OTEL_EXPORTER_OTLP_ENDPOINT` does not replace it |
| It says `Configured OpenTelemetry`, but nothing arrives | Is it the gRPC port, usually 4317, and not 4318, which is HTTP? Does the address start with `http://` or `https://`? Did you wait 60 seconds? Failed exports are not logged; look at the collector's log |
| Only your own metrics are missing | Is the meter named exactly `AppMetrics`, or [added](#another-meter)? |
| One metric is missing | Most only appear after their first event: no retry, no `nats_consumer_retries`. Or it has [another name](#names-in-prometheus) |
| An alert on `increase()` misses the first event | The series starts at 1, not 0. Only `nats_consumer_dead_letters` is reported as 0 from the start |
| A total is several times too high | Pods report the same shared value, such as `nats_consumer_pending` or `outbox_backlog`. Use `max`, not `sum` |

---

[Back to documentation index](./README.md)
