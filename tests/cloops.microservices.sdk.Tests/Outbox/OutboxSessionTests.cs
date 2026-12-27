using CLOOPS.microservices;
using cloops.microservices.sdk.Tests.Observability;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>Sessions and schemas that the app, not the SDK, has set up.</summary>
public class OutboxSessionTests
{
    [NatsServerTheory]
    [OnSqlServer]
    public async Task ConnectionThatKeptSerializable_StillSendsAndCleansUp(Server server)
    {
        await using var harness = await OutboxHarness.StartAsync(server);
        await SdkTable.EnsureAsync(harness.Backend, InboxSql.Table, InboxSql.For(harness.Backend).CreateTable, NullLogger.Instance, default);
        await harness.EnqueueAsync("good");
        await harness.EnqueueAsync("refused", $"{harness.Prefix}.nowhere");
        await harness.Db.ExecuteNonQueryAsync("INSERT INTO cloops_inbox (consumer, message_id, handled_at) VALUES ('c', 'old', '20000101')");
        var single = new SqlConnectionStringBuilder(harness.ConnectionString) { Pooling = true, MaxPoolSize = 1 }.ConnectionString;
        var db = new DB(single);
        await db.ExecuteNonQueryAsync("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE");
        Assert.Equal(4, await db.ExecuteScalarAsync<int>("SELECT CAST(transaction_isolation_level AS int) FROM sys.dm_exec_sessions WHERE session_id = @@SPID"));

        using var cleaner = new InboxCleaner(db, new BaseAppSettings { ConnectionString = single }, NullLogger<InboxCleaner>.Instance);
        await cleaner.DeleteOldAsync(default);
        await foreach (var _ in db.ExecuteReadAsync<OutboxSize>(OutboxSql.For(harness.Backend).Measure)) { }
        await db.ExecuteNonQueryAsync("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE");
        await harness.Sender(db).SendBatchAsync(default);

        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM cloops_inbox"));
        Assert.Equal(1, await harness.WaitingAsync("attempts = 1"));
        Assert.Equal(1, await harness.StoredAsync());
        SqlConnection.ClearPool(new SqlConnection(single));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ServicesInTheirOwnSchemas_SendAtTheSameTime(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var admin = new DB(database.ConnectionString);
        foreach (var schema in new[] { "billing", "orders" })
        {
            await admin.ExecuteNonQueryAsync($"CREATE SCHEMA {schema}");
            await admin.ExecuteNonQueryAsync($"CREATE TABLE {schema}.cloops_outbox (id int)");
            if (server == Server.SqlServer)
            {
                await admin.ExecuteNonQueryAsync($"CREATE USER {schema} WITHOUT LOGIN WITH DEFAULT_SCHEMA = {schema}; GRANT SELECT ON SCHEMA::{schema} TO {schema}");
            }
        }

        await using var billing = await BeginAsync("billing");
        await using var orders = await BeginAsync("orders");
        await using var secondPod = await BeginAsync("billing");

        Assert.True(await TryLockAsync(billing));
        Assert.True(await TryLockAsync(orders));
        Assert.False(await TryLockAsync(secondPod));

        async Task<IDBTransaction> BeginAsync(string schema)
        {
            var own = server == Server.SqlServer ? database.ConnectionString
                : new NpgsqlConnectionStringBuilder(database.ConnectionString) { SearchPath = schema }.ConnectionString;
            var transaction = await new DB(own).BeginTransactionAsync();
            if (server == Server.SqlServer) await transaction.ExecuteNonQueryAsync($"EXECUTE AS USER = '{schema}' WITH NO REVERT");
            return transaction;
        }

        Task<bool> TryLockAsync(IDBTransaction transaction) =>
            transaction.ExecuteScalarAsync<bool>(OutboxSql.For(DbBackend.For(database.ConnectionString)).TryLock);
    }
}
