using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// The MinIO server the object storage tests run against. Point <c>CLOOPS_TEST_MINIO_ENDPOINT</c> at
/// one with these credentials, or start the container the default endpoint expects:
/// <code>
/// docker run -d --name cloops-minio -p 127.0.0.1:19000:9000 --tmpfs /data \
///   -e MINIO_ROOT_USER=cloops-test -e MINIO_ROOT_PASSWORD=cloops-test-secret \
///   cleanstart/minio:latest server /data
/// </code>
/// </summary>
internal static class Minio
{
    private const string EndpointVariable = "CLOOPS_TEST_MINIO_ENDPOINT";

    internal static string Endpoint =>
        Environment.GetEnvironmentVariable(EndpointVariable) is { Length: > 0 } endpoint ? endpoint : "127.0.0.1:19000";

    private static readonly Lazy<string?> unavailableReason = new(Probe);

    internal static string? UnavailableReason => unavailableReason.Value;

    internal static BaseAppSettings Settings(string publicEndpoint = "") => new()
    {
        ObjectStoreEndpoint = Endpoint,
        ObjectStorePublicEndpoint = publicEndpoint,
        ObjectStoreAccessKey = "cloops-test",
        ObjectStoreSecretKey = "cloops-test-secret",
        ObjectStoreUseSsl = false,
    };

    /// <summary>A store and a fresh bucket, so tests never see each other's objects.</summary>
    internal static async Task<(IObjectStore Store, string Bucket)> NewBucketAsync(int? maxConnections = null)
    {
        IObjectStore store = new S3ObjectStore(Settings(), maxConnections);
        var bucket = $"test-{Guid.NewGuid():N}";
        await store.EnsureBucketAsync(bucket, default);
        return (store, bucket);
    }

    private static string? Probe()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            // Task.Run keeps xUnit's synchronization context out of the blocking wait.
            Task.Run(() => new S3ObjectStore(Settings()).StatAsync("probe", "probe", timeout.Token)).GetAwaiter().GetResult();
            return null;
        }
        catch (Exception ex)
        {
            return $"No MinIO at {Endpoint} - set {EndpointVariable} or start the container. ({ex.GetType().Name})";
        }
    }
}

/// <summary>A fact that skips when no MinIO server is reachable.</summary>
public sealed class MinioFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute, skipping the test when no MinIO server answers.</summary>
    public MinioFactAttribute()
    {
        if (Minio.UnavailableReason is { } reason) Skip = reason;
    }
}

/// <inheritdoc cref="MinioFactAttribute"/>
public sealed class MinioTheoryAttribute : TheoryAttribute
{
    /// <summary>Creates the attribute, skipping the test when no MinIO server answers.</summary>
    public MinioTheoryAttribute()
    {
        if (Minio.UnavailableReason is { } reason) Skip = reason;
    }
}
