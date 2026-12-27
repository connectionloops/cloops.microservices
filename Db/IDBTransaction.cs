using System.Data.Common;

namespace CLOOPS.microservices;

/// <summary>
/// Defines the functionality required to execute SQL commands within a transaction.
/// </summary>
public interface IDBTransaction : IAsyncDisposable
{
    /// <summary>
    /// Executes a SQL command (INSERT, UPDATE, DELETE) within the transaction and returns the number of affected rows.
    /// </summary>
    /// <param name="query">SQL command to execute.</param>
    /// <param name="parameters">Optional parameters to bind to the SQL command.</param>
    /// <param name="timeout">Command timeout in seconds.</param>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <returns>Number of rows affected by the command.</returns>
    Task<int> ExecuteNonQueryAsync(string query, DbParameter[]? parameters = null, int timeout = 30, CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a SQL query asynchronously within the transaction and streams the result set as strongly typed objects.
    /// </summary>
    /// <typeparam name="T">The result type that each row is mapped to.</typeparam>
    /// <param name="query">The SQL query to execute.</param>
    /// <param name="parameters">Optional parameters to bind to the SQL command.</param>
    /// <param name="timeout">Command timeout in seconds.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A streamed sequence of results of type <typeparamref name="T"/>.</returns>
    IAsyncEnumerable<T> ExecuteReadAsync<T>(string query, DbParameter[]? parameters = null, int timeout = 30, CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes a SQL query within the transaction and returns the first column of the first row.
    /// </summary>
    /// <typeparam name="T">Expected return type.</typeparam>
    /// <param name="query">SQL query to execute.</param>
    /// <param name="parameters">Optional parameters to bind to the SQL command.</param>
    /// <param name="timeout">Command timeout in seconds.</param>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <returns>The value converted to <typeparamref name="T"/>, or <c>default</c> when it is NULL or there is no row.</returns>
    Task<T?> ExecuteScalarAsync<T>(string query, DbParameter[]? parameters = null, int timeout = 30, CancellationToken cancellationToken = default);

    /// <summary>
    /// Commits the transaction asynchronously.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    Task CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Rolls back the transaction asynchronously.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    Task RollbackAsync(CancellationToken cancellationToken = default);
}
