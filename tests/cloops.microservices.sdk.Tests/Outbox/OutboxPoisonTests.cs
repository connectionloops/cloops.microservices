using CLOOPS.microservices;
using cloops.microservices.sdk.Tests.Observability;
using NATS.Client.JetStream.Models;
using Xunit;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>Events that NATS does not accept must neither block the others nor disappear.</summary>
public class OutboxPoisonTests
{
    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task RefusedEvents_StayWithTheirError_WhileOthersPass(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        var answered = $"{harness.Prefix}.answered";
        await using var ordinary = await harness.Nats.Connection.SubscribeCoreAsync<string>(answered);
        var answering = Task.Run(async () =>
        {
            await foreach (var message in ordinary.Msgs.ReadAllAsync())
            {
                await message.ReplyAsync(new { ok = true });
            }
        });
        await harness.EnqueueAsync("no stream", $"{harness.Prefix}.nowhere");
        await harness.EnqueueAsync(new string('x', 200_000)); // over the stream's limit
        await harness.EnqueueAsync(new string('x', 2_000_000)); // over the server's limit
        await harness.EnqueueAsync("answered, but not by a stream", answered);
        await harness.EnqueueAsync("good");

        Assert.Equal(OutboxPass.MoreDue, await harness.Sender().SendBatchAsync(default));

        Assert.Equal("good", (await harness.ReceiveAsync<string>(1)).Single().Data);
        Assert.Equal(1, await harness.StoredAsync());
        Assert.Equal(4, await harness.WaitingAsync("attempts = 1 AND last_error <> ''"));
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task RefusedEventsAhead_DoNotHoldUpAGoodOne_AndAreSentOnceAStreamExists(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        var nowhere = $"{harness.Prefix}.nowhere";
        await harness.EnqueueAsync(harness.Outbox, Enumerable.Range(0, OutboxSender.BatchSize), nowhere);
        await harness.EnqueueAsync("behind them");
        var sender = harness.Sender();

        Assert.Equal(OutboxPass.MoreDue, await sender.SendBatchAsync(default)); // no pause, no second try before the others
        Assert.Equal(OutboxSender.BatchSize, await harness.WaitingAsync("attempts = 1"));
        await sender.SendBatchAsync(default);
        Assert.Equal("behind them", (await harness.ReceiveAsync<string>(1)).Single().Data);

        await harness.Nats.JsContext.UpdateStreamAsync(new StreamConfig(harness.Prefix, [harness.Subject, nowhere])
        {
            Storage = StreamConfigStorage.Memory,
            MaxMsgSize = 100_000,
        });
        await harness.MakeRetriesDueAsync();
        Assert.Equal(OutboxPass.MoreDue, await sender.SendBatchAsync(default));
        Assert.Equal(0, await harness.WaitingAsync());
        Assert.Equal(OutboxSender.BatchSize + 1, await harness.StoredAsync());
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task StreamThatIsBrieflySilent_ChangesNothing_ButCannotStopTheOutboxForLong(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        // A stream without acks looks like one that is electing a leader: it exists, and does not answer.
        await harness.Nats.JsContext.UpdateStreamAsync(new StreamConfig(harness.Prefix, [harness.Subject]) { Storage = StreamConfigStorage.Memory, NoAck = true });
        await harness.EnqueueAsync(harness.Outbox, [1, 2, 3]);

        Assert.Equal(OutboxPass.NoAnswer, await harness.Sender().SendBatchAsync(default));
        Assert.Equal(3, await harness.WaitingAsync("attempts = 0 AND due_at < '19710101'"));

        var impatient = harness.Sender(maxHold: TimeSpan.Zero);
        Assert.Equal(OutboxPass.NoAnswer, await impatient.SendBatchAsync(default));
        Assert.Equal(OutboxPass.MoreDue, await impatient.SendBatchAsync(default));
        Assert.Equal(3, await harness.WaitingAsync("attempts = 1 AND due_at > '19710101'"));
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task RetryDelay_DoublesUpToFiveMinutes(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        await harness.EnqueueAsync("no stream", $"{harness.Prefix}.nowhere");
        var delay = server == Server.SqlServer
            ? "SELECT DATEDIFF(second, SYSUTCDATETIME(), due_at) FROM cloops_outbox"
            : "SELECT extract(epoch FROM due_at - now()) FROM cloops_outbox";
        var delays = new List<double>();

        foreach (var attempts in new[] { 0, 2, 3, 7, 8, 1000 })
        {
            await harness.MakeRetriesDueAsync();
            await harness.Db.ExecuteNonQueryAsync($"UPDATE cloops_outbox SET attempts = {attempts}");
            await harness.Sender().SendBatchAsync(default);
            delays.Add(await harness.Db.ExecuteScalarAsync<double>(delay));
        }

        Assert.All(delays.Zip([1d, 4, 8, 128, 300, 300]), pair => Assert.InRange(pair.First, pair.Second - 3, pair.Second + 1));
    }
}
