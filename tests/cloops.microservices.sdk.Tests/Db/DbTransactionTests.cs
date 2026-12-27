using System.Data.Common;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Commit, rollback and error reporting of transactions.</summary>
public class DbTransactionTests : IAsyncLifetime
{
    private readonly string table = $"cloops_test_{Guid.NewGuid():N}";
    private DB? db;

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (db != null)
        {
            await db.ExecuteNonQueryAsync($"DROP TABLE {table}");
        }
    }

    private async Task<DB> CreateTable(Server server)
    {
        var opened = server.Open();
        await opened.ExecuteNonQueryAsync($"CREATE TABLE {table} (id int)");
        return db = opened;
    }

    private Task<int> Insert(IDBTransaction transaction) =>
        transaction.ExecuteNonQueryAsync($"INSERT INTO {table} VALUES (@id)", DB.pars(("@id", 1)));

    private Task<int> CountRows() => db!.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table}");

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task Success_Commits_AndScalarSeesTheUncommittedRow(Server server)
    {
        var seenInside = await (await CreateTable(server)).RunInTransaction(async transaction =>
        {
            await Insert(transaction);
            return await transaction.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table}");
        });

        Assert.Equal(1, seenInside);
        Assert.Equal(1, await CountRows());
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task FailureWithACancelledToken_RollsBack_AndKeepsTheOriginalError(Server server)
    {
        using var cts = new CancellationTokenSource();
        await CreateTable(server);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db!.RunInTransaction<int>(async transaction =>
        {
            await Insert(transaction);
            await cts.CancelAsync();
            throw new InvalidOperationException("original");
        }, cts.Token));

        Assert.Equal("original", error.Message);
        Assert.Equal(0, await CountRows());
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task FailingRollback_DoesNotMaskTheOriginalError(Server server)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => server.Open().RunInTransaction<int>(async transaction =>
        {
            await transaction.RollbackAsync(); // a second rollback throws
            throw new InvalidOperationException("original");
        }));

        Assert.Equal("original", error.Message);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task DisposeWithoutCommit_RollsBack(Server server)
    {
        await using (var transaction = await (await CreateTable(server)).BeginTransactionAsync())
        {
            await Insert(transaction);
        }

        Assert.Equal(0, await CountRows());
    }

    private static Task<int> FailingStatement(IDBTransaction transaction) =>
        transaction.ExecuteNonQueryAsync("INSERT INTO missing_table VALUES (1)");

    /// <summary>PostgreSQL answers COMMIT on a failed transaction with a silent ROLLBACK.</summary>
    [Theory]
    [OnPostgres]
    public async Task CommitAfterASwallowedError_Throws_WhenPostgresHasAbortedTheTransaction(Server server)
    {
        await CreateTable(server);

        await Assert.ThrowsAnyAsync<DbException>(() => db!.RunInTransaction(async transaction =>
        {
            await Insert(transaction);
            await Assert.ThrowsAnyAsync<DbException>(() => FailingStatement(transaction));
            return 1;
        }));

        Assert.Equal(0, await CountRows());
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task CommitAfterARecoveredError_Commits(Server server)
    {
        var (save, restore) = server == Server.SqlServer
            ? ("SAVE TRANSACTION s", "ROLLBACK TRANSACTION s")
            : ("SAVEPOINT s", "ROLLBACK TO SAVEPOINT s");
        await (await CreateTable(server)).RunInTransaction(async transaction =>
        {
            await Insert(transaction);
            await transaction.ExecuteNonQueryAsync(save);
            await Assert.ThrowsAnyAsync<DbException>(() => FailingStatement(transaction));
            return await transaction.ExecuteNonQueryAsync(restore);
        });

        Assert.Equal(1, await CountRows());
    }
}
