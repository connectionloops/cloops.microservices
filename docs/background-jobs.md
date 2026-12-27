# Background Jobs

A background job runs inside your service on a schedule: cleanup, sync, reports. Inherit from `CronBackgroundService` and put the class in a namespace ending with `Services.Background`. The SDK registers and runs it.

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.Logging;

namespace YourApp.Services.Background;

public sealed class NightlyCleanup(AppSettings settings, CleanupService cleanup, ILogger<NightlyCleanup> logger)
    : CronBackgroundService(settings.NightlyCleanupCron, logger)
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var deleted = await cleanup.DeleteExpiredAsync(ct);
        logger.LogInformation("Deleted {DeletedCount} rows", deleted);
    }
}
```

The schedule comes from your [`AppSettings`](./config.md#extending-appsettings), so you can change it without a code change:

```csharp
namespace YourApp.Services;

public class AppSettings : BaseAppSettings
{
    public string? NightlyCleanupCron { get; init; } = Environment.GetEnvironmentVariable("NIGHTLY_CLEANUP_CRON");
}
```

Every pod runs its own copy of the job. To run it on one pod at a time, see [Multi-replica jobs](#multi-replica-jobs).

## Schedule

| Expression | Runs |
| --- | --- |
| `0 2 * * *` | Every day at 02:00. Five fields: minute, hour, day, month, weekday |
| `*/30 * * * * *` | Every 30 seconds. Six fields: seconds come first |
| `@hourly` | On the hour. `@daily`, `@weekly` and `@monthly` work too |
| `null` or empty | Never. The job is off, and the log says so |

An invalid expression stops the app at startup with a `CronFormatException`.

**Time zone.** Times are in the pod's local time zone, which is UTC in most containers. Set `TZ`, for example `TZ=Asia/Kolkata`, to change it. The image must contain the time zone data: without it, or with a misspelled name, .NET silently uses UTC.

**Daylight saving time.** A run whose time is skipped in spring happens right after the change. In autumn, a job with a fixed time such as `30 1 * * *` runs once, and one with an interval such as `*/30 * * * *` runs through both hours.

## What it guarantees

- **On time, once.** A run never starts early, and one pod never runs the same occurrence twice. If the clock is set back by more than a minute, the job follows the new time and can repeat that period.
- **No overlap in one pod.** Occurrences that pass while a run is busy are skipped, not queued.
- **A failed run does not stop the job.** The exception is logged, and the next occurrence runs. There is no retry before that.
- **No catching up.** An occurrence that passes while the pod is down is missed. If that matters, let the job look for work that is still open, instead of relying on every run.

There is no time limit for a run. If your job can hang, add one with `CancellationTokenSource.CancelAfter`.

## Shutdown

`ct` is cancelled when the app stops, after NATS consumers have finished. Pass it to every async call. A run that ends because of it is not logged as an error. A run that ignores it is cut off at the end of the [shutdown window](./lifecycle.md#shutdown-order).

## Multi-replica jobs

To run the job on one pod at a time, take a [distributed lock](./distributed-locks.md) in it:

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.Logging;

namespace YourApp.Services.Background;

public sealed class InvoiceReminder(ICloopsNatsClient nats, InvoiceService invoices, ILogger<InvoiceReminder> logger)
    : CronBackgroundService("0 8 * * *", logger)
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        await using var handle = await nats.AcquireDistributedLockAsync("orders.invoice-reminder", ct: ct);
        if (handle is null)
        {
            return; // another pod is doing it
        }

        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct, handle.LockLost);
        await invoices.SendRemindersAsync(work.Token);
    }
}
```

The lock stops two pods from working at the same moment. It does not guarantee one run per occurrence: if a job finishes quickly, a pod whose clock is slightly behind can take the lock afterwards and run it again. So make the work safe to repeat, for example by marking each invoice as reminded.

Lock names may not contain `:`. See the [rules](./distributed-locks.md#lock-key-rules).

> If your project pins `cloops.nats` below 2.1.0, the lock is lost after about 30 seconds. See [Older versions](./distributed-locks.md#older-versions).

## Which classes are registered

A class is started as a background job when it:

- is in a namespace ending with `Services.Background`, in any letter case;
- implements `IHostedService`, as `CronBackgroundService` and .NET's `BackgroundService` do;
- is a normal class in your app's own assembly: not `abstract` and not nested.

You don't call `AddHostedService` for it. Jobs start [after migrations and blocking caches](./lifecycle.md#startup-order).

It is registered **only** as a hosted service, so you cannot inject it elsewhere. Put work you want to share in a normal service, which also makes it easy to [test](./unit-testing.md#background-jobs).

## Writing the loop yourself

Use .NET's `BackgroundService` when the work is not on a cron schedule, such as a loop with a fixed pause. The same namespace rule applies:

```csharp
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace YourApp.Services.Background;

public sealed class FileImporter(ImportService imports, ILogger<FileImporter> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await imports.ImportNewFilesAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Import failed");
            }
        }
    }
}
```

**Catch exceptions inside the loop.** One that leaves `ExecuteAsync` [stops the whole app](./lifecycle.md#when-a-background-service-crashes).

If you need cron times in your own loop, there is `AwaitUntilNextOccurrenceAsync`. Unlike `CronBackgroundService` it does not remember the last occurrence, so a small clock correction can make it repeat one:

```csharp
using CLOOPS.microservices;
using CLOOPS.microservices.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace YourApp.Services.Background;

public sealed class Heartbeat(ILogger<Heartbeat> logger) : BackgroundService
{
    private const string Cron = "*/30 * * * * *";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var schedule = BaseUtil.GetCronExpression(Cron);
        while (await schedule.AwaitUntilNextOccurrenceAsync(logger, Cron, nameof(Heartbeat), stoppingToken))
        {
            logger.LogInformation("Still here");
        }
    }
}
```

It returns `true` at the occurrence. If the expression has no future occurrence, it logs an error, waits 5 minutes and returns `false`. It throws `OperationCanceledException` at shutdown.

## Observing jobs

`CronBackgroundService` logs these, starting with the class name:

| Level | Line |
| --- | --- |
| Information | `[NightlyCleanup]::Disabled: no cron expression configured` |
| Debug | `[NightlyCleanup]::Next run at ...` |
| Error | `[NightlyCleanup]::Run failed; continuing with the next occurrence`, with the exception |
| Error | `[NightlyCleanup]::Stopped: cron expression ... has no future occurrence` |

It does not log successful runs, and it has no metrics and no span. Log the result yourself. For a trace ID in the job's logs, and one trace per run, [start a span](./tracing.md) in `RunAsync`. To be alerted when a job stops working, record a [metric](./metrics.md) at the end of each good run.

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| The job never runs | Wrong namespace. Without `✅ Registered background service: ...` in the startup log, it was not found | Use `...Services.Background` |
| | No schedule is set | Look for `Disabled` in the log |
| It runs at the wrong hour | The pod is in UTC | Set `TZ`, or write the time in UTC |
| It runs several times | Each pod runs it | [Take a lock](#multi-replica-jobs) |
| Runs are missing | The previous run was still busy | Make it faster, or run it less often |
| `*/5 * * * * *` runs every 5 seconds, not minutes | Six fields start with seconds | Remove one field |

---

[Back to documentation index](./README.md)
