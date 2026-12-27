using CLOOPS.microservices;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Xunit;

namespace cloops.microservices.sdk.Tests.Outbox;

public class SdkTableTests
{
    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task PodsStartingTogether_CreateTheTableOnce_WithoutAMigrationJournal(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => EnsureAsync(database.ConnectionString)))).WaitAsync(TestDatabase.Patience);

        var tables = await new DB(database.ConnectionString)
            .ExecuteReadAsync<string>("SELECT table_name FROM information_schema.tables WHERE table_schema IN ('dbo', 'public')").ToListAsync();
        Assert.Equal([OutboxSql.Table], tables);
    }

    [Theory]
    [OnSqlServer]
    [OnPostgres]
    public async Task UserWithoutCreateRights_GetsAClearError_UntilTheTableExists(Server server)
    {
        await using var database = await server.CreateScratchDatabaseAsync();
        var db = new DB(database.ConnectionString);
        var user = $"outbox_{Guid.NewGuid():N}";
        const string password = "Weak!But0kHere";
        await db.ExecuteNonQueryAsync(server == Server.SqlServer
            ? $"CREATE LOGIN {user} WITH PASSWORD = '{password}'; CREATE USER {user} FOR LOGIN {user}; ALTER ROLE db_datareader ADD MEMBER {user}; ALTER ROLE db_datawriter ADD MEMBER {user}"
            : $"CREATE ROLE {user} LOGIN PASSWORD '{password}'");
        var limited = server == Server.SqlServer
            ? new SqlConnectionStringBuilder(database.ConnectionString) { UserID = user, Password = password, Pooling = false }.ConnectionString
            : new NpgsqlConnectionStringBuilder(database.ConnectionString) { Username = user, Password = password, Pooling = false }.ConnectionString;
        try
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => EnsureAsync(limited));
            Assert.Contains("docs/outbox.md", error.Message);

            await EnsureAsync(database.ConnectionString);
            await EnsureAsync(limited);
        }
        finally
        {
            await db.ExecuteNonQueryAsync(server == Server.SqlServer ? $"DROP USER {user}; DROP LOGIN {user}" : $"DROP ROLE {user}");
        }
    }

    [Fact]
    public void Docs_PrintTheScriptsTheSdkRuns()
    {
        var (outbox, inbox) = (Page("outbox.md"), Page("inbox.md"));
        foreach (var backend in new[] { DbBackend.For("Server=x"), DbBackend.For("Host=x") })
        {
            Assert.Contains(Normalise(OutboxSql.For(backend).CreateTable), outbox);
            Assert.Contains(Normalise(InboxSql.For(backend).CreateTable), inbox);
        }

        static string Page(string name) => Normalise(File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", name)));
        static string Normalise(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        static string RepositoryRoot([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", "..", ".."));
    }

    private static Task EnsureAsync(string connectionString)
    {
        var backend = DbBackend.For(connectionString);
        return SdkTable.EnsureAsync(backend, OutboxSql.Table, OutboxSql.For(backend).CreateTable, NullLogger.Instance, default);
    }
}
