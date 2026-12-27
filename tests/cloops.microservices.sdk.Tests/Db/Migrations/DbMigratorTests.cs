using CLOOPS.microservices;
using DbUp.Engine;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Migrations against real databases, including several pods starting at once.</summary>
public class DbMigratorTests
{
    private static DbMigrator Migrator(ScratchDatabase database) =>
        new(DbBackend.For(database.ConnectionString), NullLoggerFactory.Instance);

    private static SqlScript[] SlowScripts(Server server) =>
    [
        new("001.sql", "CREATE TABLE audit (step int)"),
        new("002.sql", server == Server.SqlServer ? "WAITFOR DELAY '00:00:02'" : "SELECT pg_sleep(2)"),
        new("003.sql", "INSERT INTO audit VALUES (3)"),
    ];

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task ConcurrentPods_ApplyOnce_AndAllStartOnTheFinishedSchema(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = new DB(database.ConnectionString);

        var rowsSeenByEachPod = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            await Migrator(database).MigrateAsync(SlowScripts(server), default);
            return await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM audit WHERE step = 3");
        }))).WaitAsync(TestDatabase.Patience);

        Assert.Equal([1, 1, 1], rowsSeenByEachPod);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Failure_Throws_AndReleasesTheLock(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Migrator(database).MigrateAsync([new("001.sql", "NOT SQL")], default));
        Assert.NotNull(error.InnerException);

        await Migrator(database).MigrateAsync([new("001.sql", "CREATE TABLE ok (id int)")], default)
            .WaitAsync(TestDatabase.Patience);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Lock_IsExclusive_AndTheWaitIsBoundedAndCancellable(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var backend = DbBackend.For(database.ConnectionString);
        using var cts = new CancellationTokenSource();

        await using (await MigrationLock.AcquireAsync(backend, TestDatabase.Patience, default))
        {
            await Assert.ThrowsAsync<TimeoutException>(() => MigrationLock.AcquireAsync(backend, TimeSpan.FromSeconds(1), default));

            var waiting = MigrationLock.AcquireAsync(backend, TimeSpan.FromMinutes(1), cts.Token);
            cts.CancelAfter(500);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }

        await using var next = await MigrationLock.AcquireAsync(backend, TestDatabase.Patience, default);
    }

    [Theory]
    [OnPostgres]
    public async Task PostgresFunctionBodies_AreNotMistakenForVariables(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();

        await Migrator(database).MigrateAsync(
            [new("001.sql", "CREATE FUNCTION one() RETURNS int LANGUAGE plpgsql AS $body$ BEGIN RETURN 1; END; $body$")], default);

        Assert.Equal(1, await new DB(database.ConnectionString).ExecuteScalarAsync<int>("SELECT one()"));
    }
}
