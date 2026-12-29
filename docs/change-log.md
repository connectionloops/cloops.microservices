# Change Log

- [Version 2.1](#version-21)
- [Version 2.0](#version-20)
- [Version 1.1](#version-11)

## Version 2.1

No code change is needed. The change of behaviour comes from `cloops.nats` 2.3.0, which is now the minimum version.

### Added

- [`NATS_PUBLISH_MAX_RETRIES`](/docs/config.md#nats) sets how often a failed publish to a stream is sent again. The default is `1`, and `0` turns it off.
- The log has a warning when a publish is sent again, and when NATS does not answer while a lock is acquired. See [Observing calls](/docs/calling-services.md#observing-calls).
- Docs: [do not write your own retry loop](/docs/calling-services.md#do-not-write-your-own-retry-loop) around a stream publish, and [what the SDK sends again](/docs/calling-services.md#what-the-sdk-sends-again).

### Changed, by `cloops.nats` 2.3.0

- A failed `JsContext.PublishAsync` is sent once more: always when there were no responders, and after a missing confirmation or a passing server error only with a `MsgId`. A call that gets no confirmation can therefore take about 10 seconds instead of 5.
- A consumer method that returns `null` for a durable message no longer ends that message silently. It counts as a failed attempt, so without `MaxAttempts` or `MaxDeliver` the message comes back without end. Return `new NatsAck(true)` for messages to drop.
- Acquiring a lock while NATS does not answer is retried until the `timeout`, and then throws. Before, it threw at once. `null` still means only that someone else holds the lock.
- When JetStream does not answer at startup, consumers wait for it for up to 2 minutes instead of stopping the process at once. An invalid option on one consumer stops the process before any consumer starts.
- `Can't process message` no longer contains the payload.

### Upgrade notes

1. **Your own `cloops.nats` reference:** remove it or raise it to 2.3.0. The restore fails with `NU1605` when it is lower.
2. **Your own client** registered after `new App()` still wins. The setting does not reach it unless you [pass it on](/docs/calling-services.md#connection-options).
3. **Your own retry loops** around stream publishes: remove them.

## Version 2.0

December 26, 2026. Supports .NET 10 and .NET 11.

**This is a major version: recompile and test your service, and read [Breaking](#breaking) and [Upgrade notes](#upgrade-notes) first.** A project that references `Version="*"` gets it on the next restore. Use `Version="1.*"` to stay on 1.1 until you are ready.

### Breaking

**Code**

- **Recompile.** A service or shared library built against 1.x fails at runtime with 2.0, because method signatures changed.
- `IDB` and `IDBTransaction` methods take `DbParameter[]` instead of `SqlParameter[]`. Calls that pass `DB.pars(...)` compile as before. These need changes:
  - your own implementations and test fakes. `IDBTransaction` also has a new `ExecuteScalarAsync<T>`;
  - Moq setups. Use `It.IsAny<DbParameter[]?>()`. A `Callback` or `Returns` typed `SqlParameter[]` compiles, but throws when the test runs.
- The container now creates and owns the NATS client. Resolve `ICloopsNatsClient` from DI. Reading `ImplementationInstance` from its service descriptor returns `null`.
- `BaseCacheServiceExtensions` is gone. Source code is unaffected, because `GetRequiredAsync` is also a method on the cache; an assembly already compiled against the extension must be recompiled.
- Namespaces match on whole segments. `template.webservices` no longer counts as `*.services`, so its classes are not registered. The app logs a warning that names the namespace.
- `System.Linq.Async` no longer comes with the SDK. .NET 10 and later have `ToListAsync`, `ToArrayAsync` and the other common operators built in. Add the package yourself only if you use something they lack.
- The `TigerBeetle.Client` constructor takes one comma-separated address string. This matters only if you create the client yourself.

**Outgoing HTTP calls**

- They time out after 30 seconds. Before, it was 100. This applies to every `IHttpClientFactory` client, including those in `BaseHttpService`, that doesn't set its own `Timeout`. Change the default with `HTTP_TIMEOUT_SECONDS`. See [Timeouts](/docs/api.calls.md#timeouts).
- `Grpc.Net.ClientFactory` must be 2.64 or newer. Older versions throw when a gRPC client is resolved.

**Database behaviour**

- snake_case columns now fill PascalCase properties: `first_name` fills `FirstName`. Before, such a property silently kept its default value.
- A `NULL` in a `JsonObject` row is now JSON `null`. Before, it was an empty object.
- An invalid `CNSTR` stops the app at startup. Before, the first query failed.
- Errors that SQL Server raises after the first result set are now thrown. Before, a batch could fail unnoticed.
- [Leaving a read early](/docs/db.md#reading-rows), or taking only the first row, cancels a single `SELECT` that does not write. Anything else, and every query inside a transaction, runs to completion. If it then fails or times out, that error is raised and replaces an exception thrown inside your loop.

**Startup and telemetry**

- An invalid on/off variable, `REST_PORT` or `TB_CLUSTER_ID` stops startup with an error that names it. Before, a wrong `REST_PORT` or `TB_CLUSTER_ID` silently became the default. An empty value means the default.
- Two REST endpoints that match the same requests, such as `/a/{x}` and `/a/{y}`, stop startup.
- Migrations no longer replace DbUp `$variables$`. Text such as `$name$` in a script is sent as written.
- Consumers are registered in `RunAsync`, start last and stop first. Hosted services you add to `app.builder` are therefore running before the first message arrives.
- Without `OTELENDPOINT` there is no OpenTelemetry pipeline at all, so nothing is collected for exporters you add yourself.

### Added

- [PostgreSQL](/docs/db.md#connecting) behind the same `IDB`. `CNSTR` decides which database is used.
- [MinIO object storage](/docs/min-io.md): `IObjectStore`, streaming and presigned URLs.
- [Manticore Search](/docs/manticore.md): `IManticore`, a small typed client.
- [Feature flags](/docs/feature-flags.md): `IFeatureFlags`, backed by GrowthBook.
- [Background work queues](/docs/background-work-queues.md): `IBackgroundQueue`, for work inside the pod.
- [Distributed locks](/docs/distributed-locks.md) are held until you dispose them, and `LockLost` tells you when one is lost. Before, a lock was lost after about 30 seconds.
- [`CronBackgroundService`](/docs/background-jobs.md): a base class for cron jobs.
- [Decentralized JWT auth for UIs](/docs/ui-jwt-auth.md): the SDK registers `INatsTokenMintingService` when its two variables are set.
- [Tracing](/docs/tracing.md) of REST, NATS, HTTP and SQL calls, with trace IDs in the logs.
- [REST metrics](/docs/metrics.md#rest-metrics), and metrics for queues and [caches](/docs/caching.md).
- [Retries, backoff and heartbeats for NATS consumers](/docs/consumer.md#retries-and-long-handlers): `MaxAttempts`, `RetryBackoff` and `HeartbeatFor`.
- [Dead letters and replay](/docs/dead-letters.md) for NATS consumers: `DeadLetter` keeps a message that failed for good, with its error. `NatsDeadLetterQueue` lists, replays and deletes them.
- [Outbox](/docs/outbox.md) and [inbox](/docs/inbox.md) for SQL Server and Postgres, off by default. With `ENABLE_OUTBOX`, an event saved in your transaction is published even after a crash. With `ENABLE_INBOX`, a message delivered twice is handled once. Start with [Reliable Messaging](/docs/reliable-messaging.md).
- [Your own readiness checks](/docs/rest.md#your-own-check) with `IReadinessCheck`.
- `net11.0` as a second target. Services can stay on `net10.0`.
- The [roadmap](/docs/roadmap.md): what we left out on purpose, and what to do meanwhile.

### Changed

- [`/readyz`](/docs/rest.md#readiness) now checks SQL too, and Redis as `degraded`. Checks run in the background, and it takes 3 failures in a row to make a pod not ready.
- [Shutdown](/docs/rest.md#shutdown) is ordered: consumers drain first, then background services stop, then NATS closes. The window is at least 30 seconds.
- [Migrations](/docs/migrations.md#startup-behavior) use a lock in the database and no longer need NATS. Other pods wait for the migration to finish, instead of skipping it and starting on an old schema.
- Values read from the database convert to the property's type when nothing is lost. `DateTime` and `DateTimeOffset` convert as UTC. A number with a fraction still throws when the property is an integer.
- `ExecuteSQLScriptWithGo` runs all batches on one connection and no longer waits half a second between them. `ExecuteScalarAsync` reads the result to its end, so it raises late errors too.
- On/off variables also accept `1` and `0`.
- REST handlers may set their own status or body, and may be `static` methods.
- A class with several interfaces is registered behind `I{ClassName}` if it has one. Its first interface still resolves too.
- NATS connections are retried at startup. REST serves meanwhile and `/readyz` reports `503`. A cache with `RefreshOnStartup = true` still [waits up to a minute](/docs/caching.md) for NATS first.
- [Cache refreshes](/docs/caching.md) write 16 entries at a time, and a slow or missing Redis fails fast instead of holding up requests. When Redis drops writes, a scheduled refresh is retried up to 7 times, then waits for its next run.
- Dependencies are on their latest stable versions. `cloops.nats` is now a fixed version, `2.2.0`; before, it floated.
  - SDK 1.1 brought NATS.Net 2; this one brings NATS.Net 3.3. This matters only if your code uses NATS.Net types directly: recompile and check the calls.
  - `Microsoft.Data.SqlClient` 8 turns `MultiSubnetFailover` on by default for TCP, and counts the wait for a pooled connection against `Connect Timeout`.
  - The TigerBeetle client is 0.18.2.

### Fixed

- [Cron jobs](/docs/background-jobs.md) start exactly on time, and a pod never runs one occurrence twice or overlaps itself.
- [Snowflake IDs](/docs/snowflake-id.md): a burst of more than 4,096 IDs in a millisecond waits instead of throwing.
- Values cached in memory while Redis was unreachable at startup are kept.
- `ENABLE_REST_ENDPOINTS=False` opens no port at all.
- HTTP services are registered once.
- A stop requested during startup, for example while migrations run, exits with code 0.
- A failed rollback no longer hides the error that caused it.
- `DB.pars` parameters can be reused in a second command.
- The startup banner no longer prints credentials that are part of `NATS_URL`.
- Three mistakes that went unnoticed are now logged. What the app does is unchanged:
  - a [consumer with a wrong signature](/docs/consumer.md#writing-a-handler), next to valid ones, as an error;
  - a class in `Services.Http` that [does not inherit `BaseHttpService`](/docs/api.calls.md) and is not registered, as a warning;
  - on SQL Server, a [statement on a transaction that has ended](/docs/db-transactions.md#manual-control), as a warning. It runs outside the transaction.

### Upgrade notes

1. **TigerBeetle:** upgrade the cluster to 0.18.2 or later before you deploy the service.
2. **Migrations:** do not ship a new migration in the deploy that upgrades the SDK. Old pods lock through NATS and new pods through the database, so they do not wait for each other. Upgrade first, migrate in the next deploy.
3. **Services that do not use NATS:** set `NATS_URL=""`. Otherwise the SDK looks for NATS on localhost and the pod never becomes ready.
4. **Kubernetes:** set `terminationGracePeriodSeconds: 50`, plus a short `preStop` sleep if the pod receives HTTP traffic. See the [example](/docs/rest.md#shutdown).
5. **SQL models:** look for PascalCase properties that a snake_case column now fills.
6. **`cloops.nats`:** remove your own reference to a version below 2.1.0, or raise it. With an older version [locks are lost after about 30 seconds](/docs/distributed-locks.md#older-versions) and handlers are cancelled at once on shutdown.
7. **HTTP calls longer than 30 seconds** (AI providers, reports, large uploads) now fail with a `TaskCanceledException` that has a `TimeoutException` inside. `catch (HttpRequestException)` does not catch it. Set `client.Timeout` for those clients, or `HTTP_TIMEOUT_SECONDS=100` to keep the old behaviour for the whole service.
8. **Namespaces:** look for the `are not registered` warning in the startup log.

## Version 1.1

Tracking what has changed since v1.1.15

| Date         | Feature                                                              | Introduced in |
| ------------ | -------------------------------------------------------------------- | ------------- |
| May 7, 2026  | dotnet 10                                                            | 1.1.15        |
| May 7, 2026  | [tigerbeetle](/docs/tigerbeetle.md)                                  | 1.1.16        |
| May 8, 2026  | [caching](/docs/caching.md)                                          | 1.1.17        |
| May 9, 2026  | [REST endpoints](/docs/rest.md)                                      | 1.1.17        |
| May 11, 2026 | [database migrations](/docs/migrations.md)                           | 1.1.17        |
| July 2, 2026 | [Agent Skill](/skills/cloops-microservices/README.md)                | 1.1.18        |
| July 8, 2026 | [NATS Consumer Interceptor](/docs/consumer.md#consumer-interceptors) | 1.1.19        |
| July 11, 2026 | [Snowflake ID generation (IdGen)](/docs/snowflake-id.md)             | 1.1.20        |
| July 19, 2026 | [NATS Consumer Exception Handler](/docs/consumer.md#consumer-exception-handlers) | 1.1.21 (requires `cloops.nats` with exception-handler support) |
| July 26, 2026 | [`RunInTransaction<T>` automatic SQL transaction management](/docs/db.md#transactions) | 1.1.22 |
| July 27, 2026 | Fix: migration distributed-lock key uses a valid NATS KV separator; migrations skip gracefully when the lock cannot be acquired | 1.1.25 |
| September 6, 2026 | Fix: cache refresh distributed-lock key uses a valid NATS KV separator (`cache-refresh.{CacheName}`), an invalid lock key or a failing lock service no longer crashes host startup, and new [`NatsKvKey`](/docs/distributed-locks.md#lock-key-rules) validator rejects invalid KV / lock keys with an actionable message | 1.1.28 |
| September 6, 2026 | Fix: [`DB.pars`](/docs/db.md#sql-server-details) binds a `DateTime` as `SqlDbType.DateTime2` instead of the `SqlDbType.DateTime` SqlClient infers, which was silently re-rounding roughly two of every three millisecond values into `datetime2` columns and moving `WHERE` boundaries by a row. **Behaviour change on legacy `datetime` columns only** — see the doc note before upgrading if you compare one against a `DateTime` parameter | 1.1.29 |

> **Note on the skipped 1.1.26 and 1.1.27:** CI derives the version from `github.run_number`, and run
> numbers never rewind, so a run that builds but fails to publish burns its version permanently. Run 26
> (cache-refresh fix) failed to push — the NuGet API key it used had been revoked — and run 27 (the switch
> to Trusted Publishing) failed at the OIDC token exchange because the nuget.org trust policy was not yet
> enabled. **Neither 1.1.26 nor 1.1.27 was ever released and both version numbers are skipped.** Run 28
> published successfully under Trusted Publishing, so the cache-refresh fix shipped in **1.1.28** — not
> 1.1.26 as earlier notes claimed.

---

[Back to documentation index](./README.md)
