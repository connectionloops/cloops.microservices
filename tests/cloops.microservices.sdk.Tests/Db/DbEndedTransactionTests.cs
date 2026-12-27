using System.Data.Common;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Statements on a transaction that has already ended.</summary>
[Collection(AppCollection.Name)]
public class DbEndedTransactionTests
{
    [SqlServerTheory]
    [InlineData("commit")]
    [InlineData("rollback")]
    [InlineData("server")]
    public async Task SqlServer_RunsTheStatement_AndWarns(string endedBy)
    {
        await using var transaction = await Server.SqlServer.Open().BeginTransactionAsync();
        using var log = new SerilogCapture();
        Assert.Equal(1, await transaction.ExecuteScalarAsync<int>("SELECT @@TRANCOUNT"));
        Assert.Empty(log.Messages);

        await EndAsync(transaction, endedBy);

        Assert.Equal(0, await transaction.ExecuteScalarAsync<int>("SELECT @@TRANCOUNT"));
        Assert.StartsWith("Warning: ⚠️ A statement runs outside its transaction", Assert.Single(log.Messages));
    }

    [Theory]
    [OnPostgres]
    public async Task Postgres_Throws(Server server)
    {
        await using var transaction = await server.Open().BeginTransactionAsync();
        await transaction.CommitAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => transaction.ExecuteScalarAsync<int>("SELECT 1"));
    }

    private static Task EndAsync(IDBTransaction transaction, string endedBy) => endedBy switch
    {
        "commit" => transaction.CommitAsync(),
        "rollback" => transaction.RollbackAsync(),
        // With XACT_ABORT, SQL Server rolls everything back when a statement fails, as it does for a deadlock victim.
        _ => Assert.ThrowsAnyAsync<DbException>(() => transaction.ExecuteNonQueryAsync("SET XACT_ABORT ON; SELECT 1 / 0")),
    };
}
