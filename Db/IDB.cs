using System.Data.Common;

namespace CLOOPS.microservices;

/// <summary>
/// Defines the functionality required to execute SQL commands against the application's SQL Server or PostgreSQL database.
/// </summary>
public interface IDB
{
    /// <summary>
    /// Gets the connection string in the driver's own format; a <c>postgres://</c> URI is returned converted for Npgsql.
    /// </summary>
    public string cnstr { get; }

    /// <summary>
    /// Executes a SQL query asynchronously and streams the result set as strongly typed objects.
    /// </summary>
    /// <typeparam name="T">The result type that each row is mapped to.</typeparam>
    /// <param name="query">The SQL query to execute.</param>
    /// <param name="parameters">Optional parameters to bind to the SQL command.</param>
    /// <param name="infoMessageCallback">Callback used to surface server messages (SQL Server <c>PRINT</c>, PostgreSQL <c>NOTICE</c>).</param>
    /// <param name="timeout">Command timeout in seconds.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>A streamed sequence of results of type <typeparamref name="T"/>.</returns>
    IAsyncEnumerable<T> ExecuteReadAsync<T>(
        string query,
        DbParameter[]? parameters = null,
        Action<string>? infoMessageCallback = null,
        int timeout = 30,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Executes a SQL command (INSERT, UPDATE, DELETE) asynchronously and returns the number of affected rows.
    /// </summary>
    /// <param name="query">SQL command to execute.</param>
    /// <param name="parameters">Optional parameters to bind to the SQL command.</param>
    /// <param name="infoMessageCallback">Callback used to surface server messages (SQL Server <c>PRINT</c>, PostgreSQL <c>NOTICE</c>).</param>
    /// <param name="timeout">Command timeout in seconds.</param>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <returns>Number of rows affected by the command.</returns>
    Task<int> ExecuteNonQueryAsync(
        string query,
        DbParameter[]? parameters = null,
        Action<string>? infoMessageCallback = null,
        int timeout = 30,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Executes a SQL query asynchronously and returns the first column of the first row.
    /// </summary>
    /// <typeparam name="T">Expected return type.</typeparam>
    /// <param name="query">SQL query to execute.</param>
    /// <param name="parameters">Optional parameters to bind to the SQL command.</param>
    /// <param name="infoMessageCallback">Callback used to surface server messages (SQL Server <c>PRINT</c>, PostgreSQL <c>NOTICE</c>).</param>
    /// <param name="timeout">Command timeout in seconds.</param>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <returns>The value converted to <typeparamref name="T"/>, or <c>default</c> when it is NULL or there is no row.</returns>
    Task<T?> ExecuteScalarAsync<T>(
        string query,
        DbParameter[]? parameters = null,
        Action<string>? infoMessageCallback = null,
        int timeout = 30,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Begins a new database transaction asynchronously.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <returns>A database transaction object that can be used to execute commands atomically.</returns>
    Task<IDBTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes an action within a database transaction, committing on success and rolling back on failure.
    /// </summary>
    /// <typeparam name="T">The type of result returned by the action.</typeparam>
    /// <param name="action">The action to execute within the transaction.</param>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <returns>The result returned by the action.</returns>
    Task<T> RunInTransaction<T>(
        Func<IDBTransaction, Task<T>> action,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Executes a SQL script on one connection, splitting it into batches on lines that contain only <c>GO</c>.
    /// </summary>
    /// <param name="sqlScript">The full SQL script to execute.</param>
    /// <param name="infoMessageCallback">Callback used to surface server messages (SQL Server <c>PRINT</c>, PostgreSQL <c>NOTICE</c>).</param>
    /// <param name="timeout">Command timeout in seconds for each batch.</param>
    /// <param name="cancellationToken">Token used to cancel the operation.</param>
    /// <returns>The rows of each batch's first result set, as strings.</returns>
    Task<List<string>> ExecuteSQLScriptWithGo(string sqlScript, Action<string>? infoMessageCallback = null, int timeout = 600, CancellationToken cancellationToken = default);
}
