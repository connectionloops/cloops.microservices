using System.Diagnostics;
using CLOOPS.NATS;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;
using NATS.Client.JetStream;
using OpenTelemetry;

namespace CLOOPS.microservices;

/// <summary>How one <see cref="OutboxSender.SendBatchAsync"/> went.</summary>
internal enum OutboxPass
{
    /// <summary>Nothing more to send now.</summary>
    CaughtUp,

    /// <summary>Some events were sent and others are due.</summary>
    MoreDue,

    /// <summary>NATS is unreachable or does not answer for now. The events keep their place.</summary>
    NoAnswer,

    /// <summary>Another pod is sending.</summary>
    Busy,
}

/// <summary>Publishes one batch of outbox events and removes those a stream has stored.</summary>
internal sealed class OutboxSender(
    IDB db, OutboxSql sql, ICloopsNatsClient nats, ActivitySource source, OutboxMetrics metrics, ILogger logger)
{
    // Bounds memory to 100 payloads, and stays far below the 5,000 locks at which SQL Server locks the whole table.
    internal const int BatchSize = 100;

    // The client waits up to 5 seconds for each ack, counted from its send.
    private static readonly TimeSpan sendTimeout = TimeSpan.FromSeconds(10);

    private long? silentSince;

    /// <summary>How long a batch without any answer keeps its place. A stream that elects a new leader is silent for seconds.</summary>
    internal TimeSpan MaxHold { get; init; } = TimeSpan.FromSeconds(10);

    /// <remarks>
    /// The transaction is the lock that makes this pod the only sender, on any pod count and even if the pod dies. It
    /// locks no rows while it waits for NATS. If it is lost after the publish, the events stay and are published again.
    /// </remarks>
    internal async Task<OutboxPass> SendBatchAsync(CancellationToken cancellationToken)
    {
        if (!BaseUtil.IsNatsConnected(nats))
        {
            silentSince = null;
            return OutboxPass.NoAnswer;
        }

        await using var transaction = await db.BeginTransactionAsync(cancellationToken);
        if (!await transaction.ExecuteScalarAsync<bool>(sql.TryLock, cancellationToken: cancellationToken))
        {
            return OutboxPass.Busy;
        }

        var events = await transaction
            .ExecuteReadAsync<OutboxEvent>(sql.Read, DB.pars(("@count", BatchSize)), cancellationToken: cancellationToken)
            .ToListAsync(cancellationToken);
        if (events.Count == 0)
        {
            return OutboxPass.CaughtUp;
        }

        // Not cancelled by shutdown from here on: an event sent but not removed is sent twice.
        await PublishAsync(events);
        var hold = await ShouldHoldAsync(events);
        var failed = await SettleAsync(transaction, hold ? events.FindAll(item => !item.Unanswered) : events);
        return hold ? OutboxPass.NoAnswer
            : failed > 0 || events.Count == BatchSize ? OutboxPass.MoreDue
            : OutboxPass.CaughtUp;
    }

    /// <summary>
    /// Tells a stream that is briefly silent, where deferring would let new events overtake the whole backlog, from
    /// events that no stream wants, which must not stop the others.
    /// </summary>
    private async Task<bool> ShouldHoldAsync(List<OutboxEvent> events)
    {
        if (events.Exists(item => item.Error is null) || events.Find(item => item.Unanswered) is not { } silent)
        {
            silentSince = null;
            return false;
        }

        if ((silentSince is { } since && Stopwatch.GetElapsedTime(since) >= MaxHold) || !await MayHaveStreamAsync(silent.Subject))
        {
            return false;
        }

        silentSince ??= Stopwatch.GetTimestamp();
        logger.LogWarning("⚠️ No answer from the stream of {Subject}: {Error}. The outbox waits for it for up to {MaxHold}",
            silent.Subject, silent.Error, MaxHold);
        return true;
    }

    private async Task<bool> MayHaveStreamAsync(string subject)
    {
        try
        {
            return await nats.JsContext.ListStreamNamesAsync(subject).AnyAsync();
        }
        catch (Exception)
        {
            return true; // JetStream itself does not answer
        }
    }

    /// <summary>Sends every event in order without waiting in between, then collects the acks.</summary>
    private async Task PublishAsync(List<OutboxEvent> events)
    {
        using var visible = SuppressInstrumentationScope.Begin(false); // the dispatcher hides its polling, not this
        using var deadline = new CancellationTokenSource(sendTimeout);
        var acks = new List<(OutboxEvent Event, NatsJSPublishConcurrentFuture Ack)>(events.Count);
        foreach (var item in events)
        {
            try
            {
                acks.Add((item, await SendAsync(item, deadline.Token)));
            }
            catch (Exception ex)
            {
                Fail(item, ex);
            }
        }

        foreach (var (item, ack) in acks)
        {
            await CollectAsync(item, ack);
        }
    }

    private async Task<NatsJSPublishConcurrentFuture> SendAsync(OutboxEvent item, CancellationToken cancellationToken)
    {
        // The NATS client writes the current activity into the headers, so the consumer joins the enqueuer's trace.
        ActivityContext.TryParse(item.Traceparent, null, out var enqueuer);
        using var activity = source.StartActivity("outbox publish", ActivityKind.Internal, enqueuer);
        return await nats.JsContext.PublishConcurrentAsync(
            item.Subject, item.Payload, NatsRawSerializer<byte[]>.Default,
            new NatsJSPubOpts { MsgId = item.MessageId.ToString() }, cancellationToken: cancellationToken);
    }

    private static async Task CollectAsync(OutboxEvent item, NatsJSPublishConcurrentFuture pending)
    {
        try
        {
            await using var _ = pending; // inside the try, because disposing throws the send error again
            var ack = await pending.GetResponseAsync();
            // A duplicate is a success. An ack without a stream is a reply from some ordinary subscriber.
            item.Error = ack.Error?.Description ?? (string.IsNullOrEmpty(ack.Stream) ? "The reply did not come from a stream" : null);
        }
        catch (Exception ex)
        {
            Fail(item, ex);
        }
    }

    private static void Fail(OutboxEvent item, Exception ex)
    {
        item.Error = ex.Message;
        item.Unanswered = ex is not NatsPayloadTooLargeException;
    }

    /// <summary>Removes the stored events, schedules the others for a retry, and returns how many failed.</summary>
    private async Task<int> SettleAsync(IDBTransaction transaction, List<OutboxEvent> events)
    {
        var failed = 0;
        foreach (var group in events.GroupBy(item => item.Error))
        {
            var ids = ("@ids", (object?)$"[{string.Join(',', group.Select(item => item.Id))}]");
            if (group.Key is null)
            {
                await transaction.ExecuteNonQueryAsync(sql.Delete, DB.pars(ids));
                continue;
            }

            failed += group.Count();
            await transaction.ExecuteNonQueryAsync(sql.Defer, DB.pars(ids, ("@error", group.Key[..Math.Min(group.Key.Length, 1000)])));
            logger.LogError("❌ {Count} outbox event(s) not accepted, will retry. First: {MessageId} on {Subject}: {Error}",
                group.Count(), group.First().MessageId, group.First().Subject, group.Key);
        }

        await transaction.CommitAsync();
        metrics.Published.Add(events.Count - failed);
        metrics.Failures.Add(failed);
        return failed;
    }
}
