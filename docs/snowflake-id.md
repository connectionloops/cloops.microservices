# Snowflake ID Generation

A Snowflake ID is a unique 64-bit number that a pod creates by itself, without asking a database. IDs sort roughly by creation time and fit a `bigint` column. The SDK uses the [IdGen](https://github.com/RobThree/IdGen) library.

Use them for primary keys, event IDs and idempotency keys. If you cannot give each replica its own number, use `Guid.CreateVersion7()` instead: it also sorts by time and needs no setup, but takes twice the space.

## Turn it on

```bash
export ENABLE_SNOWFLAKE_ID=True
export SNOWFLAKE_GENERATOR_ID=3   # 0 to 1023, different for every replica
```

If the generator ID is missing, not a number or out of range, the app stops at startup. It does not guess, because a wrong ID creates duplicates.

## Create an ID

```csharp
using IdGen;

namespace YourApp.Services;

public class OrderService(IIdGenerator<long> ids)
{
    public long NewOrderId() => ids.CreateId();
}
```

The generator is a singleton and thread-safe. You can also inject the class `IdGenerator`, which adds two things:

```csharp
long[] batch = idGenerator.Take(100).ToArray();
DateTimeOffset createdAt = idGenerator.FromId(batch[0]).DateTimeOffset; // also .GeneratorId and .SequenceNumber
```

Do not create a second `IdGenerator` with the same ID. The two would produce duplicates.

## IDs in JSON and JavaScript

**JavaScript cannot hold these numbers.** It is exact only up to 2^53, and Snowflake IDs are far above that, so `JSON.parse` silently changes the last digits. Send them as strings.

- **NATS messages, and `BaseUtil.Serialize`:** already done. The SDK writes every `long` and `ulong` as a string, and reads both strings and numbers.
- **REST responses:** objects you return are written with plain numbers. Put a converter on the property:

```csharp
using System.Text.Json.Serialization;
using CLOOPS.NATS.Serialization;

namespace YourApp.Services;

public class OrderResponse
{
    [JsonConverter(typeof(Int64StringJsonConverter))]
    public long Id { get; init; } // "1586571759992188928"

    [JsonConverter(typeof(Int64StringJsonConverter))]
    public long? ParentId { get; init; }
}
```

`Int64StringJsonConverter` is for `long` and `UInt64StringJsonConverter` for `ulong`. Both write strings and read strings or numbers. To apply them everywhere, add them to the `Converters` of your own `JsonSerializerOptions`, or return `Results.Json(order, BaseUtil.JsonSerializerOptions)` from the endpoint.

In TypeScript, declare such IDs as `string`.

## A generator ID for every replica

Two running replicas with the same generator ID create **duplicate IDs**, and nothing detects it. This also applies to different services that write to the same table.

On Kubernetes, use a StatefulSet. It numbers its pods 0, 1, 2 and never runs two pods with the same number, also not during a rolling update:

```yaml
apiVersion: apps/v1
kind: StatefulSet
metadata:
  name: orders
spec:
  serviceName: orders
  replicas: 3
  selector:
    matchLabels: { app: orders }
  template:
    metadata:
      labels: { app: orders }
    spec:
      containers:
        - name: orders
          image: registry.example.com/orders:1.0.0
          env:
            - name: ENABLE_SNOWFLAKE_ID
              value: "True"
            - name: SNOWFLAKE_GENERATOR_ID
              valueFrom:
                fieldRef:
                  fieldPath: metadata.labels['apps.kubernetes.io/pod-index']
```

Kubernetes sets the `pod-index` label since version 1.28. On older clusters, take the number from the end of the pod name (`orders-2`) in a start script.

What does not work:

- **A Deployment with a fixed number:** all replicas share it, and a rolling update overlaps old and new pods.
- **Random numbers, or a hash of the host name:** with 1,024 values, collisions are likely. Among 40 replicas there is about a 50% chance.

## Limits

| | |
| --- | --- |
| Generators | 1,024 (0 to 1023) |
| IDs per generator | 4,096 per millisecond |
| Starts at | 2015-01-01 UTC |
| Last ID | September 2084 |

**Bursts:** after 4,096 IDs in one millisecond, `CreateId()` waits for the next one instead of throwing.

**Order:** IDs of one replica always increase. Across replicas, the order is only as exact as their clocks.

**Not secret:** an ID reveals when it was created, and others can be guessed. Do not use it as an access token.

## When the clock moves back

If the system clock goes backwards while the app runs, `CreateId()` throws `InvalidSystemClockException` until the clock has caught up. It never creates a duplicate. To test without an exception, use `idGenerator.TryCreateId(out var id)`.

The generator remembers nothing across a restart. If the clock was moved back while the pod was down, duplicates are possible. So keep the clocks in sync with NTP, and keep a unique constraint on the column.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `SNOWFLAKE_GENERATOR_ID is missing or invalid` at startup | Not set, negative or not a whole number. The label may be missing on an old cluster |
| `GeneratorId must be from 0 to 1023` at startup | The number is too large |
| Cannot resolve `IIdGenerator<long>` | `ENABLE_SNOWFLAKE_ID` is not `True` |
| Duplicate keys | Two replicas share a number. Compare the log line `Configured Snowflake ID generator (IdGen) with generator-id ...` of each pod |
| The browser shows an ID that ends in different digits | It was sent as a number, see [above](#ids-in-json-and-javascript) |

---

[Back to documentation index](./README.md)
