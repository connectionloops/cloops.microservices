using System.Collections.Concurrent;
using CLOOPS.microservices;
using CLOOPS.NATS;
using CLOOPS.NATS.Meta;
using cloops.microservices.sdk.Tests.Observability;
using cloops.microservices.sdk.Tests.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NATS.Client.Core;
using NATS.Client.JetStream.Models;
using Xunit;

namespace cloops.microservices.sdk.Tests.Inbox;

public class InboxReplayTests
{
    public sealed record Order(int Id);

    public sealed class Billing(IDB db, IInbox inbox)
    {
        internal ConcurrentQueue<bool> Deliveries { get; } = new();

        public async Task<NatsAck> Handle(NatsMsg<Order> msg, CancellationToken ct)
        {
            Deliveries.Enqueue(await db.RunInTransaction(transaction => inbox.TryRecordAsync(transaction, msg, ct), ct));
            return Deliveries.Count == 1 ? throw new IOException("failed after the commit") : new NatsAck(true);
        }
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ReplayedDeadLetter_IsRecognised_WithoutAMessageId(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var backend = DbBackend.For(database.ConnectionString);
        var sql = InboxSql.For(backend);
        await SdkTable.EnsureAsync(backend, InboxSql.Table, sql.CreateTable, NullLogger.Instance, default);
        var billing = new Billing(new DB(database.ConnectionString), new CLOOPS.microservices.Inbox(sql));

        var stream = $"replay-{Guid.NewGuid():N}";
        var (subject, deadLetters) = ($"{stream}.created", $"dlq.{stream}");
        await using var nats = await OutboxHarness.ConnectAsync(NatsServer.Url!);
        await nats.JsContext.CreateStreamAsync(new StreamConfig(stream, [subject, $"replay.{stream}.>"]) { Storage = StreamConfigStorage.Memory });
        await nats.JsContext.CreateStreamAsync(new StreamConfig($"{stream}-dlq", [deadLetters]) { Storage = StreamConfigStorage.Memory });
        await nats.JsContext.CreateOrUpdateConsumerAsync(stream, new ConsumerConfig("billing") { FilterSubjects = [subject, $"replay.{stream}.billing.*"] });
        using var stopping = new CancellationTokenSource();
        await using var services = new ServiceCollection().AddLogging().AddSingleton(billing).BuildServiceProvider();
        var consuming = nats.MapConsumers(services, stopping.Token, ["no-assembly"], true,
            [new(subject, typeof(Billing), typeof(Billing).GetMethod(nameof(Billing.Handle))!, "billing") { MaxAttempts = 1, DeadLetter = deadLetters }]);

        await nats.JsContext.PublishAsync(subject, new Order(1));
        var queue = new NatsDeadLetterQueue(nats, deadLetters);
        using var limit = new CancellationTokenSource(TestDatabase.Patience);
        while (await queue.ReplayAllAsync(ct: limit.Token) == 0)
        {
            await Task.Delay(20, limit.Token);
        }
        await Eventually.True(() => billing.Deliveries.Count == 2);

        Assert.Equal([true, false], billing.Deliveries);
        await stopping.CancelAsync();
        await consuming.WaitAsync(TestDatabase.Patience);
        await nats.JsContext.DeleteStreamAsync(stream);
        await nats.JsContext.DeleteStreamAsync($"{stream}-dlq");
    }
}
