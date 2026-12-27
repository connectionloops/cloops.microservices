using System.Diagnostics;
using System.Diagnostics.Metrics;
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>An outbox with its own database and stream on the real servers.</summary>
internal sealed class OutboxHarness : IAsyncDisposable
{
    private readonly ScratchDatabase database;
    private readonly List<IAsyncDisposable> owned = [];

    private OutboxHarness(ScratchDatabase database, CloopsNatsClient nats)
    {
        this.database = database;
        Nats = nats;
        Db = new DB(database.ConnectionString);
        Backend = DbBackend.For(database.ConnectionString);
        Prefix = $"outbox-{Guid.NewGuid():N}";
        Outbox = new(nats);
    }

    internal CloopsNatsClient Nats { get; }
    internal DB Db { get; }
    internal DbBackend Backend { get; }
    internal string ConnectionString => database.ConnectionString;
    internal string Prefix { get; }
    internal string Subject => $"{Prefix}.created";
    internal CLOOPS.microservices.Outbox Outbox { get; }

    internal static async Task<OutboxHarness> StartAsync(Server server)
    {
        var harness = new OutboxHarness(await server.CreateScratchDatabaseAsync(), await ConnectAsync(Observability.NatsServer.Url!));
        await SdkTable.EnsureAsync(harness.Backend, OutboxSql.Table, OutboxSql.For(harness.Backend).CreateTable, NullLogger.Instance, default);
        await harness.Nats.JsContext.CreateStreamAsync(new StreamConfig(harness.Prefix, [harness.Subject])
        {
            Storage = StreamConfigStorage.Memory,
            MaxMsgSize = 100_000,
        });
        return harness;
    }

    internal static async Task<CloopsNatsClient> ConnectAsync(string url)
    {
        var client = new CloopsNatsClient(url: url, name: "outbox-tests", creds: null);
        await client.ConnectAsync();
        return client;
    }

    internal Task EnqueueAsync<T>(T payload, string? subject = null) => EnqueueAsync(Outbox, [payload], subject);

    internal Task EnqueueAsync<T>(IOutbox outbox, IEnumerable<T> payloads, string? subject = null) => Db.RunInTransaction(async transaction =>
    {
        foreach (var payload in payloads)
        {
            await outbox.EnqueueAsync(transaction, subject ?? Subject, payload);
        }
        return true;
    });

    /// <summary>The sender of one pod.</summary>
    internal OutboxSender Sender(IDB? db = null, ICloopsNatsClient? nats = null, OutboxMetrics? metrics = null, TimeSpan? maxHold = null) => new(
        db ?? Db, OutboxSql.For(Backend), nats ?? Nats, new ActivitySource("outbox-tests"), metrics ?? Metrics(), NullLogger.Instance)
    {
        MaxHold = maxHold ?? TimeSpan.FromMinutes(1),
    };

    /// <summary>The background service of one pod. Without a poll interval, only a commit through its own outbox wakes it.</summary>
    internal OutboxDispatcher Dispatcher(IDB? db = null, ICloopsNatsClient? nats = null, TimeSpan? poll = null, OutboxMetrics? metrics = null)
    {
        var settings = new BaseAppSettings { ConnectionString = ConnectionString };
        return new(db ?? Db, nats ?? Nats, Outbox, metrics ?? Metrics(), settings, NullLogger<OutboxDispatcher>.Instance)
        {
            PollInterval = poll ?? Timeout.InfiniteTimeSpan,
        };
    }

    internal static OutboxMetrics Metrics() =>
        new(new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>());

    /// <summary>The next messages of the stream, in order, waiting for them if needed.</summary>
    internal async Task<List<INatsJSMsg<T>>> ReceiveAsync<T>(int count)
    {
        var consumer = await Nats.JsContext.CreateOrderedConsumerAsync(Prefix);
        using var limit = new CancellationTokenSource(TestDatabase.Patience);
        return await consumer.ConsumeAsync<T>(cancellationToken: limit.Token).Take(count).ToListAsync(limit.Token);
    }

    internal async Task<long> StoredAsync() => (await Nats.JsContext.GetStreamAsync(Prefix)).Info.State.Messages;

    internal Task<int> WaitingAsync(string where = "1 = 1") => Db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM cloops_outbox WHERE {where}");

    /// <summary>Makes every retry due, instead of waiting for it.</summary>
    internal Task MakeRetriesDueAsync() => Db.ExecuteNonQueryAsync("UPDATE cloops_outbox SET due_at = '20000101'");

    internal T Own<T>(T resource) where T : IAsyncDisposable
    {
        owned.Add(resource);
        return resource;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var resource in owned)
        {
            await resource.DisposeAsync();
        }
        await Nats.JsContext.DeleteStreamAsync(Prefix);
        await Nats.DisposeAsync();
        await database.DisposeAsync();
    }
}
