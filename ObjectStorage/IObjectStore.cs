namespace CLOOPS.microservices;

/// <summary>Object storage on MinIO. Registered when <c>MINIO_ENDPOINT</c> and its two keys are set.</summary>
public interface IObjectStore
{
    /// <summary>Creates the bucket unless it already exists.</summary>
    Task EnsureBucketAsync(string bucket, CancellationToken ct = default);

    /// <summary>
    /// Stores <paramref name="content"/> from its current position, replacing any existing object.
    /// The stream may be non-seekable and of unknown length. It is left open.
    /// </summary>
    Task PutAsync(string bucket, string key, Stream content, string contentType = "application/octet-stream", CancellationToken ct = default);

    /// <summary>
    /// Opens an object for reading without buffering it, or returns null when it does not exist. Throws when the bucket does not exist.
    /// Dispose the stream: it holds a connection until then.
    /// </summary>
    Task<Stream?> GetAsync(string bucket, string key, CancellationToken ct = default);

    /// <summary>Returns an object's metadata, or null when it or its bucket does not exist.</summary>
    Task<ObjectInfo?> StatAsync(string bucket, string key, CancellationToken ct = default);

    /// <summary>Deletes an object. Does nothing when it does not exist.</summary>
    Task DeleteAsync(string bucket, string key, CancellationToken ct = default);

    /// <summary>Lists every object whose key starts with <paramref name="prefix"/>, fetching pages as it is enumerated.</summary>
    IAsyncEnumerable<ObjectInfo> ListAsync(string bucket, string prefix = "", CancellationToken ct = default);

    /// <summary>Signs a download URL on the public endpoint, valid for 1 second to 7 days. Makes no network call.</summary>
    Task<Uri> PresignGetAsync(string bucket, string key, TimeSpan validFor, CancellationToken ct = default);

    /// <summary>
    /// Signs an upload URL on the public endpoint, valid for 1 second to 7 days. Makes no network call.
    /// The uploader must send exactly <paramref name="contentType"/> as its <c>Content-Type</c>.
    /// </summary>
    Task<Uri> PresignPutAsync(string bucket, string key, TimeSpan validFor, string contentType = "application/octet-stream", CancellationToken ct = default);
}
