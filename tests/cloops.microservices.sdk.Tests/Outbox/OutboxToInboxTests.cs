using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using CLOOPS.microservices;
using CLOOPS.NATS;
using CLOOPS.NATS.Meta;
using cloops.microservices.sdk.Tests.Observability;
using cloops.microservices.sdk.Tests.Startup;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Xunit;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>The full path in a real app: a REST call saves data and an event, and a consumer applies it once.</summary>
[Collection(ObservabilityCollection.Name)]
public class OutboxToInboxTests
{
    public sealed record OrderCreated(int Id, decimal Amount);

    public sealed class Billing(IDB db, IInbox inbox)
    {
        internal ConcurrentQueue<(bool First, string? Trace, string MessageId)> Deliveries { get; } = new();

        public async Task<NatsAck> Handle(NatsMsg<OrderCreated> msg, CancellationToken ct)
        {
            var first = await db.RunInTransaction(async transaction =>
            {
                if (!await inbox.TryRecordAsync(transaction, msg, ct)) return false;
                await transaction.ExecuteNonQueryAsync("INSERT INTO charges VALUES (@id)", DB.pars(("@id", msg.Data!.Id)), cancellationToken: ct);
                return true;
            }, ct);
            Deliveries.Enqueue((first, Activity.Current?.TraceId.ToString(), msg.Headers!["Nats-Msg-Id"].ToString()));
            // The work is saved, but the first ack never reaches the server.
            return first ? new NatsAck(false) : new NatsAck(true);
        }
    }

    private sealed class Consumers(string subject) : INatsDynamicConsumerSource
    {
        public ValueTask<IReadOnlyCollection<NatsDynamicConsumer>> GetConsumersAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyCollection<NatsDynamicConsumer>>(
            [new(subject, typeof(Billing), typeof(Billing).GetMethod(nameof(Billing.Handle))!, "billing")]);
    }

    [NatsServerTheory]
    [OnSqlServer]
    [OnPostgres]
    public async Task EventIsAppliedOnce_ThoughRedelivered_AndPublishedAgainAfterTheStreamForgotIt(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = new DB(database.ConnectionString);
        await db.ExecuteNonQueryAsync("CREATE TABLE orders (id int); CREATE TABLE charges (id int)");
        var subject = $"orders-{Guid.NewGuid():N}.created";
        var stream = subject.Replace(".", "-");
        await using var nats = await OutboxHarness.ConnectAsync(NatsServer.Url!);
        await nats.JsContext.CreateStreamAsync(new StreamConfig(stream, [subject])
        {
            Storage = StreamConfigStorage.Memory,
            DuplicateWindow = TimeSpan.FromMilliseconds(100),
        });
        await nats.JsContext.CreateOrUpdateConsumerAsync(stream, new ConsumerConfig("billing") { FilterSubject = subject });

        await using var app = new TestApp(Assembly.GetEntryAssembly()!,
            ("CNSTR", database.ConnectionString), ("NATS_URL", NatsServer.Url!), ("OTELENDPOINT", ""),
            ("ENABLE_NATS_CONSUMERS", "True"), ("ENABLE_OUTBOX", "True"), ("ENABLE_INBOX", "True"));
        app.App.builder.Services.AddSingleton<Billing>();
        app.App.builder.Services.AddSingleton<INatsDynamicConsumerSource>(new Consumers(subject));
        await app.StartAsync();
        app.App.host!.MapPost("/orders/{id}", (int id, IDB orders, IOutbox outbox) => orders.RunInTransaction(async transaction =>
        {
            await transaction.ExecuteNonQueryAsync("INSERT INTO orders VALUES (@id)", DB.pars(("@id", id)));
            await outbox.EnqueueAsync(transaction, subject, new OrderCreated(id, 9.99m));
            return id;
        }));
        var billing = app.Services.GetRequiredService<Billing>();

        var trace = ActivityTraceId.CreateRandom().ToString();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/orders/42");
        request.Headers.Add("traceparent", $"00-{trace}-00f067aa0ba902b7-01");
        (await app.Http.SendAsync(request)).EnsureSuccessStatusCode();
        await Eventually.True(() => billing.Deliveries.Count == 2);

        // What a dispatcher does that crashed before removing the event and comes back late.
        var (_, _, messageId) = billing.Deliveries.First();
        await PublishUntilStoredAgainAsync(nats, subject, messageId);
        await Eventually.True(() => billing.Deliveries.Count == 3);

        Assert.Equal([true, false, false], billing.Deliveries.Select(d => d.First));
        Assert.All(billing.Deliveries, d => Assert.Equal(messageId, d.MessageId));
        Assert.All(billing.Deliveries.Take(2), d => Assert.Equal(trace, d.Trace));
        Assert.Equal([42], await db.ExecuteReadAsync<int>("SELECT id FROM charges").ToListAsync());
        await app.StopAsync(); // the consumer ends the process if its stream disappears
        await nats.JsContext.DeleteStreamAsync(stream);
    }

    private static async Task PublishUntilStoredAgainAsync(CloopsNatsClient nats, string subject, string messageId)
    {
        using var limit = new CancellationTokenSource(TestDatabase.Patience);
        PubAckResponse ack;
        do
        {
            ack = await nats.JsContext.PublishAsync(
                subject, new OrderCreated(42, 9.99m), opts: new NatsJSPubOpts { MsgId = messageId }, cancellationToken: limit.Token);
        }
        while (ack.Duplicate);
    }
}
