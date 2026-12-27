# Background Jobs (cron based)

A background job runs on a schedule inside your service: cleanup, periodic sync, heartbeats. Inherit from `CronBackgroundService`, put the class in a namespace ending with `Services.Background`, and the SDK registers and runs it.

## Quick Start

```csharp
using CLOOPS.microservices;
using Microsoft.Extensions.Logging;

namespace template.services.background;

public sealed class NightlyCleanup(AppSettings settings, CleanupService cleanup, ILogger<NightlyCleanup> logger)
    : CronBackgroundService(settings.NightlyCleanupCron, logger)
{
    protected override async Task RunAsync(CancellationToken ct)
    {
        var deleted = await cleanup.DeleteExpiredAsync(ct);
        logger.LogInformation("[NightlyCleanup]::deleted {DeletedCount} rows", deleted);
    }
}
```

The schedule comes from your `AppSettings`, so it can change without a code change:

```csharp
public class AppSettings : BaseAppSettings
{
    public string? NightlyCleanupCron { get; init; } = Environment.GetEnvironmentVariable("NIGHTLY_CLEANUP_CRON");
}
```

Leave the variable unset to disable the job. An invalid expression fails host startup.

Expressions have five fields, or six with seconds first: `0 2 * * *` runs at 02:00, `*/30 * * * * *` runs every 30 seconds. They are evaluated in the pod's local time zone (UTC in most containers).

## What the base class guarantees

- A run never starts before its occurrence, and an occurrence never runs twice in one process. If the clock is set back by more than a minute, the job follows the new time and can repeat that period.
- Runs never overlap in one process. Occurrences that pass while a run is busy are skipped.
- An exception is logged, and the job continues with the next occurrence.
- `ct` is cancelled when the host stops. Pass it to every async call so shutdown is prompt.

It deliberately does **not** keep history or catch up: an occurrence that passes while the pod is down is missed. If that matters, make the job look for outstanding work instead of relying on every run happening.

## Multi-Replica Jobs

Every pod runs its own copy of the job. To run it on one pod at a time, take a [distributed lock](./distributed-locks.md) inside `RunAsync`:

```csharp
protected override async Task RunAsync(CancellationToken ct)
{
    await using var handle = await natsClient.AcquireDistributedLockAsync(
        "my-service.nightly-cleanup",
        TimeSpan.FromMilliseconds(500),
        ct: ct);

    if (handle is null)
    {
        return; // another pod is running it
    }

    await cleanup.DeleteExpiredAsync(ct);
}
```

The lock prevents simultaneous runs. It does not guarantee one run per occurrence: if a job finishes quickly, a pod whose clock is slightly behind can acquire the lock afterwards and run it again. Make the work idempotent.

> If your project pins `cloops.nats` below 2.1.0, the lock is lost after about 30 seconds. See [Older versions](./distributed-locks.md#older-versions).

> ⚠️ **Lock keys may not contain `:`.** Use `.` as the separator. See [Lock key rules](./distributed-locks.md#lock-key-rules).

## Registration Convention

A class is registered as a background job when:

- Its namespace ends with `Services.Background`, case-insensitive.
- It implements `IHostedService`. `CronBackgroundService` and .NET's `BackgroundService` both do.
- It is concrete, not nested, and part of the target app assembly.

You do not need to call `AddHostedService`. Jobs are registered after NATS, database migrations, TigerBeetle and cache services, so they start after migrations and startup cache hydration.

## Writing the loop yourself

Use `BackgroundService` directly when a job is not cron based, or needs its own loop. `AwaitUntilNextOccurrenceAsync` never returns before the occurrence. Unlike `CronBackgroundService` it does not remember the last one, so a small clock correction can make it repeat an occurrence. For a cron job, prefer `CronBackgroundService`:

```csharp
using CLOOPS.microservices;
using CLOOPS.microservices.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace template.services.background;

public sealed class AliveNudge(ILogger<AliveNudge> logger) : BackgroundService
{
    private const string Cron = "*/30 * * * * *";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var schedule = BaseUtil.GetCronExpression(Cron);

        while (await schedule.AwaitUntilNextOccurrenceAsync(logger, Cron, nameof(AliveNudge), stoppingToken))
        {
            try
            {
                logger.LogInformation("[AliveNudge]::service executing nudge");
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "[AliveNudge]::run failed");
            }
        }
    }
}
```

## When Not To Use A Background Job

- Inbound NATS messages: use a controller with `[NatsConsumer]`.
- Cache refresh: use `BaseCacheService<TValue>` with `RefreshCron`, which handles scheduling and locking. See [Caching](./caching.md).

---

[Back to documentation index](./README.md)
