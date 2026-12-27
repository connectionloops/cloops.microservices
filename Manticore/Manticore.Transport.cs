using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CLOOPS.microservices;

public sealed partial class Manticore
{
    /// <summary>SELECT only, but returns the real total and native JSON types.</summary>
    private async Task<Hits<T>> SelectAsync<T>(string sql, CancellationToken ct)
        => (await PostAsync<SelectReply<T>>("sql", SqlForm(sql), ct).ConfigureAwait(false)).Hits!;

    /// <summary>Any statement. Returns the affected row count, and rows with all types flattened to text or numbers.</summary>
    private async Task<RawReply> RunAsync(string sql, CancellationToken ct)
        => (await PostAsync<RawReply[]>("sql?mode=raw", SqlForm(sql), ct).ConfigureAwait(false))[0];

    private Task<TReply> PostJsonAsync<TReply>(string path, object body, CancellationToken ct)
        => PostAsync<TReply>(path, JsonContent.Create(body, options: ManticoreJson.Options), ct);

    private static FormUrlEncodedContent SqlForm(string sql) => new([new("query", sql)]);

    private async Task<TReply> PostAsync<TReply>(string path, HttpContent content, CancellationToken ct)
    {
        try
        {
            using (content)
            using (var response = await httpClients.CreateClient(ClientName).PostAsync(path, content, ct).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    throw Failure(response.StatusCode, await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));

                var reply = await response.Content.ReadFromJsonAsync<TReply>(ManticoreJson.Options, ct).ConfigureAwait(false);
                // HTTP 200 is not success on its own: the body can still carry an error.
                var error = reply is RawReply[] results ? results.Select(r => r.Error).FirstOrDefault(HasText) : (reply as Reply)?.Error;
                return HasText(error) ? throw new ManticoreException(error!, rejected: true) : reply!;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new ManticoreException("Manticore is unreachable or timed out.", rejected: false, ex);
        }
        catch (JsonException ex)
        {
            throw new ManticoreException($"Manticore's reply could not be read: {ex.Message}", rejected: false, ex);
        }
    }

    private static bool HasText(string? value) => !string.IsNullOrEmpty(value);

    // The error is a string on the SQL and bulk endpoints, and { "reason": ... } on the others.
    private static ManticoreException Failure(HttpStatusCode status, string body)
    {
        string? reason = null;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("error", out var error))
                reason = error.ValueKind == JsonValueKind.Object && error.TryGetProperty("reason", out var text) ? text.ToString() : error.ToString();
        }
        catch (JsonException)
        {
            // Not from Manticore, for example a proxy error page.
        }

        return new ManticoreException(
            reason ?? $"Manticore returned HTTP {(int)status}.",
            rejected: reason is not null && status != HttpStatusCode.ServiceUnavailable);
    }

    private record Reply(string? Error, string? Result);

    private sealed record SelectReply<T>(string? Error, Hits<T>? Hits) : Reply(Error, null);

    private sealed record RawReply(string? Error, long Total, List<Dictionary<string, JsonElement>>? Data);

    private sealed record Hits<T>(long Total, [property: JsonPropertyName("hits")] List<Hit<T>> Rows);

    private sealed record Hit<T>([property: JsonPropertyName("_id")] long? Id, [property: JsonPropertyName("_source")] T Row);
}
