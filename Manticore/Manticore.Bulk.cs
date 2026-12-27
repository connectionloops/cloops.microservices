using System.Buffers;
using System.Text.Json;

namespace CLOOPS.microservices;

public sealed partial class Manticore
{
    private const int BatchDocuments = 1000;
    private const int BatchBytes = 8 * 1024 * 1024;
    private const int MaxFailures = 100;

    /// <inheritdoc/>
    public Task ReplaceAsync<T>(string table, T document, CancellationToken ct = default) where T : class
        => ReplaceManyAsync(table, [document], ct);

    /// <inheritdoc/>
    public async Task ReplaceManyAsync<T>(string table, IEnumerable<T> documents, CancellationToken ct = default) where T : class
    {
        var batch = new Batch();
        var failures = new List<ManticoreBulkFailure>();
        foreach (var document in documents)
        {
            batch.Add(table, document);
            if (!batch.IsFull) continue;
            await SendAsync(batch, 0, batch.Count, failures, ct).ConfigureAwait(false);
            batch.Clear();
        }

        await SendAsync(batch, 0, batch.Count, failures, ct).ConfigureAwait(false);
        if (failures.Count > 0) throw new ManticoreBulkException(failures, stoppedEarly: false);
    }

    // Manticore applies a batch as a whole or not at all, so halve a rejected one until the bad documents are isolated.
    private async Task SendAsync(Batch batch, int start, int end, List<ManticoreBulkFailure> failures, CancellationToken ct)
    {
        if (start == end) return;
        try
        {
            await PostAsync<Reply>("bulk", batch.Content(start, end), ct).ConfigureAwait(false);
        }
        catch (ManticoreException ex) when (ex.Rejected && end - start == 1)
        {
            failures.Add(new ManticoreBulkFailure(batch.Document(start), ex.Message));
            // Isolating a document takes several requests, and this many failures means the table does not fit them.
            if (failures.Count == MaxFailures) throw new ManticoreBulkException(failures, stoppedEarly: true);
        }
        catch (ManticoreException ex) when (end - start > 1 && (ex.Rejected || IsReset(ex)))
        {
            var middle = (start + end) / 2;
            await SendAsync(batch, start, middle, failures, ct).ConfigureAwait(false);
            await SendAsync(batch, middle, end, failures, ct).ConfigureAwait(false);
        }
    }

    // Manticore rejects a large batch before it has read all of it, and then resets the connection. In a real outage
    // the single document at the end of the halving is reset too, which ends the replace after a few requests.
    private static bool IsReset(ManticoreException ex) => ex.InnerException is HttpRequestException { InnerException: IOException };

    /// <summary>Documents serialized once into one NDJSON buffer, of which any range can be sent.</summary>
    private sealed class Batch
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private readonly List<(object Document, int End)> _lines = [];

        public int Count => _lines.Count;

        public bool IsFull => _lines.Count >= BatchDocuments || _buffer.WrittenCount >= BatchBytes;

        public object Document(int index) => _lines[index].Document;

        public void Add<T>(string table, T doc) where T : class
        {
            using (var writer = new Utf8JsonWriter(_buffer, new JsonWriterOptions { Encoder = ManticoreJson.Options.Encoder }))
                JsonSerializer.Serialize(writer, new { replace = new { table, doc } }, ManticoreJson.Options);
            _buffer.Write("\n"u8);
            _lines.Add((doc, _buffer.WrittenCount));
        }

        public HttpContent Content(int start, int end)
        {
            var from = start == 0 ? 0 : _lines[start - 1].End;
            var content = new ReadOnlyMemoryContent(_buffer.WrittenMemory[from.._lines[end - 1].End]);
            content.Headers.ContentType = new("application/x-ndjson");
            return content;
        }

        public void Clear()
        {
            _buffer.ResetWrittenCount();
            _lines.Clear();
        }
    }
}
