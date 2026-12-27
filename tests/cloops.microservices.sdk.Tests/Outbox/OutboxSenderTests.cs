using CLOOPS.microservices;
using cloops.microservices.sdk.Tests.Observability;
using Xunit;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>What one pass of the dispatcher guarantees, against real databases and a real NATS server.</summary>
public class OutboxSenderTests
{
    public sealed record Order(long Id, string Name, DateTime At, string? Note);

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task CommittedEvent_IsPublishedExactlyAsTheClientWould_AndRemoved(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        var order = new Order(long.MaxValue, "é \"quoted\"", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), null);
        await harness.Nats.JsContext.PublishAsync(harness.Subject, order);

        await harness.EnqueueAsync(order);
        Assert.Equal(OutboxPass.CaughtUp, await harness.Sender().SendBatchAsync(default));

        var messages = await harness.ReceiveAsync<byte[]>(2);
        Assert.Equal(messages[0].Data, messages[1].Data);
        Assert.True(Guid.TryParse(messages[1].Headers!["Nats-Msg-Id"].ToString(), out _));
        Assert.Equal(0, await harness.WaitingAsync());
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task RolledBackEvent_IsNeverPublished(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        await Assert.ThrowsAsync<TimeoutException>(() => harness.Db.RunInTransaction<bool>(async transaction =>
        {
            await harness.Outbox.EnqueueAsync(transaction, harness.Subject, "never");
            throw new TimeoutException("the work failed");
        }));

        Assert.Equal(OutboxPass.CaughtUp, await harness.Sender().SendBatchAsync(default));

        Assert.Equal(0, await harness.StoredAsync());
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task CrashBetweenPublishAndDelete_PublishesAgainWithTheSameId(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        await harness.EnqueueAsync("once");
        var dying = new InterceptedDb(harness.Db, sql => sql.Contains("DELETE") ? throw new IOException("the pod died") : Task.CompletedTask);

        await Assert.ThrowsAsync<IOException>(() => harness.Sender(dying).SendBatchAsync(default));
        Assert.Equal(1, await harness.StoredAsync());
        Assert.Equal(1, await harness.WaitingAsync());

        Assert.Equal(OutboxPass.CaughtUp, await harness.Sender().SendBatchAsync(default));
        Assert.Equal(1, await harness.StoredAsync()); // the stream recognised the ID
        Assert.Equal(0, await harness.WaitingAsync());
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task UncommittedEvent_DoesNotHoldUpLaterOnes_AndIsNotSkippedForGood(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        await using var slow = await harness.Db.BeginTransactionAsync();
        await harness.Outbox.EnqueueAsync(slow, harness.Subject, "first saved, last committed");
        await harness.EnqueueAsync("fast");

        await harness.Sender().SendBatchAsync(default).WaitAsync(TestDatabase.Patience);
        Assert.Equal(1, await harness.StoredAsync());

        await slow.CommitAsync();
        await harness.Sender().SendBatchAsync(default);
        Assert.Equal(["fast", "first saved, last committed"], (await harness.ReceiveAsync<string>(2)).Select(m => m.Data));
    }

    [NatsServerTheory]
    [OnSqlServer]
    public async Task UncommittedEvent_IsAlsoSkippedUnderReadCommittedSnapshot(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        await harness.Db.ExecuteNonQueryAsync("ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE");
        await using var slow = await harness.Db.BeginTransactionAsync();
        await harness.Outbox.EnqueueAsync(slow, harness.Subject, "slow");
        await harness.EnqueueAsync("fast");

        await harness.Sender().SendBatchAsync(default).WaitAsync(TestDatabase.Patience);

        Assert.Equal("fast", (await harness.ReceiveAsync<string>(1)).Single().Data);
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task WaitingForNats_LocksNoRows_AndKeepsOtherPodsOut(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        await harness.EnqueueAsync("sending");
        var published = new TaskCompletionSource();
        var proceed = new TaskCompletionSource();
        var paused = new InterceptedDb(harness.Db, async sql =>
        {
            if (sql.Contains("DELETE"))
            {
                published.SetResult();
                await proceed.Task;
            }
        });

        var sending = harness.Sender(paused).SendBatchAsync(default);
        await published.Task.WaitAsync(TestDatabase.Patience);

        await harness.EnqueueAsync("the app goes on");
        Assert.Equal(1, await harness.Db.ExecuteNonQueryAsync("UPDATE cloops_outbox SET attempts = 0 WHERE id = 1").WaitAsync(TestDatabase.Patience));
        Assert.Equal(OutboxPass.Busy, await harness.Sender().SendBatchAsync(default));

        proceed.SetResult();
        await sending;
        Assert.Equal(1, await harness.WaitingAsync()); // the one saved meanwhile was not deleted unsent
    }
}
