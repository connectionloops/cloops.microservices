# 📚 Documentation - cloops.microservices

Welcome to the **cloops.microservices** SDK documentation! 🎉 This SDK provides an opinionated, production-ready framework for building highly available, lean, and scalable cloud-native microservices using [NATS](https://nats.io/) as the primary communication layer.

## 📖 About This Documentation

This documentation is designed to guide you through building microservices with the cloops.microservices SDK. Whether you're just getting started or looking to implement advanced features, you'll find detailed guides covering everything from installation to distributed locking.

### What You'll Learn

- 🚀 **Getting Started**: Installation and setup instructions
- 🔧 **Core Concepts**: Dependency injection, configuration, controller and service registration
- 📡 **NATS Integration**: Building controllers with consumers and implementing request-reply or publish-subscribe patterns
- 📬 **Reliable Messaging**: Outbox, inbox and dead letters, so that no message is lost or handled twice
- 💾 **Data Persistence**: SQL Server, PostgreSQL, TigerBeetle, Manticore, MinIO and NATS KV for relational, searchable, and transactional workloads
- 🌐 **Communication**: Inter-service calls, lightweight REST endpoints, readiness and graceful shutdown
- ⚡ **Advanced Features**: Caching, feature flags, background work, distributed locks, observability, and more

### Prerequisites

Before diving in, it's recommended that you:

- 💻 Understand C# and .NET development, but its cool if you don't. C# is very easy to learn.
- 🏗️ Have basic knowledge of microservices architecture

> 💡 **Note**: This SDK uses NATS as the primary communication mechanism between services. Lightweight REST support is included for Kubernetes probes and webhook ingress. If you're new to NATS, check out the [main README](../README.md) for learning resources.

## 🔎 I want to ...

| I want to ... | Page |
| --- | --- |
| **Start** | |
| Create and run a service | [Getting started](./installation.md) |
| Answer my first message | [Your first consumer](./first-consumer.md) |
| Choose between request-reply, publish and streams | [How services talk](./microservices.md#how-services-talk) |
| Upgrade from 1.x | [Change log](./change-log.md#version-20) |
| **Set up the app** | |
| Know every setting and its default, or add my own | [Config](./config.md) |
| Know which classes are registered, or replace one | [Dependency injection](./di.md) |
| Fix `Unable to resolve service for type` | [DI troubleshooting](./di.md#unable-to-resolve-service-for-type) |
| Know what starts and stops when | [App lifecycle](./lifecycle.md) |
| Create streams, consumers and buckets | [Additional setup](./additional-setup.md) |
| **Messages** | |
| Receive messages: options, results, concurrency | [NATS consumers](./consumer.md) |
| Retry, wait between retries, or run a slow handler | [Retries and long handlers](./consumer.md#retries-and-long-handlers) |
| Keep and replay messages that failed for good | [Dead letters](./consumer.md#dead-letters) |
| Reach one pod, or all pods | [Load balancing and broadcasting](./consumer.md#load-balancing-and-broadcasting) |
| Consume subjects known only at runtime | [Dynamic consumers](./consumer.md#consumers-known-only-at-runtime) |
| Check permissions, or change a message, before every handler | [Interceptors](./consumer-hooks.md#interceptors) |
| Turn exceptions into replies | [Exception handlers](./consumer-hooks.md#exception-handlers) |
| Send a request or an event to another service | [Calling other services](./calling-services.md) |
| Publish an event with a database change, or handle a message once | [Outbox and inbox](./outbox.md) |
| Share, validate and version message types | [Schema](./schema.md) |
| Publish to a stream, and what to do when that fails | [Publish to a stream](./calling-services.md#publish-to-a-stream) |
| Let a browser use NATS | [JWT auth for UI](./ui-jwt-auth.md) |
| **HTTP** | |
| Offer a REST endpoint or webhook | [REST endpoints](./rest.md) |
| Set up health, readiness and shutdown in Kubernetes | [Readiness](./rest.md#readiness), [shutdown](./rest.md#shutdown) |
| Call an HTTP API, with timeouts, tokens or retries | [Calling HTTP APIs](./api.calls.md) |
| **Data** | |
| Choose a store | [Data persistence](./data-persistence.md) |
| Run SQL, or a script with `GO` | [SQL calls](./db.md) |
| Map rows, JSON columns and types | [Mapping SQL results](./db-mapping.md) |
| Use a transaction | [SQL transactions](./db-transactions.md) |
| Change the schema | [Migrations](./migrations.md) |
| Use a second database | [A second database](./mssql.md#a-second-database) |
| Store small values by key | [NATS KV](./kv.md) |
| Search text | [Manticore](./manticore.md) |
| Store files, or let browsers upload them | [MinIO](./min-io.md) |
| Keep balances | [TigerBeetle](./tigerbeetle.md) |
| Create unique, sortable IDs | [Snowflake IDs](./snowflake-id.md) |
| Avoid loading the same data again | [Caching](./caching.md) |
| Refresh a whole cache on a schedule | [Advanced caching](./caching-advanced.md) |
| **Work in the background** | |
| Choose between a job, a queue and a stream | [Background processing](./background-processing.md) |
| Run something on a schedule, or in a loop | [Background jobs](./background-jobs.md) |
| Answer now and finish the work later | [Background work queues](./background-work-queues.md) |
| Let only one pod do something | [Distributed locks](./distributed-locks.md) |
| Switch code on without a deploy | [Feature flags](./feature-flags.md) |
| **Watch and test** | |
| Log, change levels, or follow one request | [Logging](./logging.md) |
| Find a metric, set an alert, or add my own | [Metrics](./metrics.md) |
| Trace calls across services | [Tracing](./tracing.md) |
| Write automated tests | [Unit testing](./unit-testing.md) |
| Call a service by hand | [Testing by hand](./testing.md) |
| Use the JSON, cron and NATS helpers | [Utilities](./util.md) |
| Know what is not there yet | [Roadmap](./roadmap.md) |

## 📑 Index

- **0. 🏗️ [Introduction to microservices](./microservices.md)**
- **1. 🚀 [Getting started](./installation.md)**
- **2. 🔌 [Automated DI Setup](./di.md)**
- **3. ⚙️ [Application Config](./config.md)**
  - **3.1. [App Lifecycle (startup and shutdown)](./lifecycle.md)**
- **4. 📨 [NATS Consumers](./consumer.md)**
  - **4.1. [Your First Consumer (tutorial)](./first-consumer.md)**
  - **4.2. [Consumer Hooks (interceptors + exception handlers)](./consumer-hooks.md)**
  - **4.3. 📬 [Reliable Messaging: start here](./reliable-messaging.md)**
    - **4.3.1. [Outbox](./outbox.md)**
    - **4.3.2. [Inbox](./inbox.md)**
    - **4.3.3. [Dead Letters and Replay](./dead-letters.md)**
- **5. 📋 [Strong Schema Architecture](./schema.md)**
- **6. 🛠️ [Utility Functions](./util.md)**
- **7. 🎮 [Controllers](./controllers.md)**
- **8. 🔧 [Services](./services.md)**
- **9. 💾 [Data Persistence](./data-persistence.md)**
  - **9.1. 🗃️ [SQL Server and PostgreSQL (relational)](./mssql.md)**
    - **9.1.1. [Making SQL Database Calls](./db.md)**
    - **9.1.1.1. [Mapping SQL Results](./db-mapping.md)**
    - **9.1.1.2. [SQL Transactions](./db-transactions.md)**
    - **9.1.2. [Database Migrations](./migrations.md)**
  - **9.2. 🔍 [Manticore (searchable documents)](./manticore.md)**
  - **9.3. 🗄️ [NimbusDb (does not exist yet)](./nimbusdb.md)**
  - **9.4. 🐯 [TigerBeetle (transactional workloads)](./tigerbeetle.md)**
  - **9.5. 📦 [NATS KV](./kv.md)**
  - **9.6. 📦 [MinIO (files and blobs)](./min-io.md)**
- **10. 🌐 [Calling Other Services (NATS)](./calling-services.md)**
  - **10.1. [Calling HTTP APIs](./api.calls.md)**
- **11. 🌎 [Lightweight REST Endpoints, Readiness and Shutdown](./rest.md)**
- **12. 🧪 [Testing by Hand](./testing.md)**
  - **12.1. [Unit Testing](./unit-testing.md)**
- **13. 📊 Observability**
  - **13.1. 📝 [Logging](./logging.md)**
  - **13.2. 📈 [Metrics](./metrics.md)**
  - **13.3. 🔍 [Tracing](./tracing.md)**
- **14. 🚩 [Feature Flags](./feature-flags.md)**
- **15. [Background Processing](./background-processing.md)**
  - **15.1 ⏰ [Background Jobs (cron, `CronBackgroundService`)](./background-jobs.md)**
  - **15.2 📥 [Background Work Queues](./background-work-queues.md)**
- **16. 🔒 [Distributed Locks](./distributed-locks.md)**
- **17. 🔐 [Decentralized JWT Auth for UI](./ui-jwt-auth.md)**
- **18. 💨 [Caching](./caching.md)**
  - **18.1. [Advanced Caching](./caching-advanced.md)**
- **19. 🧭 [Additional Setup](./additional-setup.md)**
- **20. ❄️ [Snowflake ID Generation](./snowflake-id.md)**
- **21. 🗺️ [Roadmap](./roadmap.md)**
- **22. 📜 [Change Log](./change-log.md)**
