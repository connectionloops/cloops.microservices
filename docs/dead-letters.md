# Dead Letters

A dead letter is a copy of a message that a consumer gave up on, stored with the error. You can look at it, fix the cause, and replay it.

Without dead letters, a message that fails for good leaves only a line in the log. With them, it waits until somebody deals with it. For the bigger picture, see [Reliable Messaging](./reliable-messaging.md).

## Quick start

**1. Create the streams and the consumer.** The SDK does not create them:

```bash
nats stream add ORDERS --subjects "orders.>,replay.ORDERS.>" --max-age 14d --defaults
nats stream add DLQ --subjects "dlq.>" --max-age 30d --dupe-window 5m --defaults
nats consumer add ORDERS billing --pull --wait 30s \
  --filter orders.created --filter "replay.ORDERS.billing.*" --defaults
```

If they exist already, change them. `--subjects` and `--filter` replace the whole list, so repeat what is there:

```bash
nats stream edit ORDERS --subjects "orders.>,replay.ORDERS.>" -f
nats consumer edit ORDERS billing --filter orders.created --filter "replay.ORDERS.billing.*" -f
```

**2. Name a dead-letter subject.** One per consumer keeps them apart:

```csharp
[NatsConsumer("orders.created", "billing", MaxAttempts = 5, RetryBackoff = "1s,5s,30s", DeadLetter = "dlq.billing")]
```

**3. [Add an alert](#alert-on-it).** A dead-letter queue that nobody watches still loses messages.

**4. Add a way to [replay](#look-at-them-and-replay-them).**

### Settings of the dead-letter stream

| Setting | Why |
| --- | --- |
| Retention `limits` (the default) | With `interest` and no consumer, the server confirms a message and drops it |
| No limit per subject (the default) | A consumer's dead letters share one subject, so older ones would be deleted |
| `--max-age`: the time you need to react | Afterwards the dead letter is gone. Keep it shorter than the [inbox retention](./inbox.md#retention) |
| `--dupe-window`: longer than the consumer's `AckWait` plus its last `RetryBackoff` (30 seconds without one) | A crash right after storing stores the message twice. This drops the second copy |

On the consumer, leave `MaxDeliver` at -1 and set `MaxAttempts` in code. Otherwise the server can give up first, and then there may be no dead letter.

## What becomes a dead letter

| What happened | Error type stored |
| --- | --- |
| The handler threw, and `MaxAttempts` (or the consumer's `MaxDeliver`) is used up | The exception's type |
| The handler returned `new NatsAck(false)`, and `MaxAttempts` is used up | `HandlerNak` |
| The payload cannot be read, or its `Validate()` throws. At once, without retries | The exception's type |
| The handler returned a terminate | `HandlerTerminate` |
| An [exception handler](./consumer.md#consumer-exception-handlers) returned a terminate | The exception's type |
| An [interceptor](./consumer.md#consumer-interceptors) rejected it without redelivery | `InterceptorReject` |
| An interceptor threw, and `MaxAttempts` is used up | The exception's type |

These do **not** become dead letters:

- a message that was acked, also if an exception handler did that;
- a message on a subject that no handler of the consumer listens to. It stays unacked;
- a message that keeps failing without `MaxAttempts` and `MaxDeliver`. It is retried forever. The SDK warns about this at startup;
- a core NATS message. `DeadLetter` needs a durable consumer. Without one the consumer does not start, and if other consumers are valid, nothing is logged.

A nak from an exception handler, or one with its own `NakDelay`, does not count as giving up. It can go on past `MaxAttempts`. Two naks do count: one on the last delivery that the consumer's `MaxDeliver` allows, and one after a failed `Validate()`.

## What is stored

The payload byte for byte, the original headers, and these:

| Header | Value |
| --- | --- |
| `Cloops-Dlq-Subject`, `-Stream`, `-Sequence`, `-Timestamp` | Where the message was first published, and when (Unix ms) |
| `Cloops-Dlq-Consumer` | The consumer that failed |
| `Cloops-Dlq-Attempts` | Deliveries, counted from the last replay |
| `Cloops-Dlq-Time` | When it failed (UTC) |
| `Cloops-Dlq-Error-Type`, `-Error-Message` | The error, on one line, at most 512 characters |
| `Cloops-Dlq-Replays` | How often it was replayed. Absent before the first replay |
| `Cloops-Dlq-Original-Nats-*` | The original `Nats-*` headers, renamed so that the server does not act on them again |

The stack trace is in the log, not here. Look for `Dead-lettered message` and the sequence.

Header values are ASCII. Other characters, also in the error message, become `?`. The payload is not affected.

## Look at them and replay them

`NatsDeadLetterQueue` lists, replays and deletes dead letters. These endpoints put it behind the [REST secret](./rest.md#authentication):

```csharp
using System.Text;
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace shop.Rest;

public class DeadLetterEndpoints(ICloopsNatsClient nats, ILogger<DeadLetterEndpoints> logger)
{
    private readonly NatsDeadLetterQueue queue = new(nats, "dlq.billing");

    // The oldest 100, without payloads.
    [RestEndpoint(RestHttpMethod.Get, "/admin/dead-letters", RestAuth.Required)]
    public async Task<IResult> List(CancellationToken ct) => Results.Ok(await queue.ListAsync(ct)
        .Take(100)
        .Select(letter => new { letter.Sequence, letter.Subject, letter.Time, letter.Attempts, letter.Replays, letter.ErrorType, letter.ErrorMessage })
        .ToListAsync(ct));

    [RestEndpoint(RestHttpMethod.Get, "/admin/dead-letters/{sequence}", RestAuth.Required)]
    public async Task<IResult> Payload(HttpContext context, CancellationToken ct) =>
        await queue.GetAsync(Sequence(context), ct) is { } letter
            ? Results.Text(Encoding.UTF8.GetString(letter.Data.Span))
            : Results.NotFound();

    [RestEndpoint(RestHttpMethod.Post, "/admin/dead-letters/{sequence}/replay", RestAuth.Required)]
    public async Task<IResult> Replay(HttpContext context, CancellationToken ct)
    {
        logger.LogInformation("Replaying dead letter {Sequence}", Sequence(context));
        try
        {
            return await queue.ReplayAsync(Sequence(context), ct) ? Results.NoContent() : Results.NotFound();
        }
        catch (InvalidOperationException ex) // replay is not set up; the message says what to add
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    [RestEndpoint(RestHttpMethod.Delete, "/admin/dead-letters/{sequence}", RestAuth.Required)]
    public async Task<IResult> Delete(HttpContext context, CancellationToken ct)
    {
        logger.LogWarning("Deleting dead letter {Sequence}", Sequence(context));
        return await queue.DeleteAsync(Sequence(context), ct) ? Results.NoContent() : Results.NotFound();
    }

    private static ulong Sequence(HttpContext context) =>
        ulong.TryParse(context.Request.RouteValues["sequence"] as string, out var sequence) ? sequence : 0;
}
```

To replay many, use `await queue.ReplayAllAsync(letter => letter.ErrorType == "System.TimeoutException", ct)`. Without a filter it replays everything that was there when it started, and stops at the first error.

A dead letter is removed only after the original stream has stored its replay. Replaying it again returns `false`.

### Why replay needs its own subject

Other consumers have already handled `orders.created`. If a replay went there, shipping would send the parcel again.

So the SDK publishes the replay on `replay.<stream>.<consumer>.<id>`, which only the failed consumer listens to. This is why the stream needs `replay.ORDERS.>`, and the consumer needs the filter `replay.ORDERS.billing.*`. Without them a replay sends nothing, and the error says what to add.

Your handler does not notice. It sees the original subject, payload and headers.

- Attempts start again at 1. If it fails again, it returns to the dead letters with `Replays` one higher.
- A replay arrives after newer messages. If order matters, compare a version or timestamp in the payload.
- If the message did succeed after all, the [inbox](./inbox.md) skips the replay.

## When storing fails

If a dead letter cannot be stored, the message is not given up on. The SDK logs `Critical`, or a warning if storing failed just before, and asks NATS to deliver it again after the last `RetryBackoff` (at least 5 seconds), or after 30 seconds without one. The handler then runs again. If the consumer has a `MaxDeliver` and it is used up, NATS does not deliver it again, so leave that at -1.

**These waiting messages count towards the consumer's `MaxAckPending`** (1000 by default). When that many wait, the consumer gets nothing new, healthy messages included. So repair the dead-letter stream soon.

## Alert on it

`nats_consumer_dead_letters` counts them, with the labels `consumer` and `fn`:

```yaml
- alert: NatsDeadLetters
  expr: sum by (consumer) (increase(nats_consumer_dead_letters_total[10m])) > 0
  annotations:
    summary: "{{ $labels.consumer }} gave up on messages. List them, fix the cause, replay."
```

Some setups store the counter without `_total`.

Also alert on the log `Could not store message`. The SDK's logger writes its level as `Fatal`.

## Runbook: a message landed in the DLQ, what now?

1. **Read it.** Call `GET /admin/dead-letters`, or run `nats stream get DLQ <sequence>`. Start with the error type and message.
2. **Find the log.** Search for `Dead-lettered message`. Its stack trace and [trace ID](./logging.md#following-one-request-across-services) show the rest.
3. **Decide which kind it is:**
   - *Something was down or missing:* wait for it, or repair it.
   - *A bug in the consumer:* fix and deploy it.
   - *A bad message:* fix the publisher. This one can never succeed, so go to step 6.
4. **Replay one**, and check that its work was done.
5. **Replay the rest**, then list again. A letter that is back, with a higher `Replays`, failed again: return to step 1.
6. **Delete** what can never succeed, and repair the data by hand if needed.

Finish before the stream's `--max-age`, or the dead letters are gone.

## Permissions

What the service's NATS user needs for the example above, on top of the rights to consume:

| To | Publish on |
| --- | --- |
| Store dead letters | `dlq.billing`, `$JS.API.STREAM.NAMES` |
| Replay | `replay.ORDERS.billing.*`, `$JS.API.STREAM.INFO.ORDERS`, `$JS.API.CONSUMER.INFO.ORDERS.billing` |
| List and remove | `$JS.API.STREAM.NAMES`, and `$JS.API.STREAM.INFO.DLQ`, `$JS.API.STREAM.MSG.GET.DLQ`, `$JS.API.STREAM.MSG.DELETE.DLQ` |

A replay skips the permissions of the original subject. Whoever may publish on `replay.>` can send messages to your consumers, so allow it only to admin tools and never to browsers.

## Privacy and retention

- **The full payload is stored.** Give the dead-letter stream the same access rules as the original stream.
- **Error messages can contain data too.** A JSON error quotes part of the payload. Do not put secrets in exception messages.
- **Choose `--max-age` with this in mind.** To erase one message sooner, run `nats stream rmm DLQ <sequence> -f`. The original, and any replay, are still in the original stream until its own limit.

## Troubleshooting

| You see | Do this |
| --- | --- |
| `Found no stream for dead-letter subject` at startup, or `Could not store message` with `No response received from the server` | Create the stream that captures the subject |
| `Could not store message` with `A task was canceled` | Allow the service to publish on the subject. Otherwise NATS was unreachable |
| `was not replayed: subject ... does not reach the consumer` | Add what the message names. See [above](#why-replay-needs-its-own-subject) |
| `No JetStream stream found that matches subject` when listing | The subject has a typing error, or the stream is missing |
| A failing message never becomes a dead letter | Set `MaxAttempts`. Look for an exception handler that naks |
| The consumer stands still | `nats consumer report ORDERS`: many `Ack Pending` means [storing fails](#when-storing-fails) |

## Limits

- A message close to the server's size limit may not fit with the added headers (under 2 KB). It is redelivered until you raise the limit or delete it.
- Two replays of one dead letter are stored once within the original stream's duplicate window (2 minutes by default). A crash in the middle of a replay can send it twice after that.
- Every instance must run `cloops.nats` 2.2 or later before you replay. Older ones leave the message for redelivery.
- A consumer without any filter also receives replays meant for others. This SDK acks and skips them. Clients in other languages do process them, so give those a filter.
- Do not map or transform `replay.>` in the stream or the NATS account.

More detail: [dead letters in `cloops.nats`](https://github.com/connectionloops/cloops.nats/blob/main/docs/DeadLetters.md).

---

[Back to documentation index](./README.md)
