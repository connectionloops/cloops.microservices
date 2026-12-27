using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using CLOOPS.microservices;
using DbUp.Builder;

namespace cloops.microservices.sdk.Tests;

/// <summary>A backend over in-memory rows, for driver interactions a real server cannot show.</summary>
internal sealed class FakeBackend(FakeConnection connection) : DbBackend("")
{
    internal override string TryMigrationLockSql => throw new NotSupportedException();
    internal override string TableExistsSql => throw new NotSupportedException();
    internal override DbConnection CreateConnection(Action<string>? onMessage) => connection;
    internal override DbConnection CreateUnpooledConnection() => throw new NotSupportedException();
    internal override DbParameter ToNative(DbParameter parameter) => parameter;
    internal override UpgradeEngineBuilder DeployTo() => throw new NotSupportedException();
}

/// <summary>Cannot begin a transaction; answers every query with the given result sets.</summary>
internal sealed class FakeConnection(params DataTable[] results) : DbConnection
{
    internal bool WasDisposed { get; private set; }
    internal int Cancels { get; set; }

    [AllowNull]
    public override string ConnectionString { get; set; } = "";
    public override string Database => "";
    public override string DataSource => "";
    public override string ServerVersion => "";
    public override ConnectionState State => ConnectionState.Open;
    public override void ChangeDatabase(string databaseName) { }
    public override void Close() { }
    public override void Open() { }
    protected override DbCommand CreateDbCommand() => new FakeCommand(this, results);
    protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new InvalidOperationException("begin failed");

    protected override void Dispose(bool disposing)
    {
        WasDisposed = true;
        base.Dispose(disposing);
    }
}

internal sealed class FakeCommand(FakeConnection connection, DataTable[] results) : DbCommand
{
    [AllowNull]
    public override string CommandText { get; set; } = "";
    public override int CommandTimeout { get; set; }
    public override CommandType CommandType { get; set; }
    public override bool DesignTimeVisible { get; set; }
    public override UpdateRowSource UpdatedRowSource { get; set; }
    protected override DbConnection? DbConnection { get; set; } = connection;
    protected override DbParameterCollection DbParameterCollection { get; } = new Microsoft.Data.SqlClient.SqlCommand().Parameters;
    protected override DbTransaction? DbTransaction { get; set; }
    public override void Cancel() => connection.Cancels++;
    public override int ExecuteNonQuery() => throw new NotSupportedException();
    public override object? ExecuteScalar() => throw new NotSupportedException();
    public override void Prepare() { }
    protected override DbParameter CreateDbParameter() => throw new NotSupportedException();
    protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => new DataTableReader(results);
}
