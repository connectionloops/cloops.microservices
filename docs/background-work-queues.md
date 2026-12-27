# Background work queues

Run an async function in the background of the same pod. Inject `IBackgroundQueue` and give the queue a name:

```csharp
using CLOOPS.microservices;

namespace myapp.services;

public class SignupService(IBackgroundQueue queue, IMailer mailer)
{
    public async Task SignUpAsync(User user, CancellationToken ct)
    {
        // ... save the user ...
        await queue.EnqueueAsync("emails", jobCt => mailer.SendWelcomeAsync(user, jobCt), ct);
    }
}
```

There is nothing to register. The queue is created the first time its name is used. `EnqueueAsync` returns once the job is accepted, not when it has run.

> **Jobs live in memory only.** A crash, an OOM kill or a shutdown that runs out of time loses them. There is no persistence, retry, dead-letter queue or job status, on purpose. Work that must survive is a separate, deliberate choice: a [JetStream consumer](./consumer.md#_consumerid-optional) today, Temporal later. See [which one do I use](./background-processing.md).

## Limits

By default a queue runs **one job at a time, in order**, and holds up to **1000** waiting jobs. Change that in `Program.cs`:

```csharp
var app = new App();
app.ConfigureQueue("emails", concurrency: 4);
app.ConfigureQueue("thumbnails", concurrency: 2, capacity: 50);
await app.RunAsync();
```

With a concurrency above 1, jobs start in order but can finish in any order. Limits are per pod. Queues do not affect each other: a full or slow `emails` queue does not hold up `thumbnails`.

## When the queue is full

- `EnqueueAsync` waits for space, which slows the caller down to the speed of the workers. Its `ct` cancels that wait.
- `TryEnqueue` never waits. It returns `false` if the queue is full or the app is shutting down.

```csharp
if (!queue.TryEnqueue("thumbnails", ct => thumbnails.RenderAsync(imageId, ct)))
{
    logger.LogWarning("Thumbnail queue is full, skipped {ImageId}", imageId);
}
```

Inside a job, use `TryEnqueue` to add to the **same** queue. `EnqueueAsync` can wait forever there: the job would be waiting for space that only its own worker can free.

## Rules for jobs

- **Use the token the job receives**, not the request's token. The request's token may be cancelled as soon as the response is sent.
- **Capture plain values**, not `HttpContext` or other per-request objects, which are gone by the time the job runs. SDK services are singletons, so using them in a job is fine. If you registered a scoped service yourself, create a scope in the job with `IServiceScopeFactory`.
- **Use fixed queue names.** `$"user-{id}"` would leak workers and metric series, so the SDK throws after 100 distinct names.

## Errors

An exception is logged with the queue name and counted, and the worker moves on to the next job. The SDK does not retry: only your code knows whether running a job twice is safe and how long to wait, and a retry held in memory is lost with the pod anyway. Handle retries inside the job, or use JetStream.

## Shutdown

1. Other services stop first (REST, NATS consumers, cron jobs), so what they enqueue on the way out is still accepted.
2. The queue then stops accepting jobs: `EnqueueAsync` throws `InvalidOperationException` and `TryEnqueue` returns `false`. This includes jobs that try to enqueue more work.
3. Running and waiting jobs are finished.
4. If the shutdown window ends first, running jobs have their token cancelled, waiting jobs are dropped, and a warning logs both counts per queue.

The window is .NET's `HostOptions.ShutdownTimeout`, 30 seconds by default, shared by everything that is stopping. Kubernetes also kills a pod after 30 seconds by default, so set `terminationGracePeriodSeconds` higher than the window, or you may never see the warning. To change the window:

```csharp
app.builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(45));
```

## Traces and metrics

Each job gets a span named `queue <name>` in the trace of the code that enqueued it. Nothing else flows from the caller: `AsyncLocal` values such as `IHttpContextAccessor.HttpContext` are empty in a job.

Metrics are on the `AppMetrics` meter, with a single `queue` label:

| Metric                      | Type           | Meaning                                         |
| --------------------------- | -------------- | ----------------------------------------------- |
| `background_queue_depth`    | Gauge          | Jobs waiting, not counting the ones running     |
| `background_queue_job`      | Histogram (ms) | Time taken by each job, including failed ones   |
| `background_queue_failures` | Counter        | Jobs that threw                                 |

As with the NATS metrics, Prometheus-style backends may add a unit or `_total` suffix.
