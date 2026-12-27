using System.Text.Json;
using System.Text.Json.Nodes;

namespace CLOOPS.microservices;

/// <summary>Default <see cref="IManticore"/> implementation.</summary>
/// <param name="httpClients">Factory that has a client named <see cref="ClientName"/>.</param>
public sealed partial class Manticore(IHttpClientFactory httpClients) : IManticore
{
    /// <summary>Name of the HTTP client used for all calls. Configure it to change the timeout or add headers.</summary>
    public const string ClientName = "manticore";

    /// <summary>
    /// Escapes user text so that a full-text query treats it as plain words. Use it for
    /// <see cref="ManticoreQuery.Match"/>, or inside a <c>MATCH({expression})</c> value.
    /// </summary>
    public static string EscapeMatch(string text) => ManticoreSql.EscapeMatch(text);

    /// <inheritdoc/>
    public async Task<ManticorePage<T>> SearchAsync<T>(ManticoreQuery query, CancellationToken ct = default) where T : class
    {
        var hits = await SelectAsync<T>(ManticoreSql.Search(query), ct).ConfigureAwait(false);
        return new ManticorePage<T>(ReadRows(hits), hits.Total);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<T>> QueryAsync<T>(FormattableString sql, CancellationToken ct = default) where T : class
        => ReadRows(await SelectAsync<T>(ManticoreSql.Render(sql), ct).ConfigureAwait(false));

    /// <inheritdoc/>
    public async Task<long> ExecuteAsync(FormattableString sql, CancellationToken ct = default)
        => (await RunAsync(ManticoreSql.Render(sql), ct).ConfigureAwait(false)).Total;

    /// <inheritdoc/>
    public async Task<bool> UpdateAsync(string table, long id, object attributes, CancellationToken ct = default)
    {
        var reply = await PostJsonAsync<Reply>("update", new { table, id, doc = attributes }, ct).ConfigureAwait(false);
        return reply.Result == "updated";
    }

    /// <inheritdoc/>
    public async Task<long> DeleteAsync(string table, IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => ids.Count == 0
            ? 0
            : (await RunAsync($"DELETE FROM {ManticoreSql.Name(table)} WHERE id IN ({ManticoreSql.Literal(ids)})", ct).ConfigureAwait(false)).Total;

    /// <inheritdoc/>
    public async Task<bool> EnsureTableAsync(
        string table, (string Name, string Type)[] columns, string options = "", CancellationToken ct = default)
    {
        var definitions = string.Join(", ", columns.Select(c => $"{ManticoreSql.Name(c.Name)} {c.Type}"));
        await RunAsync($"CREATE TABLE IF NOT EXISTS {ManticoreSql.Name(table)} ({definitions}) {options}", ct).ConfigureAwait(false);

        var existing = await ColumnNamesAsync(table, ct).ConfigureAwait(false);
        var changed = false;
        foreach (var (name, type) in columns.Where(c => !existing.Contains(c.Name)))
        {
            try
            {
                await RunAsync($"ALTER TABLE {table} ADD COLUMN {name} {type}", ct).ConfigureAwait(false);
                changed = true;
            }
            catch (ManticoreException ex) when (ex.Rejected)
            {
                // Another replica may have added it since we looked.
                if (!(await ColumnNamesAsync(table, ct).ConfigureAwait(false)).Contains(name)) throw;
            }
        }

        return changed;
    }

    private async Task<HashSet<string>> ColumnNamesAsync(string table, CancellationToken ct)
    {
        var reply = await RunAsync($"DESCRIBE {table}", ct).ConfigureAwait(false);
        return reply.Data!.Select(row => row["Field"].GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static List<T> ReadRows<T>(Hits<T> hits) where T : class
    {
        var id = ManticoreJson.Options.GetTypeInfo(typeof(T)).Properties.FirstOrDefault(p => p.Name == "id");
        var rows = new List<T>(hits.Rows.Count);
        foreach (var hit in hits.Rows)
        {
            // Aggregates have no id.
            if (hit.Id is { } value)
            {
                if (hit.Row is JsonObject json) json["id"] = value;
                else id?.Set?.Invoke(hit.Row, Convert.ChangeType(value, Nullable.GetUnderlyingType(id.PropertyType) ?? id.PropertyType));
            }

            rows.Add(hit.Row);
        }

        return rows;
    }
}
