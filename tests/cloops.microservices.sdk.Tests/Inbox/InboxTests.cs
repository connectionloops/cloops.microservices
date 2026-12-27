using CLOOPS.microservices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cloops.microservices.sdk.Tests.Inbox;

/// <summary>Handling each message once, with the primary key of a real database as the judge.</summary>
public class InboxTests
{
    private static async Task<(ScratchDatabase Database, DB Db, IInbox Inbox)> StartAsync(Server server)
    {
        var database = await server.CreateScratchDatabaseAsync();
        var sql = InboxSql.For(DbBackend.For(database.ConnectionString));
        await SdkTable.EnsureAsync(DbBackend.For(database.ConnectionString), InboxSql.Table, sql.CreateTable, NullLogger.Instance, default);
        return (database, new DB(database.ConnectionString), new CLOOPS.microservices.Inbox(sql));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task SecondDelivery_IsRecognised_AndTheTransactionStaysUsable(Server server)
    {
        var (database, db, inbox) = await StartAsync(server);
        await using var _ = database;
        Assert.True(await db.RunInTransaction(transaction => inbox.TryRecordAsync(transaction, "billing", "m1")));

        var seen = await db.RunInTransaction(async transaction =>
        {
            // SQL Server only: this setting would normally doom the transaction on a duplicate key.
            if (server == Server.SqlServer) await transaction.ExecuteNonQueryAsync("SET XACT_ABORT ON");
            var first = await inbox.TryRecordAsync(transaction, "billing", "m1");
            return (first, Other: await inbox.TryRecordAsync(transaction, "mail", "m1"), Case: await inbox.TryRecordAsync(transaction, "billing", "M1"));
        });

        Assert.Equal((false, true, true), seen);
        Assert.Equal(3, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM cloops_inbox"));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Rollback_ForgetsTheMessage(Server server)
    {
        var (database, db, inbox) = await StartAsync(server);
        await using var _ = database;
        await using (var failing = await db.BeginTransactionAsync())
        {
            Assert.True(await inbox.TryRecordAsync(failing, "billing", "m1"));
        }

        Assert.True(await db.RunInTransaction(transaction => inbox.TryRecordAsync(transaction, "billing", "m1")));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ConcurrentDeliveries_DoTheWorkOnce(Server server)
    {
        var (database, db, inbox) = await StartAsync(server);
        await using var _ = database;
        await db.ExecuteNonQueryAsync("CREATE TABLE charges (id int)");

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => db.RunInTransaction(async transaction =>
        {
            if (!await inbox.TryRecordAsync(transaction, "billing", "m1")) return false;
            await transaction.ExecuteNonQueryAsync("INSERT INTO charges VALUES (1)");
            return true;
        })))).WaitAsync(TestDatabase.Patience);

        Assert.Single(results, first => first);
        Assert.Equal(1, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM charges"));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task DeliveryDuringTheFirst_WaitsForItsOutcome_ButOtherMessagesAndConsumersDoNot(Server server)
    {
        var (database, db, inbox) = await StartAsync(server);
        await using var _ = database;
        foreach (var firstSucceeds in new[] { true, false })
        {
            var id = $"m-{firstSucceeds}";
            await using var first = await db.BeginTransactionAsync();
            Assert.True(await inbox.TryRecordAsync(first, "billing", id));

            var second = Task.Run(() => db.RunInTransaction(transaction => inbox.TryRecordAsync(transaction, "billing", id)));
            await UntilBlockedAsync(server, db);
            foreach (var (consumer, other) in new[] { ("mail", id), ("billing", id + "0"), ("billing", "a"), ("billing", "z") })
            {
                await using var unrelated = await db.BeginTransactionAsync();
                Assert.True(await inbox.TryRecordAsync(unrelated, consumer, other).WaitAsync(TimeSpan.FromSeconds(20)));
            }
            Assert.False(second.IsCompleted);

            await (firstSucceeds ? first.CommitAsync() : first.RollbackAsync());
            Assert.Equal(!firstSucceeds, await second.WaitAsync(TestDatabase.Patience));
        }
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Cleanup_DeletesOnlyOldEntries_InBatches(Server server)
    {
        var (database, db, inbox) = await StartAsync(server);
        await using var _ = database;
        var longAgo = server == Server.SqlServer ? "DATEADD(day, -8, SYSUTCDATETIME())" : "now() - interval '8 days'";
        await db.ExecuteNonQueryAsync(
            $"INSERT INTO cloops_inbox (consumer, message_id, handled_at) SELECT 'c', CONCAT('', i), {longAgo} FROM {server.Numbers(2 * InboxCleaner.BatchSize + 1)}");
        await db.RunInTransaction(transaction => inbox.TryRecordAsync(transaction, "c", "recent"));

        var settings = new BaseAppSettings { ConnectionString = database.ConnectionString, InboxRetentionDays = 7 };
        using var cleaner = new InboxCleaner(db, settings, NullLogger<InboxCleaner>.Instance);
        await cleaner.DeleteOldAsync(default);

        Assert.Equal(["recent"], await db.ExecuteReadAsync<string>("SELECT message_id FROM cloops_inbox").ToListAsync());
    }

    private static async Task UntilBlockedAsync(Server server, DB db)
    {
        var waiting = server == Server.SqlServer
            ? "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id > 0 AND database_id = DB_ID()"
            : "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND datname = current_database()";
        using var limit = new CancellationTokenSource(TestDatabase.Patience);
        while (await db.ExecuteScalarAsync<int>(waiting, cancellationToken: limit.Token) == 0)
        {
            await Task.Delay(20, limit.Token);
        }
    }
}
