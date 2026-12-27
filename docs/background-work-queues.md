# Background Work Queues

A queue runs an async function later, in the same pod, so that you can answer the caller now. Use it for small work that you can afford to lose, such as a welcome email.

```csharp
using CLOOPS.microservices;

namespace YourApp.Services;

public class SignupService(IBackgroundQueue queue, IMailer mailer)
{
    public async Task SignUpAsync(User user, CancellationToken ct)
    {
        // ... save the user ...
        await queue.EnqueueAsync("emails", jobCt => mailer.SendWelcomeAsync(user.Email, jobCt), ct);
    }
}
```

There is nothing to turn on or register. A queue is created when its name is first used. `EnqueueAsync` returns when the job is accepted, not when it has run.

> **Jobs live in memory only.** A crash, an out-of-memory kill or a shutdown that runs out of time loses them. There is no retry, no history and no job status, on purpose. For work that must survive, use a [durable consumer](./consumer.md). See [which one to use](./background-processing.md).

## Adding jobs

| Method | When the queue is full | During shutdown |
| --- | --- | --- |
| `EnqueueAsync(queue, job, ct)` | Waits for space, which slows the caller down to the speed of the workers. `ct` cancels that wait, not the job | Throws `InvalidOperationException` |
| `TryEnqueue(queue, job)` | Returns `false` at once | Returns `false` |

```csharp
if (!queue.TryEnqueue("thumbnails", ct => thumbnails.RenderAsync(imageId, ct)))
{
    logger.LogWarning("Thumbnail queue is full, skipped {ImageId}", imageId);
}
```

Inside a job, use `TryEnqueue` to add to the **same** queue. `EnqueueAsync` can wait forever there: the job would be waiting for space that only its own worker can free.

## Limits

By default a queue runs **one job at a time, in order**, and holds up to **1000** waiting jobs. Change that in `Program.cs`:

```csharp
var app = new App();
app.ConfigureQueue("emails", concurrency: 4);
app.ConfigureQueue("thumbnails", concurrency: 2, capacity: 50);
await app.RunAsync();
```

- Both values must be at least 1. After `RunAsync()` the method throws.
- With a concurrency above 1, jobs start in order but can finish in any order.
- Limits are per pod.
- Queues do not affect each other: a full or slow `emails` queue does not hold up `thumbnails`.
- A pod can have 100 queues. The next new name throws. So use fixed names: `$"user-{id}"` would leak workers and metric series.
- Names are case-sensitive.

## Writing jobs

- **Use the token the job receives**, not the caller's. The caller's may be cancelled as soon as the response is sent.
- **Capture plain values**, not `HttpContext` or other per-request objects, which are gone by the time the job runs. The classes the SDK registers are singletons, so using them in a job is fine. If you registered a scoped service yourself, create a scope in the job with `IServiceScopeFactory`.
- **Add your own time limit** if the job can hang. The queue has none, and a hung job blocks its worker.

## Errors

An exception is logged and counted, and the worker takes the next job. The app keeps running. The SDK does not retry: only your code knows whether running a job twice is safe and how long to wait. Retry inside the job, or use a durable consumer.

## Shutdown

1. REST, NATS consumers and background jobs stop first, so what they add on the way out is still accepted.
2. The queue then stops accepting jobs. This includes jobs that try to add more work, and callers that wait for space.
3. Running and waiting jobs are finished.
4. If the [shutdown window](./lifecycle.md#shutdown-order) ends first, running jobs have their token cancelled, waiting jobs are dropped, and a warning logs both counts per queue.

The window is shared by everything that is stopping, and Kubernetes must allow [more time](./rest.md#shutdown) than that. Otherwise you may never see the warning.

## Observing queues

Metrics are on the `AppMetrics` meter, with a `queue` label:

| Metric | Type | Meaning |
| --- | --- | --- |
| `background_queue_depth` | Gauge | Jobs waiting, not counting the ones running |
| `background_queue_job` | Histogram (ms) | Time taken by each job, including failed ones. Its count is the number of jobs |
| `background_queue_failures` | Counter | Jobs that threw |

Your metrics store may add a unit or `_total` to the names. See [Metrics](./metrics.md).

Each job gets a span named `queue <name>`, in the trace of the code that added it. Nothing else flows from the caller: `AsyncLocal` values such as `IHttpContextAccessor.HttpContext` are empty in a job.

| Level | Log line |
| --- | --- |
| Information | `✅ Started background queue 'emails' (concurrency 4, capacity 1000)` |
| Error | `❌ Job failed in background queue 'emails'`, with the exception |
| Warning | `⚠️ Shutdown window ended: background queue 'emails' dropped 5 waiting jobs and cancelled 1 running jobs` |

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `background_queue_depth` keeps growing, or requests get slow at `EnqueueAsync` | Jobs come faster than they finish | Raise `concurrency` |
| `the limit is 100 queues` | Names built from data | Use fixed names |
| `ConfigureQueue` has no effect | The name differs, also in letter case | Compare it with the `Started background queue` line |
| `ObjectDisposedException` in a job | It uses something from the request | Copy the values before you add the job |
| Jobs are lost on deploys | They don't fit in the window | Make it [longer](./lifecycle.md#shutdown-order), or use a durable consumer |

---

[Back to documentation index](./README.md)
