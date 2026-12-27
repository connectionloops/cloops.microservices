using CLOOPS.microservices;
using cloops.microservices.sdk.Tests.Observability;
using Xunit;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>The background service: when it sends, and what it survives.</summary>
public class OutboxDispatcherTests
{
    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Commit_WakesThisPodsDispatcher_WithoutPolling(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        using var dispatcher = harness.Dispatcher(poll: Timeout.InfiniteTimeSpan);
        await dispatcher.StartAsync(default);

        for (var i = 1; i <= 3; i++)
        {
            await harness.EnqueueAsync(i);
            Assert.Equal(i, (await harness.ReceiveAsync<int>(i)).Last().Data);
        }
        await dispatcher.StopAsync(default);
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task EventOfAPodThatDied_IsFoundByPolling(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        using var dispatcher = harness.Dispatcher(poll: TimeSpan.FromMilliseconds(100));
        await dispatcher.StartAsync(default);

        await harness.EnqueueAsync(new CLOOPS.microservices.Outbox(harness.Nats), ["from another pod"]);

        Assert.Equal("from another pod", (await harness.ReceiveAsync<string>(1)).Single().Data);
        await dispatcher.StopAsync(default);
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task TwoDispatchers_SendEveryEventOnce_AndInOrder(Server server)
    {
        const int count = 2_000;
        await using var harness = await OutboxHarness.StartAsync(server);
        var secondNats = harness.Own(await OutboxHarness.ConnectAsync(NatsServer.Url!));
        await harness.EnqueueAsync(harness.Outbox, Enumerable.Range(1, count));
        using var sends = new SentCounter();
        using var one = harness.Dispatcher(poll: TimeSpan.FromMilliseconds(50), metrics: sends.Metrics);
        using var two = harness.Dispatcher(nats: secondNats, poll: TimeSpan.FromMilliseconds(50), metrics: sends.Metrics);

        await Task.WhenAll(one.StartAsync(default), two.StartAsync(default));

        Assert.Equal(Enumerable.Range(1, count), (await harness.ReceiveAsync<int>(count)).Select(m => m.Data));
        await Task.WhenAll(one.StopAsync(default), two.StopAsync(default));
        Assert.Equal(count, sends.Published); // the stream would hide a second send, this does not
        Assert.Equal(0, await harness.WaitingAsync());
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task EventsSavedAfterAnEarlierCommit_KeepTheirOrder_AmongParallelWriters(Server server)
    {
        const int writers = 8, each = 100;
        await using var harness = await OutboxHarness.StartAsync(server);
        using var dispatcher = harness.Dispatcher();
        await dispatcher.StartAsync(default);

        await Task.WhenAll(Enumerable.Range(0, writers).Select(writer => Task.Run(async () =>
        {
            for (var i = 0; i < each; i++) await harness.EnqueueAsync(writer * 1000 + i);
        })));

        var received = (await harness.ReceiveAsync<int>(writers * each)).Select(m => m.Data);
        Assert.All(received.GroupBy(n => n / 1000), writer => Assert.Equal(Enumerable.Range(writer.Key * 1000, each), writer));
        await dispatcher.StopAsync(default);
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task NatsOutage_KeepsEvents_AndSendsThemInOrderAfterwards(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        using var proxy = new TcpProxy(NatsServer.Url!);
        var nats = harness.Own(await OutboxHarness.ConnectAsync(proxy.Url));
        using var dispatcher = harness.Dispatcher(nats: nats);
        await dispatcher.StartAsync(default);
        await harness.EnqueueAsync(1);
        await harness.ReceiveAsync<int>(1);

        proxy.Cut();
        await Eventually.True(() => !BaseUtil.IsNatsConnected(nats));
        await harness.EnqueueAsync(harness.Outbox, Enumerable.Range(2, 150));
        Assert.Equal(150, await harness.WaitingAsync("attempts = 0"));
        proxy.Restore();

        Assert.Equal(Enumerable.Range(1, 151), (await harness.ReceiveAsync<int>(151)).Select(m => m.Data));
        await dispatcher.StopAsync(default);
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task DatabaseFailure_IsRetried(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        var failures = 1;
        var flaky = new InterceptedDb(harness.Db, _ => Interlocked.Decrement(ref failures) >= 0 ? throw new IOException("database down") : Task.CompletedTask);
        await harness.EnqueueAsync("patient");
        using var dispatcher = harness.Dispatcher(flaky);

        await dispatcher.StartAsync(default);

        Assert.Equal("patient", (await harness.ReceiveAsync<string>(1)).Single().Data);
        await dispatcher.StopAsync(default);
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ShutdownMidBatch_FinishesTheBatch(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        await harness.EnqueueAsync(harness.Outbox, Enumerable.Range(1, 10));
        var published = new TaskCompletionSource();
        var proceed = new TaskCompletionSource();
        using var dispatcher = harness.Dispatcher(new InterceptedDb(harness.Db, async sql =>
        {
            if (sql.Contains("DELETE"))
            {
                published.TrySetResult();
                await proceed.Task;
            }
        }));
        await dispatcher.StartAsync(default);
        await published.Task.WaitAsync(TestDatabase.Patience);

        var stopping = dispatcher.StopAsync(default);
        Assert.False(stopping.IsCompleted);
        proceed.SetResult();
        await stopping.WaitAsync(TestDatabase.Patience);

        Assert.Equal(10, await harness.StoredAsync());
        Assert.Equal(0, await harness.WaitingAsync());
    }
}
