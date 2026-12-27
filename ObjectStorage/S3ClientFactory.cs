using Amazon.Runtime;
using Amazon.S3;

namespace CLOOPS.microservices;

/// <summary>Builds S3 clients with the settings MinIO needs.</summary>
internal static class S3ClientFactory
{
    private static readonly TimeSpan defaultTimeout = TimeSpan.FromSeconds(20);

    internal static AmazonS3Client Create(
        BaseAppSettings settings, string endpoint, int? maxConnections = null, TimeSpan? timeout = null) =>
        new AmazonS3Client(
            new BasicAWSCredentials(settings.ObjectStoreAccessKey, settings.ObjectStoreSecretKey),
            new AmazonS3Config
            {
                ServiceURL = ToUrl(endpoint, settings.ObjectStoreUseSsl),
                AuthenticationRegion = settings.ObjectStoreRegion,
                ForcePathStyle = true,
                HttpClientFactory = new TimeoutHttpClientFactory(timeout ?? defaultTimeout, maxConnections),
                // The SDK's default extra checksums are not understood by older MinIO releases.
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            });

    internal static string ToUrl(string endpoint, bool useSsl) =>
        endpoint.Contains("://", StringComparison.Ordinal) ? endpoint
        : useSsl ? $"https://{endpoint}"
        : $"http://{endpoint}";
}
