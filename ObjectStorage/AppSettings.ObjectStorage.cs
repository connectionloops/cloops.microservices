using CLOOPS.microservices;

public partial class BaseAppSettings
{
    /// <summary>MinIO endpoint, <c>host:port</c> or a URL. Object storage is off when empty.</summary>
    public string ObjectStoreEndpoint { get; init; } = Environment.GetEnvironmentVariable("MINIO_ENDPOINT") ?? "";

    /// <summary>Endpoint written into presigned URLs. Defaults to <see cref="ObjectStoreEndpoint"/>.</summary>
    public string ObjectStorePublicEndpoint { get; init; } = Environment.GetEnvironmentVariable("MINIO_PUBLIC_ENDPOINT") ?? "";

    /// <summary>MinIO access key.</summary>
    public string ObjectStoreAccessKey { get; init; } = Environment.GetEnvironmentVariable("MINIO_ACCESS_KEY") ?? "";

    /// <summary>MinIO secret key.</summary>
    public string ObjectStoreSecretKey { get; init; } = Environment.GetEnvironmentVariable("MINIO_SECRET_KEY") ?? "";

    /// <summary>Region that requests are signed for. Must match the server's. Defaults to MinIO's own default.</summary>
    public string ObjectStoreRegion { get; init; } =
        Environment.GetEnvironmentVariable("MINIO_REGION") is { Length: > 0 } region ? region : "us-east-1";

    /// <summary>Whether to use TLS for an endpoint given without a scheme. Defaults to true.</summary>
    public bool ObjectStoreUseSsl { get; init; } = EnvironmentVariable.ReadFlag("MINIO_USE_SSL", true);
}
