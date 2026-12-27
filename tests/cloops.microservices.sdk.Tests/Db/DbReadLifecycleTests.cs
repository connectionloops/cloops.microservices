using System.Data.Common;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>What happens around the rows: leaving early, late errors, cancellation and parameter reuse.</summary>
public class DbReadLifecycleTests
{
    private static string RowThenError(Server server) => server == Server.SqlServer
        ? "SELECT 1 AS id; THROW 50000, 'late error', 1;"
        : "SELECT 1 AS id; DO $$ BEGIN RAISE EXCEPTION 'late error'; END $$;";

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task LeavingEarly_StopsTheQuery(Server server)
    {
        await server.Open().ExecuteReadAsync<Row>(server.EndlessRows(), timeout: 300).FirstAsync().AsTask()
            .WaitAsync(TestDatabase.Patience);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task LeavingEarly_InATransaction_KeepsTheTransactionUsable(Server server)
    {
        var result = await server.Open().RunInTransaction(async transaction =>
        {
            if (server == Server.SqlServer)
            {
                await transaction.ExecuteNonQueryAsync("SET XACT_ABORT ON"); // makes a cancel roll everything back
            }
            await foreach (var _ in transaction.ExecuteReadAsync<int>("SELECT 1 UNION ALL SELECT 2"))
            {
                break;
            }
            return await transaction.ExecuteScalarAsync<int>("SELECT 42");
        });

        Assert.Equal(42, result);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ErrorsAfterTheFirstResultSet_AreRaised(Server server)
    {
        var db = server.Open();
        Task[] attempts =
        [
            db.ExecuteReadAsync<Row>(RowThenError(server)).ToListAsync().AsTask(),
            db.ExecuteScalarAsync<int>(RowThenError(server)),
            db.ExecuteSQLScriptWithGo(RowThenError(server)),
        ];

        foreach (var attempt in attempts)
        {
            Assert.Contains("late error", (await Assert.ThrowsAnyAsync<DbException>(() => attempt)).Message);
        }
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ParametersCanBeReused_AfterSuccessAndFailure(Server server)
    {
        var db = server.Open();
        var parameters = DB.pars(("@v", 7));

        await Assert.ThrowsAnyAsync<DbException>(() => db.ExecuteScalarAsync<int>("SELECT @v FROM missing_table", parameters));
        await Assert.ThrowsAnyAsync<DbException>(() => db.ExecuteNonQueryAsync("DELETE FROM missing_table WHERE id = @v", parameters));
        Assert.Equal(7, await db.ExecuteScalarAsync<int>("SELECT @v", parameters));
        Assert.Equal(7, await db.ExecuteReadAsync<int>("SELECT @v", parameters).SingleAsync());
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task CancellingMidRead_Throws(Server server)
    {
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in server.Open().ExecuteReadAsync<Row>(server.EndlessRows(), cancellationToken: cts.Token))
            {
                await cts.CancelAsync();
            }
        });
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Timeouts_AreRaised(Server server)
    {
        // Much longer than the timeout: a statement that finishes before the cancel reaches the server has succeeded, and
        // Npgsql then rightly returns its result.
        var sleep = server == Server.SqlServer ? "WAITFOR DELAY '00:02:00'; SELECT 1" : "SELECT 1 FROM pg_sleep(120)";

        await Assert.ThrowsAnyAsync<DbException>(() => server.Open().ExecuteScalarAsync<int>(sleep, timeout: 1));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task InfoMessages_ReachTheCallback(Server server)
    {
        var messages = new List<string>();
        await server.Open().ExecuteNonQueryAsync(
            server == Server.SqlServer ? "PRINT 'hello'" : "DO $$ BEGIN RAISE NOTICE 'hello'; END $$", null, messages.Add);

        Assert.Equal(["hello"], messages);
    }

    private sealed class Row
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }
}
