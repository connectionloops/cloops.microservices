using System.Data.Common;
using CLOOPS.microservices;

namespace cloops.microservices.sdk.Tests.Outbox;

/// <summary>The real database, with a hook before every statement, to fail or pause at an exact point.</summary>
internal sealed class InterceptedDb(IDB inner, Func<string, Task> before) : IDB
{
    internal const string Begin = "BEGIN";

    public string cnstr => inner.cnstr;

    public async Task<IDBTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        await before(Begin);
        return new Transaction(await inner.BeginTransactionAsync(cancellationToken), before);
    }

    public IAsyncEnumerable<T> ExecuteReadAsync<T>(string query, DbParameter[]? parameters, Action<string>? infoMessageCallback, int timeout, CancellationToken cancellationToken) =>
        inner.ExecuteReadAsync<T>(query, parameters, infoMessageCallback, timeout, cancellationToken);

    public Task<int> ExecuteNonQueryAsync(string query, DbParameter[]? parameters, Action<string>? infoMessageCallback, int timeout, CancellationToken cancellationToken) =>
        inner.ExecuteNonQueryAsync(query, parameters, infoMessageCallback, timeout, cancellationToken);

    public Task<T?> ExecuteScalarAsync<T>(string query, DbParameter[]? parameters, Action<string>? infoMessageCallback, int timeout, CancellationToken cancellationToken) =>
        inner.ExecuteScalarAsync<T>(query, parameters, infoMessageCallback, timeout, cancellationToken);

    public Task<T> RunInTransaction<T>(Func<IDBTransaction, Task<T>> action, CancellationToken cancellationToken) =>
        inner.RunInTransaction(action, cancellationToken);

    public Task<List<string>> ExecuteSQLScriptWithGo(string sqlScript, Action<string>? infoMessageCallback, int timeout, CancellationToken cancellationToken) =>
        inner.ExecuteSQLScriptWithGo(sqlScript, infoMessageCallback, timeout, cancellationToken);

    private sealed class Transaction(IDBTransaction inner, Func<string, Task> before) : IDBTransaction
    {
        public async Task<int> ExecuteNonQueryAsync(string query, DbParameter[]? parameters, int timeout, CancellationToken cancellationToken)
        {
            await before(query);
            return await inner.ExecuteNonQueryAsync(query, parameters, timeout, cancellationToken);
        }

        public async IAsyncEnumerable<T> ExecuteReadAsync<T>(string query, DbParameter[]? parameters, int timeout,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await before(query);
            await foreach (var row in inner.ExecuteReadAsync<T>(query, parameters, timeout, cancellationToken))
            {
                yield return row;
            }
        }

        public Task<T?> ExecuteScalarAsync<T>(string query, DbParameter[]? parameters, int timeout, CancellationToken cancellationToken) =>
            inner.ExecuteScalarAsync<T>(query, parameters, timeout, cancellationToken);

        public Task CommitAsync(CancellationToken cancellationToken) => inner.CommitAsync(cancellationToken);
        public Task RollbackAsync(CancellationToken cancellationToken) => inner.RollbackAsync(cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
