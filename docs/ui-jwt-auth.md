# Decentralized JWT Auth for UI

A browser can talk to NATS directly. Your app checks who the user is, then hands the browser short-lived NATS credentials that list the exact subjects it may use. The NATS server enforces them on every message.

```text
browser ──(1) your session──▶ your REST endpoint ──(2) checks the user, mints creds──▶ browser ──(3) wss + creds──▶ NATS
```

The SDK registers `INatsTokenMintingService`. Login, sessions and deciding who may do what stay in your app. The SDK has no mint endpoint on purpose: an open one gives anyone your NATS account.

## Configuration

| Variable                    | Description                                                              |
| --------------------------- | ------------------------------------------------------------------------ |
| `NATS_ACCOUNT_SIGNING_SEED` | Seed of an account **signing key**. Secret. Starts with `SA`             |
| `NATS_ACCOUNT_PUBLIC_KEY`   | Public key of the **main** account, not of the signing key. Starts with `A` |

Set both and `INatsTokenMintingService` can be injected. Otherwise it is not registered. If only one is set (blank counts as not set), the app still starts and logs one warning naming the missing one.

[Where to find the two keys](./config.md#minting-nats-credentials). When it is on, the startup log says `Configured NATS token minting`. The values are not checked at startup: a wrong seed throws at the first mint.

## Mint: your endpoint

`ISessionService` is yours: a session cookie, an OIDC token, whatever the app already uses. The endpoint is `RestAuth.Public` because `RestAuth.Required` expects a shared secret, which a browser cannot keep.

```csharp
using System.Text.RegularExpressions;
using CLOOPS.microservices;
using CLOOPS.NATS;
using CLOOPS.NATS.Messages;
using Microsoft.AspNetCore.Http;
using YourApp.Services;

namespace YourApp.Rest;

public partial class NatsCredsEndpoints(ISessionService sessions, INatsTokenMintingService minting)
{
    private const long ExpiryMs = 5 * 60 * 1000;

    [RestEndpoint(RestHttpMethod.Post, "/nats-creds", RestAuth.Public)]
    public async Task<IResult> Mint(HttpContext http, CancellationToken ct)
    {
        // Your own authentication: session cookie, OIDC token, whatever the app already uses.
        var userId = await sessions.GetUserIdAsync(http, ct);
        if (userId is null || !SubjectToken().IsMatch(userId))
        {
            return Results.Unauthorized();
        }

        var creds = minting.MintNatsUserCreds(new NatsCredsRequest
        {
            userName = userId,
            allowPubs = [$"orders.ui.{userId}.get", $"orders.ui.{userId}.create"],
            allowSubs = [$"_INBOX_{userId}.>", $"orders.evt.{userId}.>"],
            expMs = ExpiryMs
        });

        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(new { userId, creds, expiresInMs = ExpiryMs });
    }

    // A dot or wildcard in the id would widen the grant, so refuse it instead of cleaning it up.
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex SubjectToken();
}
```

`MintNatsUserCreds` returns the text of a NATS `.creds` file. It signs locally and does not contact the server. `NatsCredsRequest` has these properties:

| Property | Default | Meaning |
| --- | --- | --- |
| `userName` | `no-user` | Name of the user, shown in the NATS server's logs |
| `allowPubs`, `allowSubs` | Empty, which means **everything** | Subjects the user may publish or subscribe to |
| `denyPubs`, `denySubs` | Empty | Subjects refused, even if allowed above |
| `expMs` | `300000` (5 minutes) | Lifetime in milliseconds |

The consumer listens on `orders.ui.*.get` and takes the user from the **subject**, which NATS checked. A user id in the payload is only a claim.

## Check the reply subject: your consumers

NATS checks the subject a browser publishes to, but **not the reply subject it attaches**. Alice can publish to `orders.ui.alice.get` with the reply subject `orders.ui.bob.create`. Your service then "replies" there with its own rights, and Bob appears to have created an order.

So accept a request only if its reply subject is in the caller's own inbox. An interceptor does it for every core NATS consumer, before validation and handlers run. It cannot protect subjects a stream captures; see [below](#keep-browser-subjects-out-of-streams).

```csharp
using CLOOPS.NATS;

namespace YourApp.Hooks;

public sealed class UiReplyInterceptor : INatsConsumerInterceptor
{
    private const string UiPrefix = "orders.ui.";

    public ValueTask<NatsConsumerInterceptorResult> InterceptAsync(
        NatsConsumerInterceptorContext context, CancellationToken ct = default)
    {
        // A JetStream message carries the consumer's ack subject here, not the caller's reply subject.
        return ValueTask.FromResult(context.IsJetStream || IsSafe(context.Subject, context.ReplyTo)
            ? NatsConsumerInterceptorResult.Continue()
            // No reply payload here: it would go to the very subject we do not trust.
            : NatsConsumerInterceptorResult.Reject("Reply subject is not the caller's own inbox"));
    }

    private static bool IsSafe(string subject, string? replyTo)
    {
        if (string.IsNullOrEmpty(replyTo) || !subject.StartsWith(UiPrefix, StringComparison.Ordinal))
        {
            return true;
        }

        var userId = subject.Split('.')[2];
        return replyTo.StartsWith($"_INBOX_{userId}.", StringComparison.Ordinal);
    }
}
```

Register it in `Program.cs` before any other [interceptor](./consumer-hooks.md#registering), because the others may send a reply when they reject:

```csharp
app.builder.Services.AddNatsConsumerInterceptor<UiReplyInterceptor>();
```

Also deny the service itself publish rights on `orders.ui.>` and on admin subjects, in its own NATS user. This is a second layer, not a replacement: the service must still publish to `orders.evt.*`, so only the interceptor protects those.

### Keep browser subjects out of streams

Never let a JetStream stream that acks capture a subject a browser may publish to. When a stream stores a message, the NATS **server itself** sends the ack to the reply subject the browser chose, so no interceptor, consumer or service permission can stop it. Alice publishes to `orders.ui.alice.create` with the reply subject `orders.ui.bob.get`, and your handler runs as Bob.

- **Preferred:** receive the browser's message over core NATS, check it, then let your service publish to the stream on another subject, such as `orders.work.create`.
- **Otherwise:** set `NoAck = true` on the stream. The server then sends no ack, so publishers cannot tell whether a message was stored. Never enable `AllowMsgSchedules` on such a stream: it lets the publisher name another subject in a header, and the server then publishes the message there.

Check wildcards too: a stream on `orders.>` captures `orders.ui.*` just the same.

## Connect: the browser

`bun add @nats-io/nats-core`. The older `nats.ws` package is deprecated.

```ts
import { credsAuthenticator, wsconnect } from "@nats-io/nats-core";

type Session = { userId: string; creds: string; expiresInMs: number };

const mint = () => fetch("/nats-creds", { method: "POST" });

export async function connectNats(servers: string) {
  const first = await mint();
  if (!first.ok) throw new Error(`Could not get NATS credentials: ${first.status}`);
  let session: Session = await first.json();

  const nc = await wsconnect({
    servers, // wss://...
    inboxPrefix: `_INBOX_${session.userId}`,
    authenticator: credsAuthenticator(() => new TextEncoder().encode(session.creds)),
    // Creds can expire while the laptop sleeps or /nats-creds is down. Keep trying until new ones arrive.
    ignoreAuthErrorAbort: true,
    maxReconnectAttempts: -1,
  });

  // NATS disconnects expired creds. The client then reconnects by itself with the newest ones.
  const refresh = async () => {
    const res = await mint();
    if (res.status === 401) await nc.close(); // signed out
    else if (res.ok) session = await res.json();
  };
  const timer = setInterval(() => refresh().catch(() => {}), session.expiresInMs / 3);
  nc.closed().finally(() => clearInterval(timer));
  return nc;
}
```

A failed refresh is retried on the next tick, and the connection comes back when one succeeds. Events published while disconnected are missed, so reload state after a reconnect. Serve `/nats-creds` from the same origin as the UI: the SDK's REST server sends no CORS headers.

## Security rules

1. **Never take subjects from the client.** Build them on the server from the authenticated user. An endpoint that signs the `allowPubs` it is sent gives the whole account to anyone who can call it.
2. **Never leave `allowPubs` or `allowSubs` empty.** NATS reads an empty allow list as *everything*. For a browser that should publish nothing, set `denyPubs = [">"]`. Do the same with `denySubs`.
3. **Grant exact subjects.** Put the user or tenant id in the subject, and validate the id before building a subject with it. Avoid `>` outside the user's own prefix.
4. **Give each user a private inbox.** Allow `_INBOX_{userId}.>` and set the same `inboxPrefix` in the browser. With the shared `_INBOX.>`, any user can read every other user's replies. Requests do not need publish rights on an inbox.
5. **Check the reply subject before replying.** NATS does not. Use the [interceptor above](#check-the-reply-subject-your-consumers), and [keep browser subjects out of streams](#keep-browser-subjects-out-of-streams) that ack, wildcard streams included.
6. **Expire in minutes.** A minted credential works until it expires, even after logout. `expMs` is in **milliseconds**; use whole seconds, since fractions are cut off.
7. **Guard the seed.** It can mint any user in the account. Keep it in Doppler, only for the service that mints. Never log it, return it, or put it in a `NEXT_PUBLIC_` variable. Use a signing key, so you can rotate it without replacing the account.
8. **Treat creds as a password.** HTTPS and `wss://` only, `Cache-Control: no-store`, no logging. Keep them in memory, not in `localStorage` or a URL.

Test the grant, too: subscribe to another user's subject and expect a permissions violation. A timeout proves nothing.

## Troubleshooting

| Symptom | Cause and fix |
| --- | --- |
| `Unable to resolve service for type 'CLOOPS.NATS.INatsTokenMintingService'` | One or both variables are missing. The startup log names the missing one if you set only one |
| Minting throws `Invalid base32 character` or `Invalid CRC` | `NATS_ACCOUNT_SIGNING_SEED` is not a complete seed. Copy it again, from `SA` to the end |
| The browser gets an authorization error with fresh creds | `NATS_ACCOUNT_PUBLIC_KEY` is the signing key instead of the main account; or the signing key was not added to the account on the server |
| A request from the browser times out | `inboxPrefix` does not match `allowSubs`; or the interceptor rejected it, which logs a warning in your service |
| A subscription gets nothing | The subject is not in `allowSubs`. The browser's connection status reports the permissions violation |

[Back to documentation index](./README.md)
