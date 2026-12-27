using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Taking only the first row of a statement that also writes must not undo the write.</summary>
public class DbEarlyExitWriteTests
{
    private const int RowCount = 3_000;

    private static string UpdateReturningRows(Server server) => server == Server.SqlServer
        ? $"UPDATE t SET done = 1 OUTPUT INSERTED.id, {server.Padding()}"
        : $"UPDATE t SET done = 1 RETURNING id, {server.Padding()}";

    private static async Task<DB> CreateTable(Server server, ScratchDatabase database)
    {
        var db = new DB(database.ConnectionString);
        await db.ExecuteNonQueryAsync("CREATE TABLE t (id int, done int)");
        await db.ExecuteNonQueryAsync($"INSERT INTO t SELECT i, 0 FROM {server.Numbers(RowCount)}");
        return db;
    }

    private static Task<int> CountDone(DB db) => db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM t WHERE done = 1");

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task UpdateThatReturnsRows_Completes(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(server, database);

        await db.ExecuteReadAsync<Row>(UpdateReturningRows(server)).FirstOrDefaultAsync();

        Assert.Equal(RowCount, await CountDone(db));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task UpdateThatReturnsRows_Completes_WhenTheTokenIsCancelledAfterTheFirstRow(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(server, database);
        using var cts = new CancellationTokenSource();

        await foreach (var _ in db.ExecuteReadAsync<Row>(UpdateReturningRows(server), cancellationToken: cts.Token))
        {
            await cts.CancelAsync();
            break;
        }

        Assert.Equal(RowCount, await CountDone(db));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task WriteAfterASelect_Completes(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(server, database);
        var wait = server == Server.SqlServer ? "WAITFOR DELAY '00:00:00.500'" : "SELECT pg_sleep(0.5)";

        await db.ExecuteReadAsync<Row>($"SELECT id, {server.Padding()} FROM t; {wait}; UPDATE t SET done = 1").FirstOrDefaultAsync();

        Assert.Equal(RowCount, await CountDone(db));
    }

    [Theory]
    [OnPostgres]
    public async Task WriteInACte_Completes(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(server, database);

        await db.ExecuteReadAsync<Row>($"WITH changed AS (UPDATE t SET done = 1 RETURNING id) SELECT id, {server.Padding()} FROM changed").FirstOrDefaultAsync();

        Assert.Equal(RowCount, await CountDone(db));
    }

    [Theory]
    [OnSqlServer]
    public async Task ProcedureThatSelectsThenWrites_Completes(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = await CreateTable(server, database);
        await db.ExecuteNonQueryAsync($"CREATE PROCEDURE p AS SELECT id, {server.Padding()} FROM t; WAITFOR DELAY '00:00:00.500'; UPDATE t SET done = 1");

        await db.ExecuteReadAsync<Row>("EXEC p").FirstOrDefaultAsync();

        Assert.Equal(RowCount, await CountDone(db));
    }

    private sealed class Row
    {
        public int Id { get; set; }
        public string Pad { get; set; } = "";
    }
}
