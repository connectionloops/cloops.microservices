# Your First Consumer

You will build a service that answers a NATS request, call it with the `nats` command, and then move the logic into its own class.

You need the .NET 10 or 11 SDK, Docker and the [NATS CLI](./installation.md#installing-nats-cli).

## 1. Start NATS

In its own terminal:

```bash
docker run --rm -p 4222:4222 nats:latest --jetstream
```

## 2. Create the project

```bash
dotnet new console -n YourApp
cd YourApp
dotnet add package cloops.microservices
```

Replace `Program.cs` with:

```csharp
using CLOOPS.microservices;

var app = new App();
await app.RunAsync();
```

## 3. Define the messages

`Messages/Greeting.cs`:

```csharp
namespace YourApp.Messages;

public record GreetingRequest(string Name);

public record GreetingReply(string Text);
```

Keep messages out of the `Controllers` and `Services` namespaces. The SDK registers every class it finds there.

## 4. Write the consumer

`Controllers/GreetingController.cs`:

```csharp
using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta;
using NATS.Client.Core;
using YourApp.Messages;

namespace YourApp.Controllers;

public class GreetingController
{
    [NatsConsumer("greetings.hello")]
    public Task<NatsAck> Hello(NatsMsg<GreetingRequest> msg, CancellationToken ct = default)
    {
        var reply = new GreetingReply($"Hello, {msg.Data!.Name}!");
        return Task.FromResult(new NatsAck(true, reply));
    }
}
```

The SDK finds the class because its namespace ends with `Controllers`. The second argument of `NatsAck` is the reply.

## 5. Run it

Consumers are off by default, so turn them on:

```bash
export DOTNET_ENVIRONMENT=Development
export ENABLE_NATS_CONSUMERS=True
dotnet run
```

Among the startup lines you should see:

```text
✅ Registered controller (no interface): GreetingController
✅ NATS connected
Subscribed to greetings.hello with queue group: greetings.hello-
```

`Development` prints readable logs and checks at startup that every class can be created. The service connects to `nats://localhost:4222` unless you set `NATS_URL`. It also listens on port 8080 for [health checks](./rest.md). If that port is taken, set `REST_PORT`.

## 6. Call it

In another terminal:

```bash
nats request greetings.hello '{"name":"Ada"}'
```

The reply:

```json
{"text":"Hello, Ada!"}
```

## 7. Move the logic into a service

Controllers deal with NATS. Services hold the logic, so you can test and reuse it without NATS.

`Services/GreetingService.cs`:

```csharp
namespace YourApp.Services;

public class GreetingService
{
    public string Greet(string name) => $"Hello, {name}! It is {DateTime.UtcNow:dddd}.";
}
```

Ask for it in the controller's constructor:

```csharp
using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta;
using NATS.Client.Core;
using YourApp.Messages;
using YourApp.Services;

namespace YourApp.Controllers;

public class GreetingController(GreetingService greetings)
{
    [NatsConsumer("greetings.hello")]
    public Task<NatsAck> Hello(NatsMsg<GreetingRequest> msg, CancellationToken ct = default)
    {
        var reply = new GreetingReply(greetings.Greet(msg.Data!.Name));
        return Task.FromResult(new NatsAck(true, reply));
    }
}
```

There is nothing to register: the namespace ends with `Services`. Stop the app with Ctrl+C, run it again and repeat the request. The reply now names the day.

## It did not work?

| You see | Do this |
| --- | --- |
| `No responders are available` | The app is not subscribed. Check `ENABLE_NATS_CONSUMERS=True` and the log line `Subscribed to greetings.hello` |
| The request times out | The app received the message but did not answer. Its log says why, usually JSON that does not fit `GreetingRequest` |
| `Cannot connect to NATS, retrying` | NATS is not running, or `NATS_URL` points elsewhere |
| `Unable to resolve service for type 'System.String'` at startup | The records are in the `Controllers` or `Services` namespace. Move them to `YourApp.Messages` |

More in [My handler is never called](./consumer.md#my-handler-is-never-called).

## Next

- [Consumers](./consumer.md): every option, retries, and messages that survive a restart.
- [Dependency injection](./di.md): what the SDK registers for you.
- [Calling other services](./calling-services.md): send requests and events from your code.

[Back to documentation index](./README.md)
