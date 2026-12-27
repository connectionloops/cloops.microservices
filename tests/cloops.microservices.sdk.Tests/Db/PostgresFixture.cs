using Npgsql;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Connection details for the PostgreSQL the integration tests run against. Point
/// <c>CLOOPS_TEST_POSTGRES_CONNECTION_STRING</c> at a disposable server, or start the default one:
/// <code>docker run -d --name cloopspg -e POSTGRES_PASSWORD=pgpass -p 127.0.0.1:15432:5432 postgres:17</code>
/// </summary>
internal static class Postgres
{
    internal const string ConnectionStringVariable = "CLOOPS_TEST_POSTGRES_CONNECTION_STRING";

    private static readonly Lazy<string?> unavailableReason = new(Probe);

    internal static string ConnectionString =>
        Environment.GetEnvironmentVariable(ConnectionStringVariable) is { Length: > 0 } fromEnvironment
            ? fromEnvironment
            : "Host=localhost;Port=15432;Username=postgres;Password=pgpass;Database=postgres";

    /// <summary>Null when a server answered, otherwise the reason the tests were skipped.</summary>
    internal static string? UnavailableReason => unavailableReason.Value;

    private static string? Probe()
    {
        try
        {
            using var connection = new NpgsqlConnection(ConnectionString);
            connection.Open();
            return null;
        }
        catch (Exception ex)
        {
            return $"No PostgreSQL at the test connection string - set {ConnectionStringVariable} or start the postgres:17 container. ({ex.Message})";
        }
    }
}
