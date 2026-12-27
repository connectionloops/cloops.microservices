# Roadmap

What we deferred, and when to build it. **None of these are in the SDK today.** Most should wait for their trigger. For each one, *Today* says what to do in the meantime.

**Size:** S = a file or two. M = a feature folder with integration tests. L = new infrastructure to run.

| Item | Value | Size | Build when |
|---|---|---|---|
| 1. Cron timezone | Medium | S | A night job must run at local time and you can't set `TZ`. Left out on purpose for now |
| 2. SQL deadlock retry | Medium | S | Now: hand-rolled more than once |
| 3. REST secret rotation, named keys | Medium | S | A second outside caller, or the first rotation |
| 4. HTTP retries (opt-in) | Medium | S | A read-only call fails on brief network errors |
| 5. Test harness | Medium | M | A third service writes its own NATS fakes |
| 6. REST binding, validation, ProblemDetails | Medium | M | A service has about five JSON endpoints |
| 7. Workflows (Temporal) | High, later | L | A process spans services and lasts hours or days |
| 8. Circuit breaker | Low | S | A slow dependency stalls unrelated work |
| 9. Cron run history | Low | M | Logs can't answer "did last night's job run?" |
| 10. OpenAPI | Low | S | Outside developers integrate |
| 11. Rate limiting | Low | S | One caller floods you and the ingress can't stop it |
| 12. NATS extras | Low | S each | A service needs one |
| 13. Analyzers | Low | M | The same mistake reaches production twice |
| 14. NimbusDb client | Unknown | M | NimbusDb is stable and a service is ready to switch |
| Leader election, multi-tenancy, REST versioning, source generators, config hot reload | Low | S to L | **Don't build** |

## Messaging

Durable NATS (JetStream) delivers **at least once**: a message can arrive twice (use the [inbox](./inbox.md)), and a handler can fail every time (use [dead letters](./dead-letters.md)). See [Reliable Messaging](./reliable-messaging.md).

### Sagas and workflows (Temporal)

**What:** a multi-step process that survives restarts and can wait for days. A "saga" also undoes earlier steps if a later one fails.

**Story:** onboarding a customer means creating an account, registering a phone number, waiting two days for approval, then starting billing. Today that becomes status columns and cron jobs looking for stuck rows. In Temporal it is one method that survives crashes.

**Where:** onboarding, approvals, refunds, month-end billing.

**Today:** a status column and a cron sweep. That is fine for two or three steps.

**Advice:** adopt Temporal; don't build an engine. It has an official .NET SDK. Self-hosting needs PostgreSQL, MySQL or Cassandra. **SQL Server is not supported.**

## Resilience

This means staying up when something you depend on is slow or down.

### HTTP retries with backoff

**What:** try again after a short, growing, slightly random wait.

**Story:** a contact lookup fails while the other side restarts. A second try works.

**Where:** reads, and writes the provider deduplicates.

**Today:** in a durable consumer, let NATS redeliver. **Don't also retry in HTTP:** 3 tries × 5 deliveries is 15 calls. And a "send message" call that timed out may have worked, so a retry can send it twice.

**Build:** opt-in per client. Microsoft.Extensions.Http.Resilience does the work, but retries POSTs unless told not to:

```csharp
services.AddHttpClient("contacts")
    .AddStandardResilienceHandler(o => o.Retry.DisableForUnsafeHttpMethods());
```

### Circuit breaker

**What:** after many failures, stop calling for a while and fail at once.

**Story:** an accounting API is down. Every call waits 10 seconds, workers fill up, and unrelated work stalls. A breaker fails those calls instantly and retests the API later.

**Where:** busy calls to one unreliable provider. Microsoft's default needs 100 calls in 30 seconds, so a quiet service never triggers it.

**Today:** short timeouts solve most of this. The handler above includes a breaker. Use one per provider or account, or one customer's bad credentials can block everyone.

### SQL transient retries

**What:** rerun database work that failed for a temporary reason.

**Story:** two handlers update the same rows in opposite order. The database kills one: a deadlock. Running it again works.

**Where:** busy tables updated by several consumers.

**Why retrying writes is risky:** a deadlock is safe to retry, because the whole transaction was rolled back. A connection lost during commit is not, because the commit may have succeeded. Rerun "add 500 to the balance" and you add 1,000.

**Today:** in a durable consumer, let NATS redeliver. Elsewhere, rerun the *whole* transaction, only on deadlock (SQL Server 1205, Postgres `40P01`). Don't publish or call HTTP inside it. An SDK helper should do only this.

### Leader election

**What:** pick one pod to do a job, and another if it dies.

**Story:** three pods run the nightly cleanup, and only one should.

**Today:** hold a [distributed lock](./distributed-locks.md) while working. **That is leader election**, so there is nothing to build. Keep the work safe to repeat: a paused pod can briefly believe it still leads.

## REST

REST is for outsiders who can't speak NATS: webhooks, phone systems, partner tools.

- **Binding and validation:** turn JSON into a typed object and reject bad input. *Story:* a partner omits `phone` and gets a 500 instead of a clear 400. *Today:* `ReadFromJsonAsync` and manual checks. *Build:* reuse ASP.NET Core's validation (.NET 10+).
- **ProblemDetails:** a standard JSON error format. *Story:* a partner writes one error parser, not three. *Today:* return `Results.Problem(...)`.
- **OpenAPI:** a generated description of your endpoints. *Story:* a partner generates a client instead of emailing questions. *Today:* a Markdown page. It needs typed binding first.
- **Versioning:** old and new contracts side by side. *Story:* you rename a field and a partner breaks. *Today:* `/v1/` in the path is enough.
- **Rate limiting:** a cap on calls per caller. *Story:* a partner's broken loop sends 500 requests a second. *Today:* limit at the ingress. ASP.NET Core's limiter counts per pod.

### REST auth without an auth system

NATS JWTs decide who may use which subject. REST callers have only one shared secret. Two small additions would help. The settings below are proposals and don't exist yet:

1. **Two active secrets.** *Story:* you rotate the secret and every partner breaks. If the old one keeps working for a while, nobody does.
2. **Named keys.** One key per caller. Logs say *who* called, and you can revoke one leaked key.

```text
REST_API_SECRET=new      REST_API_SECRET_PREVIOUS=old
REST_API_KEYS=phone-system:key1,partner-a:key2
```

*Today:* one `REST_API_SECRET`, or `RestAuth.Public` with your own check. Don't add roles or scopes: a caller who needs fine-grained permissions should get NATS credentials.

## Platform and tooling

- **Cron timezone:** jobs use the pod's local time. *Story:* a 02:30 cleanup runs at 08:00 in India because the container is on UTC. *Today:* set `TZ` on the container. *Build:* an optional timezone argument.
- **Cron persistence and history:** a record of each run, with catch-up. *Story:* a deploy at 02:30 skips the billing run unnoticed. *Today:* run often and process "everything not done yet".
- **Test harness:** test handlers with realistic delivery. *Story:* hand-written fakes never redeliver, so duplicate bugs slip through. *Today:* mock `ICloopsNatsClient` for logic; use a NATS container for delivery. *Build:* helpers for that container, not a fake JetStream.
- **Analyzers:** compiler warnings for SDK misuse. *Story:* a lock key containing `:` compiles, then fails at runtime. *Today:* [`NatsKvKey.Validate`](./distributed-locks.md#lock-key-rules).
- **Source generators:** generated code instead of startup reflection. *Story:* pods start slightly faster. Not worth it unless you need Native AOT.
- **Multi-tenancy:** keeping customers' data apart. *Story:* a request on tenant A's subject carries tenant B's ID. *Today:* put the tenant in the subject, restrict it by JWT, and reject mismatched payloads. Rules differ per product, so no framework fits.
- **Config hot reload:** changing settings without a restart. *Story:* you must stop a job during an incident. *Today:* a [feature flag](./feature-flags.md), or a rolling restart.
- **NimbusDb:** a separate database, backed by object storage. *Story:* a messaging service archives old messages and looks them up by ID. *Today:* use [MinIO](./min-io.md) behind an interface you can swap.
- **NATS extras:** *delayed messages* (server 2.12+) for "remind me in an hour"; *pinned consumers* (2.11+) for one active pod with failover; *batch publish* (2.12+) to store several events together or not at all. *Today:* a cron sweep, a lock and the [outbox](./outbox.md).

## References

- [HTTP resilience](https://learn.microsoft.com/en-us/dotnet/core/resilience/http-resilience)
- [Retries and commit failures](https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency)
- [Minimal API validation](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis)
- [NATS 2.11](https://nats.io/blog/nats-server-2.11-release/)
- [NATS 2.12](https://nats.io/blog/nats-server-2.12-release/)
- [Temporal databases](https://docs.temporal.io/temporal-service/persistence)
- [Temporal .NET SDK](https://github.com/temporalio/sdk-dotnet)

---

[Back to documentation index](./README.md)
