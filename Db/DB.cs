using System.Data.Common;
using System.Runtime.CompilerServices;

namespace CLOOPS.microservices;

/// <summary>
/// Executes SQL against SQL Server or PostgreSQL, chosen from the connection string. Cheap to create: connections are pooled.
/// </summary>
public partial class DB : IDB
{
    private readonly DbBackend _backend;

    /// <summary>
    /// Creates a <see cref="DB"/> for the given connection string.
    /// </summary>
    /// <param name="cnstr">
    /// PostgreSQL when it is a <c>postgres://</c> or <c>postgresql://</c> URI or has a <c>Host</c>, <c>Port</c> or
    /// <c>Username</c> key; SQL Server otherwise.
    /// </param>
    /// <exception cref="ArgumentException">The connection string is not valid for the database it selects.</exception>
    public DB(string cnstr) : this(DbBackend.For(cnstr))
    {
    }

    internal DB(DbBackend backend)
    {
        _backend = backend;
    }

    /// <inheritdoc/>
    public string cnstr => _backend.ConnectionString;

    /// <inheritdoc/>
    public async IAsyncEnumerable<T> ExecuteReadAsync<T>(
        string query,
        DbParameter[]? parameters = null,
        Action<string>? infoMessageCallback = null,
        int timeout = 30,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using var session = await DbSession.OpenAsync(_backend, infoMessageCallback, cancellationToken);
        await foreach (var row in session.ReadAsync<T>(query, parameters, timeout, cancellationToken))
        {
            yield return row;
        }
    }

    /// <inheritdoc/>
    public async Task<int> ExecuteNonQueryAsync(
        string query,
        DbParameter[]? parameters = null,
        Action<string>? infoMessageCallback = null,
        int timeout = 30,
        CancellationToken cancellationToken = default)
    {
        await using var session = await DbSession.OpenAsync(_backend, infoMessageCallback, cancellationToken);
        return await session.NonQueryAsync(query, parameters, timeout, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<T?> ExecuteScalarAsync<T>(
        string query,
        DbParameter[]? parameters = null,
        Action<string>? infoMessageCallback = null,
        int timeout = 30,
        CancellationToken cancellationToken = default)
    {
        await using var session = await DbSession.OpenAsync(_backend, infoMessageCallback, cancellationToken);
        return await session.ScalarAsync<T>(query, parameters, timeout, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IDBTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        var session = await DbSession.OpenAsync(_backend, null, cancellationToken);
        try
        {
            await session.BeginTransactionAsync(cancellationToken);
            return new DBTransaction(session);
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<T> RunInTransaction<T>(
        Func<IDBTransaction, Task<T>> action,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);

        await using var transaction = await BeginTransactionAsync(cancellationToken);
        try
        {
            var result = await action(transaction);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch
        {
            await TryRollbackAsync(transaction);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<List<string>> ExecuteSQLScriptWithGo(
        string sqlScript,
        Action<string>? infoMessageCallback = null,
        int timeout = 600,
        CancellationToken cancellationToken = default)
    {
        var results = new List<string>();
        await using var session = await DbSession.OpenAsync(_backend, infoMessageCallback, cancellationToken);
        foreach (var batch in SqlScriptBatches.Split(sqlScript))
        {
            await foreach (var row in session.ReadAsync<string>(batch, null, timeout, cancellationToken))
            {
                results.Add(row);
            }
        }
        return results;
    }

    private static async Task TryRollbackAsync(IDBTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // The failure that got us here is the one the caller needs; closing the connection rolls back anyway.
        }
    }
}
