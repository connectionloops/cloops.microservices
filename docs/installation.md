# Getting Started

Create a service, run it, and call it. You need:

- [.NET SDK](https://dotnet.microsoft.com/en-us/download/dotnet) 10 or 11. The package supports `net10.0` and `net11.0`.
- A NATS server. The easiest way is [Docker](https://www.docker.com/get-started/).
- The NATS CLI, for testing by hand. See [below](#installing-nats-cli).

## 1. Run NATS

```bash
docker run -p 4222:4222 nats:latest --jetstream
```

## 2. Create a project

**From the GitHub template.** Best outside Connection Loops: start from [cloops.microservices.template](https://github.com/connectionloops/cloops.microservices.template).

**From the NuGet template.** Best inside Connection Loops. The project it creates uses private packages.

```bash
# install the template, once
dotnet new install cloops.microservice.template

# create a project
dotnet new cloops.microservice -n <name_of_service>
```

To get the newest template, run `dotnet new uninstall cloops.microservice.template` and install it again.

**In an existing project.** Add the package to a console app:

```bash
dotnet add package cloops.microservices
```

or in the `.csproj`:

```xml
<PackageReference Include="cloops.microservices" Version="2.*" />
```

`2.*` stays on version 2. `*` always takes the newest version, including new major versions, so read the [change log](./change-log.md) when the major number changes.

Then make this your `Program.cs`:

```cs
using CLOOPS.microservices;

var app = new App();
await app.RunAsync();
```

That is the whole setup. The SDK finds your classes [by their namespace](./di.md).

## 3. Run it

```bash
export DOTNET_ENVIRONMENT=Development # readable logs
export ENABLE_NATS_CONSUMERS=True     # receive messages
dotnet run
```

In a second terminal:

```bash
curl localhost:8080/readyz
# {"ready":true}
```

Now [write your first consumer](./first-consumer.md).

## Settings to know first

Every setting is an [environment variable](./config.md#environment-variables). These two surprise people:

| You want to | Set |
| --- | --- |
| Receive NATS messages in your `[NatsConsumer]` methods | `ENABLE_NATS_CONSUMERS=True`. They are off by default |
| Run a service that does not use NATS | `NATS_URL=""`. Otherwise the SDK keeps looking for NATS on localhost and `/readyz` stays `503` |

To use [distributed locks](./distributed-locks.md), or a [cache](./caching.md) that refreshes with Redis, also create the bucket they are stored in:

```bash
nats kv add locks
```

## Installing NATS CLI

**macOS**

```bash
brew install nats-io/nats-tools/nats
```

**Windows**, with [Scoop](https://scoop.sh)

```powershell
scoop bucket add extras
scoop install extras/natscli
```

**Anything else:** download it from the [releases page](https://github.com/nats-io/natscli/releases) and put it on your `PATH`.

The CLI uses `nats://127.0.0.1:4222` unless you tell it otherwise. If you work with several servers, save each as a context:

```bash
nats context save local --server=nats://127.0.0.1:4222
nats context select local
```

## Troubleshooting

| Symptom | Cause | Fix |
| --- | --- | --- |
| `Cannot connect to NATS, retrying` | NATS is not running, or `NATS_URL` is wrong | Check with `nats server check connection` |
| `address already in use` | Another program uses port 8080 | Set `REST_PORT` |
| `NATS consumers are disabled` | The default | `ENABLE_NATS_CONSUMERS=True` |
| The log is JSON | `DOTNET_ENVIRONMENT` is `Production` by default | Set it to `Development` |

## Next steps

- [Your first consumer](./first-consumer.md)
- [How classes are registered](./di.md)
- [What happens at startup and shutdown](./lifecycle.md)

---

[Back to documentation index](./README.md)
