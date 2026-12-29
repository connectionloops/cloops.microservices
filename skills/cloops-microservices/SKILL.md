---
name: cloops-microservices
description: Use the cloops.microservices SDK documentation when building, configuring, testing, or explaining C# / .NET microservices that use NATS consumers, consumer interceptors, consumer exception handlers, retries (`MaxAttempts`), reliable messaging with outbox, inbox, dead letters (`DeadLetter`) and replay, persistence backends (SQL Server, PostgreSQL, TigerBeetle, Manticore, NimbusDb, NATS KV, MinIO), database migrations, REST endpoints, readiness and shutdown, caching, cron jobs, background work queues, distributed locks, feature flags, NATS JWT auth for UIs, logging, metrics, tracing, Snowflake ID generation, upgrades to 2.0, or the cloops.microservices conventions.
---

# cloops.microservices

Opinionated, production-ready SDK for building lean, highly-available cloud-native microservices in C# using [NATS](https://nats.io/) as the primary communication layer. The package targets `net10.0` and `net11.0`.

## Instructions

Use this skill when the user works with the `cloops.microservices` SDK or asks about its setup, patterns, APIs, persistence options, consumers, consumer interceptors, consumer exception handlers, controllers, services, caching, migrations, cron jobs, background work queues, feature flags, distributed locks, tracing, NATS JWT auth for UIs, readiness and shutdown, or other operational features.

Before working on an area powered by cloops.microservices SDK, use below documentation index to get important usage guide for area of your interest. Once you read the respective docs then only start working on it.

1. Open the relevant guide from the Documentation Index below.
2. Follow the SDK's documented conventions rather than generic .NET or NATS patterns.
3. NimbusDb does not exist yet. Say so, and use the store its page suggests.
4. Keep implementation advice aligned with the linked docs.
5. When upgrading a service from 1.x, read the 2.0 entry in the Change Log first.
6. When a handler writes to a database and publishes or consumes durable messages, read Reliable Messaging first.
7. Keep records, messages and options out of namespaces ending with `Services`, `Controllers` or `Rest`: the SDK registers every class there, and startup fails in `Development`.
8. Nothing on the Roadmap page exists in the SDK. Never write code against it.

> The links below are absolute URLs into the source repository
> ([connectionloops/cloops.microservices](https://github.com/connectionloops/cloops.microservices))
> so they resolve after this skill is installed onto any machine. Fetch a page's
> raw content by replacing `github.com/<owner>/<repo>/blob/` with
> `raw.githubusercontent.com/<owner>/<repo>/`.

## Documentation Index

- **0. Introduction to microservices** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/microservices.md
- **1. Getting started** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/installation.md
- **2. Automated DI Setup** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/di.md
- **3. Application Config** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/config.md
  - **3.1. App Lifecycle (startup and shutdown order)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/lifecycle.md
- **4. NATS Consumers (reference: options, results, retries, dead letters, queue groups)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/consumer.md
  - **4.1. Your First Consumer (tutorial)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/first-consumer.md
  - **4.2. Consumer Hooks (interceptors and exception handlers)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/consumer-hooks.md
  - **4.3. Reliable Messaging: which pattern to use, and a complete sample (start here)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/reliable-messaging.md
    - **4.3.1. Outbox (`IOutbox`)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/outbox.md
    - **4.3.2. Inbox (`IInbox`)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/inbox.md
    - **4.3.3. Dead Letters and Replay (`DeadLetter`, `NatsDeadLetterQueue`)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/dead-letters.md
- **5. Strong Schema Architecture** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/schema.md
- **6. Utility Functions** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/util.md
- **7. Controllers** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/controllers.md
- **8. Services** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/services.md
- **9. Data Persistence** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/data-persistence.md
  - **9.1. SQL Server and PostgreSQL (relational)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/mssql.md
    - **9.1.1. Making SQL Database Calls** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/db.md
    - **9.1.1.1. Mapping SQL Results** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/db-mapping.md
    - **9.1.1.2. SQL Transactions** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/db-transactions.md
    - **9.1.2. Database Migrations** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/migrations.md
  - **9.2. Manticore (searchable documents)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/manticore.md
  - **9.3. NimbusDb (does not exist yet)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/nimbusdb.md
  - **9.4. TigerBeetle (transactional workloads)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/tigerbeetle.md
  - **9.5. NATS KV** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/kv.md
  - **9.6. MinIO (files and blobs)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/min-io.md
- **10. Calling Other Services (NATS)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/calling-services.md
  - **10.1. Calling HTTP APIs** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/api.calls.md
- **11. Lightweight REST Endpoints, Readiness and Shutdown** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/rest.md
- **12. Testing by Hand** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/testing.md
  - **12.1. Unit Testing** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/unit-testing.md
- **13. Observability**
  - **13.1. Logging** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/logging.md
  - **13.2. Metrics** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/metrics.md
  - **13.3. Tracing** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/tracing.md
- **14. Feature Flags** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/feature-flags.md
- **15. Background Processing** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/background-processing.md
  - **15.1. Background Jobs (cron, `CronBackgroundService`)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/background-jobs.md
  - **15.2. Background Work Queues** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/background-work-queues.md
- **16. Distributed Locks** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/distributed-locks.md
- **17. Decentralized JWT Auth for UI** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/ui-jwt-auth.md
- **18. Caching** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/caching.md
  - **18.1. Advanced Caching (scheduled refresh, startup loads, tuning)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/caching-advanced.md
- **19. Additional Setup** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/additional-setup.md
- **20. Snowflake ID Generation** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/snowflake-id.md
- **21. Roadmap (not in the SDK yet)** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/roadmap.md
- **22. Change Log** — https://github.com/connectionloops/cloops.microservices/blob/main/docs/change-log.md

## Choosing a Persistence Backend

| Use case                                                         | Choose               |
| ---------------------------------------------------------------- | -------------------- |
| Globally unique, sortable, low-latency IDs without a coordinator | Snowflake (IdGen)    |
| Business data with relations; multiple tables modified together  | SQL Server or PostgreSQL |
| Money, ledger, accounting — balances, transfers, double-entry    | TigerBeetle          |
| Fast get-by-key; value < 4KB; lowest latency; OCC / sequences    | NATS KV              |
| Entity masters searchable by many properties (< 50ms)            | Manticore            |
| Massive objects retrieved by ID (~100ms)                         | MinIO, or SQL (NimbusDb does not exist yet)|
| Blob storage                                                     | MinIO                |

## Choosing a Reliable Messaging Pattern

| Need                                                              | Use                                         |
| ----------------------------------------------------------------- | ------------------------------------------- |
| Event published if, and only if, the database transaction commits | Outbox, in the service that publishes       |
| Message that arrives twice is handled once                        | Inbox, in the service that consumes         |
| Message that keeps failing is kept with its error, for replay     | Dead letters, on the durable consumer       |

Rules that are easy to miss: the SDK never creates streams or consumers; a replay needs `replay.<stream>.>` on the stream and `replay.<stream>.<consumer>.*` in the consumer's filter; throw to have a message delivered again, because returning from the transaction records it as handled.

## Publishing to a Stream

**Never write a retry loop around `JsContext.PublishAsync` or `StreamPublish`, and remove one when you find it.** The SDK already sends a failed publish again. Loops multiply, and a copy sent after the stream's duplicate window (2 minutes by default) is stored and handled twice.

- Make one call with a stable `MsgId` (`dedupeId` in `StreamPublish`), built from the data. Without it, the SDK only sends again when there were no responders.
- For more retries, set `NATS_PUBLISH_MAX_RETRIES` (default `1`, `0` is off).
- When the call finally fails, keep the work: the outbox, a redelivery of the message being handled, or a later run.
- Core NATS publish and request, `TryPublishAsync`, `PublishConcurrentAsync` and KV are not retried at all. Do not claim otherwise.

Details: https://github.com/connectionloops/cloops.microservices/blob/main/docs/calling-services.md#do-not-write-your-own-retry-loop

## Install

```bash
npx skills add connectionloops/cloops.microservices --skill cloops-microservices
```

Add `-g` to install globally across all projects.
