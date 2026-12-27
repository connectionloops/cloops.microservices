namespace CLOOPS.microservices;

/// <summary>
/// Typed access to Manticore Search over its HTTP API. Registered when <c>MANTICORE_URL</c> is set.
/// <para>
/// SQL is taken as an interpolated string and every <c>{value}</c> is escaped, so
/// <c>$"WHERE customer_id = {id}"</c> is safe. Do not put quotes around a <c>{value}</c>.
/// Write a table or column name held in a variable as <c>{table:name}</c>.
/// Columns map to properties by snake_case name: <c>created_at</c> is <c>CreatedAt</c>.
/// </para>
/// All methods throw <see cref="ManticoreException"/> when Manticore refuses a request or cannot be reached.
/// </summary>
public interface IManticore
{
    /// <summary>Runs a search and returns one page of rows with the total number of matches.</summary>
    /// <typeparam name="T">The row type. An <c>Id</c> property receives the document id when the columns include <c>id</c> or <c>*</c>.</typeparam>
    Task<ManticorePage<T>> SearchAsync<T>(ManticoreQuery query, CancellationToken ct = default) where T : class;

    /// <summary>
    /// Runs any <c>SELECT</c> and returns its rows. Manticore returns 20 rows unless the query has a <c>LIMIT</c>.
    /// </summary>
    /// <typeparam name="T">The row type. An <c>Id</c> property receives the document id when the columns include <c>id</c> or <c>*</c>.</typeparam>
    Task<IReadOnlyList<T>> QueryAsync<T>(FormattableString sql, CancellationToken ct = default) where T : class;

    /// <summary>Runs any other statement and returns the number of affected documents.</summary>
    Task<long> ExecuteAsync(FormattableString sql, CancellationToken ct = default);

    /// <summary>
    /// Inserts a document, or replaces the whole document that has the same <c>Id</c>.
    /// Without an <c>Id</c>, or with <c>0</c>, Manticore generates one and always inserts.
    /// </summary>
    Task ReplaceAsync<T>(string table, T document, CancellationToken ct = default) where T : class;

    /// <summary>
    /// Replaces many documents in batches. Rejected documents do not stop the others: once every document
    /// has been tried, a <see cref="ManticoreBulkException"/> lists each rejected one with its reason.
    /// It stops early after 100 rejected documents.
    /// </summary>
    Task ReplaceManyAsync<T>(string table, IEnumerable<T> documents, CancellationToken ct = default) where T : class;

    /// <summary>
    /// Changes some attributes of a document, for example <c>new { Status = "CLOSED" }</c>.
    /// Full-text (<c>text</c>) columns cannot be updated, only replaced.
    /// </summary>
    /// <returns>False when the document does not exist or already has these values.</returns>
    Task<bool> UpdateAsync(string table, long id, object attributes, CancellationToken ct = default);

    /// <summary>Deletes documents by id and returns how many existed.</summary>
    Task<long> DeleteAsync(string table, IReadOnlyCollection<long> ids, CancellationToken ct = default);

    /// <summary>
    /// Creates the table if it is missing, and adds any missing columns if it exists. Safe to run on every replica.
    /// </summary>
    /// <param name="table">The table name.</param>
    /// <param name="columns">Column names and Manticore types, without <c>id</c>.</param>
    /// <param name="options">Table options used on creation, for example <c>min_infix_len='2'</c>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True when this call added a column to an existing table, so its documents need a reindex.</returns>
    Task<bool> EnsureTableAsync(string table, (string Name, string Type)[] columns, string options = "", CancellationToken ct = default);
}
