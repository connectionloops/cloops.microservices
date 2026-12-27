# Strong Schema Architecture

A message is a contract between services. Put all message types in **one package that every service references**, so a change is visible, reviewed, and checked by the compiler.

That package is yours to write. It gives you:

- **One message type per subject.** A consumer always knows what it gets.
- **Validation in the message itself.** The SDK runs it before your handler.
- **Typed subjects.** A wrong subject or type does not compile.

Start from the [reference code](https://github.com/connectionloops/cloops.nats/tree/main/examples/schema) in `cloops.nats`. For a single service, plain records in `YourApp.Messages` are enough.

## A message

```csharp
using System.ComponentModel.DataAnnotations;

namespace YourApp.Messages;

public abstract class BaseMessage
{
    public virtual void Validate()
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(this, new ValidationContext(this), results, validateAllProperties: true))
            throw new ValidationException(string.Join("; ", results.Select(r => r.ErrorMessage)));
    }
}

public class CreateOrder : BaseMessage
{
    [Required]
    public string CustomerId { get; set; } = "";

    [Range(1, 1000)]
    public int Quantity { get; set; }
}
```

The consumer takes that type and needs no checks of its own:

```csharp
[NatsConsumer("orders.create")]
public async Task<NatsAck> Create(NatsMsg<CreateOrder> msg, CancellationToken ct = default)
    => new NatsAck(true, await orders.CreateAsync(msg.Data!, ct));
```

## Validation

### When a message is received

Before the handler runs, the SDK looks for a public method `Validate()` without parameters on the payload type and calls it. No base class or interface is needed. If it throws anything, the message is invalid and **the handler does not run**.

What happens then:

- **Core NATS:** the message is dropped. A caller gets no reply and waits until its timeout.
- **JetStream:** the message is terminated, because a retry cannot make it valid. With [`DeadLetter`](./consumer.md#dead-letters) set, it is stored there first.
- `Message validation failed for subject ...` is logged at `Error`, and the message counts as `status="fail"` in the [metrics](./metrics.md).

To answer the caller with the reason, add an [exception handler](./consumer-hooks.md#validation-failures).

Validation does not run when the payload is JSON `null`: check `msg.Data` if a sender may do that.

### When a message is sent

`PublishAsync` and `RequestAsync` do **not** validate. The typed subjects below do, because they call `Validate()` themselves.

### Nested objects

.NET's `Validator` checks only the message's own properties. Rules inside a nested object or a list are **ignored** unless you check them:

```csharp
using System.ComponentModel.DataAnnotations;

namespace YourApp.Messages;

public class OrderLine : BaseMessage
{
    [Range(1, 1000)]
    public int Quantity { get; set; }
}

public class ImportOrder : BaseMessage
{
    [Required]
    public List<OrderLine> Lines { get; set; } = [];

    public override void Validate()
    {
        base.Validate();
        foreach (var line in Lines) line.Validate();
    }
}
```

The reference code has the same limit.

## JSON format

`cloops.nats` reads and writes payloads with `BaseNatsUtil.JsonSerializerOptions`:

| Value | Written as | Read |
| --- | --- | --- |
| Property names | camelCase | In any case |
| `long`, `ulong` | A string: `"5"`, because JavaScript loses digits above 2⁵³ | From a string or a number |
| Enums | Their name: `"Monday"` | From the name or the number |
| Other numbers | A number | From a number or a string |
| `null` | `null`; the property is not left out | |

Services in other languages must follow the same rules. The `long` rule comes from two converters, `Int64StringJsonConverter` and `UInt64StringJsonConverter`, in `CLOOPS.NATS.Serialization`. Add them to your own `JsonSerializerOptions` if you must produce the same JSON elsewhere:

```csharp
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Converters = { new Int64StringJsonConverter(), new UInt64StringJsonConverter() }
};
```

`BaseNatsUtil.Serialize(value)` and `BaseNatsUtil.Deserialize<T>(json)` use all of the rules above. See [how payloads are sent](./calling-services.md#how-payloads-are-sent) for `byte[]`.

## Typed subjects

A subject builder is a method that returns a subject object, which accepts one message type. The three kinds match the [three ways to talk](./microservices.md#how-services-talk):

| Name starts with | Type | Sends with |
| --- | --- | --- |
| `P_` | `P_Subject<T>` | Core publish |
| `S_` | `S_Subject<T>` | Stream publish |
| `R_` | `R_Subject<TRequest, TReply>` | Request-reply |

**These types are not in the SDK.** Copy them from the reference code into your package. A minimal one looks like this:

```csharp
using CLOOPS.NATS;
using YourApp.Messages;

namespace YourApp.Subjects;

public class P_Subject<T>(ICloopsNatsClient client, string subject) where T : BaseMessage
{
    public ValueTask Publish(T payload, CancellationToken ct = default)
    {
        payload.Validate();
        return client.PublishAsync(subject, payload, cancellationToken: ct);
    }
}

public class OrderSubjects(ICloopsNatsClient client)
{
    public P_Subject<CreateOrder> P_CreateOrder() => new(client, "orders.create");
}

public static class SubjectExtensions
{
    public static OrderSubjects Orders(this ICloopsNatsClient client) => new(client);
}
```

Now sending the wrong type does not compile:

```csharp
await nats.Orders().P_CreateOrder().Publish(new CreateOrder { CustomerId = "c-7", Quantity = 2 }, ct);
```

An invalid message throws `ValidationException` and is not sent. The methods of the full reference code are described in [Calling other services](./calling-services.md#typed-subjects).

If you build a subject from an id, make sure the id has no `.`, `*`, `>` or space. Each would change the subject.

## Changing a message safely

Services are deployed at different times, and a stream can still hold old messages. So:

| Change | Safe? |
| --- | --- |
| Add an optional property | Yes. Unknown properties are ignored, missing ones get their default |
| Add a `[Required]` property, or tighten a rule | No. Messages already in the stream or sent by old services fail validation |
| Rename or remove a property | No. Add the new one, move every service, then remove the old one |
| Change the type of a subject | No. Use a new subject, such as `orders.created.v2` |

Version the package, and count an unsafe change as a new major version.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `Validate()` is never called | It is not public, has parameters, or the payload is `null` |
| A rule on a nested object is ignored | [Check nested objects](#nested-objects) yourself |
| A JavaScript client gets ids as strings | That is on purpose for `long`. See [JSON format](#json-format) |
| `Can't process message ...` in the log | The JSON does not fit the type at all, so validation never ran. See [failures](./consumer.md#what-each-result-does) |

[Back to documentation index](./README.md)
