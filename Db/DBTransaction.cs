using System.Data.Common;

namespace CLOOPS.microservices;

/// <summary>
/// A database transaction on its own connection. Disposing it without a commit rolls it back.
/// </summary>
/// <remarks>
/// SqlClient (as of 8.0) has no asynchronous begin, commit or rollback, so on SQL Server those three calls block
/// the calling thread for one round trip each. On PostgreSQL they are truly asynchronous.
/// </remarks>
public class DBTransaction : IDBTransaction
{
    private readonly DbSession _session;
    private bool _disposed;

    internal DBTransaction(DbSession session)
    {
        _session = session;
    }

    /// <summary>Runs after a successful commit. Must not throw: the work is already saved.</summary>
    internal Action? Committed { get; set; }

    /// <inheritdoc/>
    public Task<int> ExecuteNonQueryAsync(string query, DbParameter[]? parameters = null, int timeout = 30, CancellationToken cancellationToken = default) =>
        Session.NonQueryAsync(query, parameters, timeout, cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<T> ExecuteReadAsync<T>(string query, DbParameter[]? parameters = null, int timeout = 30, CancellationToken cancellationToken = default) =>
        Session.ReadAsync<T>(query, parameters, timeout, cancellationToken);

    /// <inheritdoc/>
    public Task<T?> ExecuteScalarAsync<T>(string query, DbParameter[]? parameters = null, int timeout = 30, CancellationToken cancellationToken = default) =>
        Session.ScalarAsync<T>(query, parameters, timeout, cancellationToken);

    /// <inheritdoc/>
    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        await Session.CommitAsync(cancellationToken);
        Committed?.Invoke();
    }

    /// <inheritdoc/>
    public Task RollbackAsync(CancellationToken cancellationToken = default) => Session.RollbackAsync(cancellationToken);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            await _session.DisposeAsync();
        }
        GC.SuppressFinalize(this);
    }

    private DbSession Session
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _session;
        }
    }
}
