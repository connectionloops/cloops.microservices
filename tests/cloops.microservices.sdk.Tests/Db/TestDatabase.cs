using System.Reflection;
using CLOOPS.microservices;
using Xunit.Sdk;

namespace cloops.microservices.sdk.Tests;

/// <summary>The databases a theory can run against.</summary>
public enum Server
{
    SqlServer,
    Postgres,
}

/// <summary>Runs a theory once against SQL Server, or skips that run when no server answers.</summary>
public sealed class OnSqlServerAttribute : DataAttribute
{
    public override string? Skip => SqlServer.UnavailableReason;

    public override IEnumerable<object[]> GetData(MethodInfo testMethod) => [[Server.SqlServer]];
}

/// <summary>Runs a theory once against PostgreSQL, or skips that run when no server answers.</summary>
public sealed class OnPostgresAttribute : DataAttribute
{
    public override string? Skip => Postgres.UnavailableReason;

    public override IEnumerable<object[]> GetData(MethodInfo testMethod) => [[Server.Postgres]];
}

/// <summary>Opens the test databases and hides the few dialect differences the shared tests need.</summary>
internal static class TestDatabase
{
    internal static string ConnectionString(this Server server) =>
        server == Server.SqlServer ? SqlServer.ConnectionString : Postgres.ConnectionString;

    internal static DB Open(this Server server) => new(server.ConnectionString());

    /// <summary>A query that streams far more rows than fit in any network buffer.</summary>
    internal static string EndlessRows(this Server server) => server == Server.SqlServer
        ? "SELECT CAST(ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS int) AS id, REPLICATE('x', 200) AS name FROM sys.all_objects a CROSS JOIN sys.all_objects b CROSS JOIN sys.all_objects c"
        : "SELECT generate_series(1, 1000000000) AS id, repeat('x', 200) AS name";

    /// <summary>
    /// How long a test waits for something that should take well under a second. Far above what a busy machine needs, and
    /// far below what the same step takes when the behaviour under test is broken.
    /// </summary>
    internal static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    /// <summary>A FROM source with a column <c>i</c> counting from 1. Cheap, unlike a cross join of catalog views.</summary>
    internal static string Numbers(this Server server, int count) => server == Server.SqlServer
        ? $"(SELECT value FROM GENERATE_SERIES(1, {count})) numbers (i)"
        : $"generate_series(1, {count}) i";

    /// <summary>1,000 characters, so that a few thousand rows overflow every buffer between server and caller.</summary>
    internal static string Padding(this Server server) =>
        server == Server.SqlServer ? "REPLICATE('x', 1000) AS pad" : "repeat('x', 1000) AS pad";

    /// <summary>A database that exists for one test, for things that are scoped to a whole database.</summary>
    internal static async Task<ScratchDatabase> CreateScratchDatabaseAsync(this Server server)
    {
        var name = $"cloops_test_{Guid.NewGuid():N}";
        await server.Open().ExecuteNonQueryAsync($"CREATE DATABASE {name}", timeout: 120);
        return new ScratchDatabase(server, name);
    }
}

internal sealed class ScratchDatabase(Server server, string name) : IAsyncDisposable
{
    internal string ConnectionString { get; } = server == Server.SqlServer
        ? new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(server.ConnectionString()) { InitialCatalog = name }.ConnectionString
        : new Npgsql.NpgsqlConnectionStringBuilder(server.ConnectionString()) { Database = name }.ConnectionString;

    public async ValueTask DisposeAsync() => await server.Open().ExecuteNonQueryAsync(
        server == Server.SqlServer
            ? $"ALTER DATABASE {name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {name}"
            : $"DROP DATABASE {name} WITH (FORCE)", timeout: 120);
}
