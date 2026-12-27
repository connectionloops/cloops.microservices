using System.Data.Common;
using System.Runtime.CompilerServices;
using Serilog;

namespace CLOOPS.microservices;

/// <summary>
/// One open connection, optionally in a transaction, and the commands that run on it.
/// </summary>
internal sealed class DbSession : IAsyncDisposable
{
    private readonly DbBackend _backend;
    private readonly DbConnection _connection;
    private DbTransaction? _transaction;
    private bool _hasUnfinishedCommand;

    private DbSession(DbBackend backend, DbConnection connection)
    {
        _backend = backend;
        _connection = connection;
    }

    internal static async Task<DbSession> OpenAsync(DbBackend backend, Action<string>? onMessage, CancellationToken cancellationToken)
    {
        var session = new DbSession(backend, backend.CreateConnection(onMessage));
        try
        {
            await session._connection.OpenAsync(cancellationToken);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    internal async Task BeginTransactionAsync(CancellationToken cancellationToken) =>
        _transaction = await _connection.BeginTransactionAsync(cancellationToken);

    internal async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (_hasUnfinishedCommand)
        {
            // PostgreSQL turns COMMIT into a silent ROLLBACK once a statement has failed; any other statement throws.
            await using var probe = CreateCommand("SELECT 1", timeout: 30);
            await probe.ExecuteScalarAsync(cancellationToken);
        }
        await _transaction!.CommitAsync(cancellationToken);
    }

    internal Task RollbackAsync(CancellationToken cancellationToken) => _transaction!.RollbackAsync(cancellationToken);

    internal async Task<int> NonQueryAsync(string query, DbParameter[]? parameters, int timeout, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(query, timeout);
        var finished = false;
        try
        {
            AddParameters(command, parameters);
            var affected = await command.ExecuteNonQueryAsync(cancellationToken);
            finished = true;
            return affected;
        }
        finally
        {
            _hasUnfinishedCommand |= !finished;
            command.Parameters.Clear();
        }
    }

    internal async Task<T?> ScalarAsync<T>(string query, DbParameter[]? parameters, int timeout, CancellationToken cancellationToken)
    {
        T? value = default;
        var isFirst = true;
        // Runs to the end rather than stopping at the first row, so an error later in the batch is still raised.
        await foreach (var reader in RowsAsync<DbDataReader>(query, parameters, timeout, _ => row => row, cancellationToken))
        {
            if (isFirst)
            {
                value = ColumnReader.ForScalar<T>(reader.GetFieldType(0))(reader, 0);
                isFirst = false;
            }
        }
        return value;
    }

    internal IAsyncEnumerable<T> ReadAsync<T>(string query, DbParameter[]? parameters, int timeout, CancellationToken cancellationToken) =>
        RowsAsync(query, parameters, timeout, RowMapper<T>.For, cancellationToken);

    /// <summary>Maps each row of the first result set, then drains the rest so their errors surface.</summary>
    private async IAsyncEnumerable<T> RowsAsync<T>(
        string query, DbParameter[]? parameters, int timeout, Func<DbDataReader, Func<DbDataReader, T>> mapperFor,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(query, timeout);
        DbDataReader? reader = null;
        var finished = false;
        var callerHasRow = false;
        try
        {
            AddParameters(command, parameters);
            reader = await command.ExecuteReaderAsync(cancellationToken);
            Func<DbDataReader, T>? map = null;
            while (await reader.ReadAsync(cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                map ??= mapperFor(reader);
                var row = map(reader);
                callerHasRow = true;
                yield return row;
                callerHasRow = false;
            }
            while (await reader.NextResultAsync(cancellationToken)) { }
            finished = true;
        }
        finally
        {
            try
            {
                if (reader != null && !finished)
                {
                    finished = await EarlyExit.StopOrDrainAsync(command, reader, callerHasRow, cancellationToken);
                }
            }
            finally
            {
                _hasUnfinishedCommand |= !finished;
                if (reader != null)
                {
                    await reader.DisposeAsync();
                }
                command.Parameters.Clear();
            }
        }
    }

    private DbCommand CreateCommand(string query, int timeout)
    {
        if (_transaction is { Connection: null })
        {
            // SqlClient drops a transaction that has ended and runs the command on its own.
            Log.Warning("⚠️ A statement runs outside its transaction, which has already ended. It is saved at once and cannot be rolled back");
        }

        var command = _connection.CreateCommand();
        command.CommandText = query;
        command.CommandTimeout = timeout;
        command.Transaction = _transaction;
        return command;
    }

    // Callers clear the collection after use: a parameter still owned by a command cannot be reused, e.g. for a retry.
    private void AddParameters(DbCommand command, DbParameter[]? parameters)
    {
        foreach (var parameter in parameters ?? [])
        {
            command.Parameters.Add(_backend.ToNative(parameter));
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_transaction != null)
            {
                await _transaction.DisposeAsync();
            }
        }
        finally
        {
            await _connection.DisposeAsync();
        }
    }
}
