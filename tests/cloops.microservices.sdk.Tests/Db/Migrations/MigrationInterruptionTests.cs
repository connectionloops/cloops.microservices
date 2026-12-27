using CLOOPS.microservices;
using DbUp.Engine;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Migration runs that meet another pod, a lost lock or a shutdown halfway through.</summary>
public class MigrationInterruptionTests
{
    private static Task Migrate(ScratchDatabase database, SqlScript[] scripts, CancellationToken cancellationToken = default) =>
        Task.Run(() => new DbMigrator(DbBackend.For(database.ConnectionString), NullLoggerFactory.Instance).MigrateAsync(scripts, cancellationToken));

    private static readonly SqlScript tooLate = new("002.sql", "CREATE TABLE too_late (id int)");

    /// <summary>A script that runs until <see cref="Release"/>, so that a test decides what happens meanwhile.</summary>
    private static SqlScript Blocking(Server server) => new("001.sql", server == Server.SqlServer
        ? "WHILE OBJECT_ID('released') IS NULL WAITFOR DELAY '00:00:00.100'"
        : "DO $$ BEGIN WHILE NOT EXISTS (SELECT 1 FROM pg_class WHERE relname = 'released') LOOP PERFORM pg_sleep(0.1); END LOOP; END $$");

    private static Task Release(ScratchDatabase database) =>
        new DB(database.ConnectionString).ExecuteNonQueryAsync("CREATE TABLE released (id int)");

    /// <summary>CREATE INDEX CONCURRENTLY waits for every open snapshot, including one held by a pod blocked on the lock.</summary>
    [Theory]
    [OnPostgres]
    public async Task WaitingPod_DoesNotDeadlockAConcurrentIndexBuild(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        SqlScript[] scripts =
        [
            new("001.sql", "CREATE TABLE t (id int)"),
            new("002.sql", "SELECT pg_sleep(3)"),
            new("003.sql", "CREATE INDEX CONCURRENTLY ix ON t (id)"),
        ];

        await Task.WhenAll(Migrate(database, scripts), Migrate(database, scripts)).WaitAsync(TestDatabase.Patience);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task LosingTheLock_StopsBeforeTheNextScript(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var running = Migrate(database, [Blocking(server), tooLate]);
        var holder = await WaitForLockHolder(server, database);
        await new DB(database.ConnectionString).ExecuteNonQueryAsync(
            server == Server.SqlServer ? $"KILL {holder}" : $"SELECT pg_terminate_backend({holder})");
        await Release(database);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => running);

        Assert.Contains("migration lock", error.InnerException!.Message);
        Assert.False(await TooLateExists(database));
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ScriptThatFailsAfterAStopWasRequested_IsStillAFailure(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        using var cts = new CancellationTokenSource();
        var failing = new SqlScript("001.sql", $"{Blocking(server).Contents}; SELECT * FROM missing");
        var running = Migrate(database, [failing], cts.Token);
        await WaitForScriptToRun(server, database);

        await cts.CancelAsync();
        await Release(database);

        await Assert.ThrowsAsync<InvalidOperationException>(() => running);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Cancellation_StopsBeforeTheNextScript(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        using var cts = new CancellationTokenSource();
        var running = Migrate(database, [Blocking(server), tooLate], cts.Token);
        await WaitForScriptToRun(server, database);

        await cts.CancelAsync();
        await Release(database);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);

        Assert.False(await TooLateExists(database));
    }

    private static Task<int> WaitForLockHolder(Server server, ScratchDatabase database) => WaitForSession(database, server == Server.SqlServer
        ? "SELECT request_session_id FROM sys.dm_tran_locks WHERE resource_type = 'APPLICATION' AND resource_database_id = DB_ID()"
        : "SELECT pid FROM pg_locks WHERE locktype = 'advisory' AND granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");

    private static Task<int> WaitForScriptToRun(Server server, ScratchDatabase database) => WaitForSession(database, server == Server.SqlServer
        ? "SELECT session_id FROM sys.dm_exec_requests WHERE database_id = DB_ID() AND wait_type = 'WAITFOR'"
        : "SELECT pid FROM pg_stat_activity WHERE datname = current_database() AND wait_event = 'PgSleep'");

    private static async Task<int> WaitForSession(ScratchDatabase database, string query)
    {
        var db = new DB(database.ConnectionString);
        using var giveUp = new CancellationTokenSource(TestDatabase.Patience);
        while (true)
        {
            if (await db.ExecuteScalarAsync<int?>(query, cancellationToken: giveUp.Token) is { } session)
            {
                return session;
            }
            await Task.Delay(50, giveUp.Token);
        }
    }

    private static Task<bool> TooLateExists(ScratchDatabase database) => new DB(database.ConnectionString)
        .ExecuteScalarAsync<bool>("SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_NAME = 'too_late'");
}
