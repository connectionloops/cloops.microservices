# Application Configuration

## Table of Contents

1. [Overview](#overview)
2. [BaseAppSettings](#baseappsettings)
3. [Extending AppSettings](#extending-appsettings)
4. [Environment Variables](#environment-variables)
5. [Secret Management](#secret-management)
6. [How to read configs through Dependency Injection](#how-to-read-configs-through-dependency-injection)

## Overview

The `cloops.microservices` SDK provides a simple and flexible configuration system based on environment variables. Configuration is managed through the `BaseAppSettings` class, which is automatically registered in the dependency injection container.

## BaseAppSettings

`BaseAppSettings` has one property per SDK setting, read once from the environment when the app starts. The [tables below](#environment-variables) list the variables with their properties. `AssemblyName` is the only property without a variable: it is the name of your app's assembly.

## Extending AppSettings

You can extend `BaseAppSettings` to add your own configuration properties:

```csharp
namespace YourApp.Services;

public class AppSettings : BaseAppSettings
{
    public string ApiKey { get; init; } = Environment.GetEnvironmentVariable("API_KEY") ?? "";

    public int MaxRetries { get; init; } = int.Parse(
        Environment.GetEnvironmentVariable("MAX_RETRIES") ?? "3"
    );

    public bool FeatureEnabled { get; init; } = Convert.ToBoolean(
        Environment.GetEnvironmentVariable("FEATURE_ENABLED") ?? "False"
    );
}
```

Put `AppSettings` in a namespace ending with `services`, so the SDK registers it in DI. To also use it as `app.appSettings` in `Program.cs`:

```csharp
using CLOOPS.microservices;
using YourApp.Services;

var app = new App();
app.appSettings = new AppSettings(); // Use your custom class
await app.RunAsync();
```

The SDK configures its own features inside `new App()`, before your class exists. Change them with environment variables, not by overriding a property.

## Environment Variables

No variable is required to start. An optional feature is off, and costs nothing, until its variable is set. Two things are on by default: NATS (`NATS_URL`) and the REST server (`ENABLE_REST_ENDPOINTS`).

On/off variables accept `True`, `False`, `1` or `0` in any case. The one exception is `NATS_CONSUMER_DOUBLE_ACK`, see [below](#nats). `REST_PORT`, `TB_CLUSTER_ID`, `HTTP_TIMEOUT_SECONDS`, `INBOX_RETENTION_DAYS` and `NATS_PUBLISH_MAX_RETRIES` accept whole numbers. For all of these an empty value means the default, and an invalid value stops the app at startup with an error that names the variable.

"Required" below means required for that feature.

### App

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `DEBUG` | `Debug` | `False` | No | Logs at `Debug` level |
| `DOTNET_ENVIRONMENT` | | `Production` | No | `Production` logs compact JSON. Any other value logs readable text |
| `CLUSTER` | `Cluster` | `ccnp` | No | Cluster name attached to telemetry |
| `OTELENDPOINT` | `OtelEndpoint` | None | No | OTLP **gRPC** collector address, e.g. `http://alloy:4317`. Turns on [metrics](./metrics.md) and [traces](./tracing.md) |
| `OTELHEADERS` | `OtelHeaders` | None | If your collector needs them | Extra OTLP headers, e.g. `key1=value1,key2=value2`. Used only with `OTELENDPOINT` |

`OTELENDPOINT` and `OTELHEADERS` have no underscore. The standard `OTEL_TRACES_SAMPLER` variables also work, see [Sampling](./tracing.md#sampling).

### NATS

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `NATS_URL` | `NatsURL` | `nats://localhost:4222` | No | NATS server. **Set it to an empty string to run without NATS**, otherwise the service [never becomes ready](./rest.md#readiness) |
| `NATS_CREDS` | `NatsCreds` | None | If the server needs it | Content of the credentials file, not its path. **Secret** |
| `ENABLE_NATS_CONSUMERS` | `EnableNatsConsumers` | `False` | Yes, to receive messages | Starts your `[NatsConsumer]` methods |
| `NATS_CONSUMER_MAX_DOP` | | `128` | No | How many messages each consumer handles at once, per pod. At 200 ms per message, 128 gives about 640 messages a second |
| `NATS_SUBSCRIPTION_QUEUE_SIZE` | | 2 × `NATS_CONSUMER_MAX_DOP` (`256`) | No | Messages held in memory per subscription. If it is too high, JetStream messages wait longer than their ack wait and are delivered twice |
| `NATS_CONSUMER_DOUBLE_ACK` | | `True` | No | Waits for the server to confirm each JetStream ack. `False` is faster, but a crash can lose an ack and repeat a message. Accepts only `True` or `False`; anything else, including `0`, means `True` |
| `NATS_PUBLISH_MAX_RETRIES` | `NatsPublishMaxRetries` | `1` | No | How often a failed publish to a stream is [sent again](./calling-services.md#what-the-sdk-sends-again), from `0` (off) to `65535`. Nothing is sent again later than 90 seconds after the call began. Use this instead of [your own retry loop](./calling-services.md#do-not-write-your-own-retry-loop) |
| `NATS_DRAIN_TIMEOUT_SECONDS` | `NatsDrainTimeoutSeconds` | `20` | No | Time running handlers get to finish at [shutdown](./rest.md#shutdown). |
| `NATS_DYNAMIC_CONSUMER_DISCOVERY_TIMEOUT_SECONDS` | | `30` | No | Time each `INatsDynamicConsumerSource` gets to list its consumers. `0` means no limit |
| `POD_NAME` | | `HOSTNAME`, then the machine name | No | Fills `{POD_NAME}` in [queue group names](./consumer.md#queue-group-name-placeholders) |

### Minting NATS credentials

Set both to register `INatsTokenMintingService`. With only one, the app logs a warning and minting stays off. See [Decentralized JWT Auth for UI](./ui-jwt-auth.md).

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `NATS_ACCOUNT_SIGNING_SEED` | `NatsAccountSigningSeed` | None | Yes | Seed of an account **signing key**. Starts with `SA`. **Highly confidential:** it can mint any user in the account. Set it only on the service that mints |
| `NATS_ACCOUNT_PUBLIC_KEY` | `NatsAccountPublicKey` | None | Yes | Public key of the **main** account, not of the signing key. Starts with `A`. Not a secret |

To find them, on the machine that holds your `nsc` keys:

- **Seed:** in `nsc/nkeys/keys/A`, run `find . -type f -name "*.nk"`, then read the file named after the **signing key's** public key.
- **Public key:** run `nsc list keys --account=<account-name>` and take the **main** account's key.

### REST

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `ENABLE_REST_ENDPOINTS` | `EnableRestEndpoints` | `True` | No | Serves `/healthz`, `/readyz` and your [REST endpoints](./rest.md) |
| `REST_PORT` | `RestPort` | `8080` | No | Port to listen on |
| `REST_API_SECRET` | `RestApiSecret` | None | Yes, if any endpoint uses `RestAuth.Required` | Shared secret callers must send. **Secret** |

### Outgoing HTTP calls

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `HTTP_TIMEOUT_SECONDS` | `HttpTimeoutSeconds` | `30` | No | [Total timeout](./api.calls.md#timeouts) of every `IHttpClientFactory` client that doesn't set its own, from `1` to `65535`. Keep it below your consumers' `AckWait` |

### SQL database

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `CNSTR` | `ConnectionString` | None | Yes | Registers `IDB`. The value [selects SQL Server or PostgreSQL](./db.md#connecting). **Secret** |
| `ENABLE_MIGRATIONS` | `EnableMigrations` | `True` | No | Runs [migrations](./migrations.md) at startup when a `migrations` folder sits next to the app |

### Outbox and inbox

See [Reliable Messaging](./reliable-messaging.md).

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `ENABLE_OUTBOX` | `EnableOutbox` | `False` | Yes | Turns on [`IOutbox`](./outbox.md) and publishes saved events from this pod. Needs `CNSTR` and `NATS_URL` |
| `ENABLE_INBOX` | `EnableInbox` | `False` | Yes | Turns on [`IInbox`](./inbox.md). Needs `CNSTR` |
| `INBOX_RETENTION_DAYS` | `InboxRetentionDays` | `14` | No | How long handled messages are remembered. Must exceed the longest redelivery and [how long dead letters are kept](./inbox.md#retention) |

### Storage and search

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `MANTICORE_URL` | `ManticoreEndpoint` | None | Yes | Manticore HTTP address, e.g. `http://localhost:9308`. Registers [`IManticore`](./manticore.md) |
| `MINIO_ENDPOINT` | `ObjectStoreEndpoint` | None | Yes | `host:port` or a URL. Registers [`IObjectStore`](./min-io.md) |
| `MINIO_ACCESS_KEY` | `ObjectStoreAccessKey` | None | Yes | Access key. Without it a warning is logged and object storage stays off |
| `MINIO_SECRET_KEY` | `ObjectStoreSecretKey` | None | Yes | Secret key, same behaviour. **Secret** |
| `MINIO_PUBLIC_ENDPOINT` | `ObjectStorePublicEndpoint` | `MINIO_ENDPOINT` | No | Address written into presigned URLs, when browsers use a different one |
| `MINIO_REGION` | `ObjectStoreRegion` | `us-east-1` | No | Region requests are signed for |
| `MINIO_USE_SSL` | `ObjectStoreUseSsl` | `True` | No | TLS for an endpoint given without a scheme. |

### Caching

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `REDIS_CONNECTION_STRING` | `RedisConnectionString` | None | No | Adds Redis as the shared second level of [caches](./caching.md). Without it, caches live in each pod's memory. **Secret** if it has a password |
| `REDIS_INSTANCE_NAME` | `RedisInstanceName` | `{AssemblyName}:` | No | Prefix for every Redis key, so services can share a Redis |

### Feature flags

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `GROWTHBOOK_CLIENT_KEY` | `GrowthBookClientKey` | None | Yes | Loads [feature flags](./feature-flags.md) from GrowthBook. Without it every flag returns its default |
| `GROWTHBOOK_API_HOST` | `GrowthBookApiHost` | `https://gb-proxy.ccnp.cloops.in` | Set it to the internal address inside the cluster | GrowthBook proxy address. The default is [public](./feature-flags.md#turning-it-on) |

### TigerBeetle

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `TB_ADDRESSES` | `TigerBeetleAddresses` | None | Yes | Comma-separated replica addresses, as IP addresses, e.g. `127.0.0.1:3000`. Registers [`TigerBeetle.Client`](./tigerbeetle.md) |
| `TB_CLUSTER_ID` | `TigerBeetleClusterId` | `0` | No | Cluster ID. |

### Snowflake IDs

| Variable | Property | Default | Required | What it does |
| --- | --- | --- | --- | --- |
| `ENABLE_SNOWFLAKE_ID` | `EnableSnowflakeId` | `False` | Yes | Registers the [ID generator](./snowflake-id.md) |
| `SNOWFLAKE_GENERATOR_ID` | `SnowflakeGeneratorId` | None | Yes | Number from `0` to `1023`, unique to each replica and stable across restarts. Without it the app stops at startup |

### Example

A local service with NATS consumers and a database:

```bash
export DOTNET_ENVIRONMENT=Development
export NATS_URL=nats://localhost:4222
export ENABLE_NATS_CONSUMERS=True
export CNSTR="Server=localhost;Database=mydb;User Id=<user>;Password=<password>;TrustServerCertificate=True"
```

A service that only uses REST:

```bash
export NATS_URL=""
export REST_PORT=8080
export REST_API_SECRET="<your-secret>"
```

## Secret Management

**⚠️ Important:** Never commit sensitive credentials (API keys, connection strings, tokens) to version control.

We strongly recommend using a secret management service like **Doppler** to securely manage your environment variables, especially in production environments.

### Using Doppler

1. **Install Doppler CLI:**

   ```bash
   brew install doppler  # macOS
   # or
   curl -Ls --tlsv1.2 --proto "=https" https://cli.doppler.com/install.sh | sh
   ```

2. **Login and setup:**

create a file doppler.yaml

```yaml
setup:
  - project: your-project
    config: dev
```

To login to doppler, just export an environment variable `DOPPLER_TOKEN` with your doppler token.

and run below command -

```bash
doppler setup
```

3. **Run your application with Doppler:**

   ```bash
   doppler run -- dotnet run
   ```

Doppler automatically injects environment variables from your configured project and config, keeping secrets out of your codebase and deployment manifests.

> If using doppler on kubernetes or other production environments, check out official doppler [integration guide](https://www.doppler.com/integrations).

### Other Secret Management Options

- **Azure Key Vault** - For Azure-hosted applications
- **AWS Secrets Manager** - For AWS-hosted applications
- **HashiCorp Vault** - For self-hosted secret management
- **Kubernetes Secrets** - For containerized deployments

## How to read configs through Dependency Injection

`BaseAppSettings` (or your custom `AppSettings`) is automatically registered as a singleton in the DI container during application initialization. You can inject it into any service through constructor injection.

### Basic Injection

```csharp
namespace YourApp.Services;

public class MyService
{
    private readonly AppSettings _settings;

    public MyService(AppSettings settings)
    {
        _settings = settings;
    }

    public void DoSomething()
    {
        if (_settings.Debug)
        {
            Console.WriteLine("Debug mode enabled");
        }
    }
}
```

---

**Next Steps:**

- **[Your first consumer](./first-consumer.md)**
- [Back to documentation index](./README.md)
