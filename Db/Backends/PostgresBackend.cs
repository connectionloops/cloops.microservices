using System.Collections.Concurrent;
using System.Data.Common;
using DbUp;
using DbUp.Builder;
using Npgsql;

namespace CLOOPS.microservices;

internal sealed class PostgresBackend : DbBackend
{
    // Shared per connection string, as SqlClient does with its pools, so creating a DB stays cheap.
    private static readonly ConcurrentDictionary<string, NpgsqlDataSource> dataSources = new();

    private readonly NpgsqlDataSource _dataSource;

    internal PostgresBackend(NpgsqlConnectionStringBuilder settings) : base(WithUtcSession(settings))
    {
        _dataSource = dataSources.GetOrAdd(ConnectionString, NpgsqlDataSource.Create);
    }

    // The key is arbitrary but fixed: "cloops" in ASCII. Advisory locks are scoped to the current database.
    internal override string TryMigrationLockSql => "SELECT pg_try_advisory_lock(x'636c6f6f7073'::bigint)";

    internal override string TableExistsSql => "SELECT to_regclass(@table) IS NOT NULL";

    internal override DbConnection CreateConnection(Action<string>? onMessage)
    {
        var connection = _dataSource.CreateConnection();
        if (onMessage != null)
        {
            connection.Notice += (_, e) => onMessage(e.Notice.MessageText);
        }
        return connection;
    }

    // KeepAlive stops load balancers from dropping the lock connection, which is idle while a migration runs.
    internal override DbConnection CreateUnpooledConnection() =>
        new NpgsqlConnection(new NpgsqlConnectionStringBuilder(ConnectionString) { Pooling = false, KeepAlive = 30 }.ConnectionString);

    internal override DbParameter ToNative(DbParameter parameter) => PostgresParameter.From(parameter);

    internal override UpgradeEngineBuilder DeployTo() => DeployChanges.To.PostgresqlDatabase(ConnectionString);

    // Conversions between timestamp and timestamptz use the session time zone; UTC makes them independent of the server.
    private static string WithUtcSession(NpgsqlConnectionStringBuilder settings)
    {
        settings.Timezone ??= "UTC";
        return settings.ConnectionString;
    }
}
