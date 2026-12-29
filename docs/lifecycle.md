# App Lifecycle

What happens between `new App()` and the end of the process, in which order, and what you can change.

```csharp
using CLOOPS.microservices;

var app = new App();      // reads settings and registers everything
// change things here
await app.RunAsync();     // builds, starts, waits for a stop signal, stops
```

## `new App()`

The constructor starts nothing. It:

1. Reads all [settings](./config.md#environment-variables) from the environment. An invalid value throws an error that names the variable.
2. Prints the banner and sets up [logging](./logging.md).
3. Registers a client for each thing you configured: database, NATS, telemetry, caching, object storage, search and feature flags.
4. Finds your classes and [registers them by namespace](./di.md).

It also raises the thread pool's minimum to two threads per CPU, so that a burst of messages does not wait for threads to be created.

Environment variables you set in code count only if you set them **before** `new App()`.

## What you can change before `RunAsync()`

| Member | Use it to |
| --- | --- |
| `app.builder.Services` | Add or replace registrations. The last registration of a type wins, so yours replaces the SDK's |
| `app.builder` | Reach the whole ASP.NET Core `WebApplicationBuilder` |
| `app.appSettings` | Read the settings. See [Extending AppSettings](./config.md#extending-appsettings) |
| `app.ConfigureQueue(...)` | Set the limits of a [background queue](./background-work-queues.md#limits) |
| `app.host` | The running app. It is `null` until `RunAsync()` |

```csharp
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.DependencyInjection;
using YourApp.Hooks;
using YourApp.Workers;

var app = new App();
app.ConfigureQueue("emails", concurrency: 4);
app.builder.Services.AddNatsConsumerInterceptor<TenantInterceptor>();
app.builder.Services.AddHostedService<Warmup>(); // for a worker outside a Services.Background namespace
await app.RunAsync();
```

Use `App.RunAsync()`, not `app.builder.Build()`. An app that builds itself gets no NATS consumers, no REST endpoints and no readiness checks.

### Your own banner

Pass a function that returns the text. It gets the settings and the builder:

```csharp
using CLOOPS.microservices;

var app = new App((settings, builder) =>
    $"{settings.AssemblyName} on {settings.Cluster} ({builder.Environment.EnvironmentName})");
await app.RunAsync();
```

The default banner shows the main settings, with the credentials in `NATS_URL` hidden.

## Startup order

`RunAsync()` starts these one after another. "Waits" means the next one does not start until it is done.

| # | What | Waits? |
| --- | --- | --- |
| 1 | Background queues | |
| 2 | NATS connection | No. It keeps trying in the background |
| 3 | Feature flags | No. Flags return your defaults until loaded |
| 4 | [Database migrations](./migrations.md) | **Yes** |
| 5 | [Outbox](./outbox.md) and [inbox](./inbox.md) | **Yes**, until their tables exist |
| 6 | Readiness checks | No |
| 7 | [Caches](./caching.md) | Only those with `RefreshOnStartup = true` |
| 8 | Your classes in `Services.Background` | Until their `StartAsync` returns. `BackgroundService` and `CronBackgroundService` return at once |
| 9 | Hosted services you added to `app.builder` | The same |
| 10 | NATS consumers | No. They begin once NATS is connected |
| 11 | The REST port opens | **Yes** |

So your handlers never run on an old schema, and everything you started is there before the first message.

`/healthz` does not answer before step 11. A long migration needs a [startup probe](./rest.md#startup-probe).

## When a dependency is down at startup

| Problem | What happens |
| --- | --- |
| NATS unreachable | The app runs, REST answers and `/readyz` is `503`. It retries after 1, 2, 4 and 8 seconds, then every 10. Consumers start when it connects. A cache with `RefreshOnStartup = true` first waits up to a minute |
| Database unreachable, with migrations to run, or with the outbox or inbox on | **Startup fails** and the process exits with an error |
| Database unreachable, with none of these | The app runs, and `/readyz` is `503` |
| Another pod is migrating | Waits for it, up to 15 minutes, then startup fails |
| Redis unreachable | The app runs on memory only, and `/readyz` reports `degraded` |
| TigerBeetle unreachable | The app runs, and `/readyz` is `503` |
| GrowthBook unreachable | The app runs, and flags return your defaults |
| The stream or durable consumer of a `[NatsConsumer]` does not exist | **The process stops** with `CLOOPS NATS Subscription Failed`. Create it first, see [Additional setup](./additional-setup.md#streams-and-consumers) |
| NATS is connected, but JetStream does not answer yet | Consumers wait for it for up to 2 minutes. Then **the process stops** |
| Two `[NatsConsumer]` methods with the same subject | **The process stops** with `Duplicate consumer found for subject ...` |

## Shutdown order

A stop begins with `SIGTERM`, `Ctrl+C`, or a [crashed background service](#when-a-background-service-crashes).

| # | What | Time limit |
| --- | --- | --- |
| 1 | `/readyz` turns `503`. REST stops accepting connections and finishes running requests. NATS consumers stop taking messages and finish running handlers | Handlers: `NATS_DRAIN_TIMEOUT_SECONDS`, 20 by default. Then their token is cancelled, and 5 seconds later they are given up on |
| 2 | Hosted services you added, then your `Services.Background` classes, caches and the outbox, newest first | What is left of the window |
| 3 | [Background queues](./background-work-queues.md#shutdown) finish their jobs, including those that steps 1 and 2 added | What is left of the window |
| 4 | The last traces and metrics are sent, if `OTELENDPOINT` is set | 5 seconds |
| 5 | NATS sends its last messages and closes | 5 seconds |

**The window** covers steps 1 to 3. It is .NET's `HostOptions.ShutdownTimeout`: 30 seconds, or `NATS_DRAIN_TIMEOUT_SECONDS` + 10 if that is longer and consumers are on. So consumers always leave at least 5 seconds for the rest. A REST request that never ends does not. To make the window longer:

```csharp
app.builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(60));
```

Kubernetes must wait longer than all steps together. See the [settings for Kubernetes](./rest.md#shutdown).

If you pin `cloops.nats` below 2.1.0, there is no drain period: handlers are cancelled at once, and one that ignores that can use up the whole window.

### In your own code

- **Pass the token on.** A handler, job or loop that ignores its token is cut off when the window ends.
- **In `StopAsync` too:** `await nats.PublishAsync(subject, data, cancellationToken: ct)`. While NATS is down, a publish without a token waits forever. The host does not give up on a `StopAsync` that never returns, so the pod runs until Kubernetes kills it.

## Stop during startup

A stop requested while the app is still starting, for example during a migration, logs `ℹ️ Stopped during startup` and exits with code 0. The migration script that is running finishes first, and the next start continues with the rest. A failed migration does not exit with 0.

## When a background service crashes

An exception that leaves `ExecuteAsync` of a `BackgroundService` stops the **whole app**, in the normal shutdown order. The log has it at `Fatal`. This is on purpose: a service that quietly lost its worker is worse than a restart.

What `RunAsync()` does then depends on when it happens and on the .NET version:

| When | .NET 11 | .NET 10 |
| --- | --- | --- |
| During startup | Throws. The exit code is not 0 | The same |
| Later | Throws. The exit code is not 0 | Returns normally. **The exit code is 0** |

A Kubernetes Deployment restarts the pod in all cases. If something else watches the exit code on .NET 10, set `Environment.ExitCode = 1` in the worker before it throws.

[`CronBackgroundService`](./background-jobs.md) and [background queues](./background-work-queues.md) catch exceptions, so a failed run or job never stops the app.

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| No messages arrive, and the log says `NATS consumers are disabled` | They are off by default | `ENABLE_NATS_CONSUMERS=True` |
| The app hangs at startup | It waits for a migration lock or for a cache to fill | The last log line says which |
| `Some services are not able to be constructed` | A class in a registered namespace has a constructor argument that is not in DI. Checked at startup only in `Development` | Register the argument, or move models to another namespace |
| The pod is killed during shutdown | `terminationGracePeriodSeconds` is shorter than the steps above | [Raise it](./rest.md#shutdown) |

---

[Back to documentation index](./README.md)
