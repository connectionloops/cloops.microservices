using System.Reflection;
using CLOOPS.microservices;
using cloops.microservices.sdk.Tests.Observability;
using cloops.microservices.sdk.Tests.Startup;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>How the outbox and inbox behave in an app, on and off.</summary>
[Collection(AppCollection.Name)]
public class OutboxAppTests
{
    [Fact]
    public async Task Off_RegistersNothingThatRuns_AndSaysHowToTurnItOn()
    {
        await using var app = new TestApp(Assembly.GetEntryAssembly()!);
        await app.StartAsync();
        var transaction = Mock.Of<IDBTransaction>();

        var outbox = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Services.GetRequiredService<IOutbox>().EnqueueAsync(transaction, "a.b", 1));
        var inbox = await Assert.ThrowsAsync<InvalidOperationException>(() => app.Services.GetRequiredService<IInbox>().TryRecordAsync(transaction, "c", "m"));

        Assert.Contains("ENABLE_OUTBOX=True", outbox.Message);
        Assert.Contains("ENABLE_INBOX=True", inbox.Message);
        Assert.DoesNotContain(app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), s => s is OutboxDispatcher or InboxCleaner);
    }

    [Theory]
    [InlineData("ENABLE_OUTBOX")]
    [InlineData("ENABLE_INBOX")]
    public void OnWithoutADatabase_StopsStartup(string variable)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new TestApp(Assembly.GetEntryAssembly()!, (variable, "True"), ("CNSTR", "")));
        Assert.Contains("CNSTR", error.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("a.*")]
    [InlineData("a.>")]
    [InlineData("a\r\nPUB b 0")]
    public async Task InvalidSubject_FailsBeforeItIsSaved(string subject)
    {
        var outbox = new CLOOPS.microservices.Outbox(Mock.Of<CLOOPS.NATS.ICloopsNatsClient>());
        await Assert.ThrowsAnyAsync<ArgumentException>(() => outbox.EnqueueAsync(Mock.Of<IDBTransaction>(), subject, 1));
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task SubjectOver500Characters_IsRefused_OnBothDatabases(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);

        await harness.EnqueueAsync("fits", new string('a', 500));
        await Assert.ThrowsAsync<ArgumentException>(() => harness.EnqueueAsync("too long", new string('a', 501)));

        Assert.Equal(1, await harness.WaitingAsync());
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task BacklogAndAge_AreMeasured_EvenWithoutNats(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        using var proxy = new TcpProxy(NatsServer.Url!);
        var nats = harness.Own(await OutboxHarness.ConnectAsync(proxy.Url));
        proxy.Cut();
        await Eventually.True(() => !BaseUtil.IsNatsConnected(nats));
        await harness.EnqueueAsync(harness.Outbox, [1, 2, 3]);
        await harness.Db.ExecuteNonQueryAsync(server == Server.SqlServer
            ? "UPDATE cloops_outbox SET created_at = DATEADD(hour, -1, created_at) WHERE id = 1"
            : "UPDATE cloops_outbox SET created_at = created_at - interval '1 hour' WHERE id = 1");
        using var recorded = new SentCounter();
        using var dispatcher = harness.Dispatcher(nats: nats, metrics: recorded.Metrics);

        await dispatcher.StartAsync(default);

        await Eventually.True(() => recorded.Last("outbox_oldest_age") is not null);
        Assert.Equal(3, recorded.Last("outbox_backlog"));
        Assert.InRange(recorded.Last("outbox_oldest_age")!.Value, 3600, 3700);
        await dispatcher.StopAsync(default);
    }
}
