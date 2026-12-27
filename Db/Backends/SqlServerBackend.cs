using System.Data.Common;
using DbUp;
using DbUp.Builder;
using Microsoft.Data.SqlClient;

namespace CLOOPS.microservices;

internal sealed class SqlServerBackend : DbBackend
{
    internal SqlServerBackend(string connectionString) : base(connectionString)
    {
        _ = new SqlConnectionStringBuilder(connectionString); // throws on an unknown key
    }

    internal override string TryMigrationLockSql => """
        DECLARE @result int;
        EXEC @result = sp_getapplock @Resource = N'cloops.microservices:migrations', @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0;
        SELECT CAST(IIF(@result >= 0, 1, 0) AS bit);
        """;

    internal override string TableExistsSql => "SELECT CAST(IIF(OBJECT_ID(@table, N'U') IS NULL, 0, 1) AS bit)";

    internal override DbConnection CreateConnection(Action<string>? onMessage)
    {
        var connection = new SqlConnection(ConnectionString);
        if (onMessage != null)
        {
            connection.InfoMessage += (_, e) => onMessage(e.Message);
        }
        return connection;
    }

    // Without retries, because SqlClient would silently replace a broken connection with one that holds no lock.
    internal override DbConnection CreateUnpooledConnection() =>
        new SqlConnection(new SqlConnectionStringBuilder(ConnectionString) { Pooling = false, ConnectRetryCount = 0 }.ConnectionString);

    internal override DbParameter ToNative(DbParameter parameter) => parameter;

    internal override UpgradeEngineBuilder DeployTo() => DeployChanges.To.SqlDatabase(ConnectionString);
}
