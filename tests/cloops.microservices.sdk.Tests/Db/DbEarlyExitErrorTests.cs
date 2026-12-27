using System.Data.Common;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>A statement that fails after the caller took its first row must not look like a success.</summary>
public class DbEarlyExitErrorTests
{
    private const int RowCount = 3_000;

    // The rows are on their way to the caller before the second statement fails or stalls.
    private static string WriteThen(Server server, string problem) => server == Server.SqlServer
        ? $"SET NOCOUNT ON; INSERT INTO t OUTPUT INSERTED.id, {server.Padding()} SELECT 1 FROM {server.Numbers(RowCount)}; {problem}"
        : $"INSERT INTO t SELECT 1 FROM {server.Numbers(RowCount)} RETURNING id, {server.Padding()}; {problem}";

    private static string Failure(Server server) => server == Server.SqlServer
        ? "THROW 50000, 'late error', 1;"
        : "DO $$ BEGIN RAISE EXCEPTION 'late error'; END $$;";

    private static async Task<DB> CreateTable(ScratchDatabase database)
    {
        var db = new DB(database.ConnectionString);
        await db.ExecuteNonQueryAsync("CREATE TABLE t (id int)");
        await db.ExecuteNonQueryAsync("CREATE TABLE other (id int)");
        return db;
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task FirstRowOfAFailingWrite_Throws(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(database);

        var error = await Assert.ThrowsAnyAsync<DbException>(() =>
            db.ExecuteReadAsync<Row>(WriteThen(server, Failure(server))).FirstOrDefaultAsync().AsTask());

        Assert.Contains("late error", error.Message);
    }

    [Theory]
    [OnSqlServer]
    public async Task FirstRowOfASingleFailingStatement_Throws(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(database);
        await db.ExecuteNonQueryAsync($"ALTER TABLE t ADD CONSTRAINT not_last CHECK (id <= {RowCount})");
        await db.ExecuteNonQueryAsync($"INSERT INTO t SELECT i FROM {server.Numbers(RowCount)}");

        await Assert.ThrowsAnyAsync<DbException>(() =>
            db.ExecuteReadAsync<Row>($"UPDATE t SET id = id + 1 OUTPUT INSERTED.id, {server.Padding()}").FirstOrDefaultAsync().AsTask());
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task FirstRowOfAFailingWrite_RollsBackTheTransaction(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(database);

        var error = await Assert.ThrowsAnyAsync<DbException>(() => db.RunInTransaction(async transaction =>
        {
            await transaction.ExecuteNonQueryAsync("INSERT INTO other VALUES (1)");
            return await transaction.ExecuteReadAsync<Row>(WriteThen(server, Failure(server))).FirstOrDefaultAsync();
        }));

        Assert.Contains("late error", error.Message);
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM other"));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task CommandTimeout_StillBoundsTheRest_AndIsRaised(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(database);
        var stall = server == Server.SqlServer ? "WAITFOR DELAY '00:05:00'" : "SELECT pg_sleep(300)";

        await Assert.ThrowsAnyAsync<DbException>(() =>
            db.ExecuteReadAsync<Row>(WriteThen(server, stall), timeout: 2).FirstOrDefaultAsync().AsTask().WaitAsync(TestDatabase.Patience));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ExceptionFromTheCallersLoop_IsKept(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(database);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in db.ExecuteReadAsync<Row>(WriteThen(server, "SELECT 1")))
            {
                throw new InvalidOperationException("from the loop");
            }
        });

        Assert.Equal("from the loop", error.Message);
        Assert.Equal(RowCount, await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM t"));
    }

    private sealed class Row
    {
        public int Id { get; set; }
        public string Pad { get; set; } = "";
    }
}
