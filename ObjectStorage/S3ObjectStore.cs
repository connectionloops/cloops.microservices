using System.IO.Pipelines;
using System.Net;
using System.Runtime.CompilerServices;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;

namespace CLOOPS.microservices;

/// <summary><see cref="IObjectStore"/> over the S3 API.</summary>
internal sealed class S3ObjectStore : IObjectStore
{
    private readonly AmazonS3Client s3;
    private readonly AmazonS3Client publicS3;
    private readonly TransferUtility uploads;

    internal S3ObjectStore(BaseAppSettings settings, int? maxConnections = null, TimeSpan? timeout = null)
    {
        s3 = S3ClientFactory.Create(settings, settings.ObjectStoreEndpoint, maxConnections, timeout);
        // The host is part of the signature, so public URLs must be signed for the public endpoint.
        publicS3 = string.IsNullOrWhiteSpace(settings.ObjectStorePublicEndpoint)
            ? s3
            : S3ClientFactory.Create(settings, settings.ObjectStorePublicEndpoint);
        uploads = new TransferUtility(s3);
    }

    public async Task EnsureBucketAsync(string bucket, CancellationToken ct)
    {
        // Look first: a service credential may use its bucket without being allowed to create one.
        try
        {
            await s3.HeadBucketAsync(new HeadBucketRequest { BucketName = bucket }, ct).ConfigureAwait(false);
            return;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }

        try
        {
            await s3.PutBucketAsync(bucket, ct).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "BucketAlreadyOwnedByYou") { }
    }

    public async Task PutAsync(string bucket, string key, Stream content, string contentType, CancellationToken ct)
    {
        // The SDK always closes a non-seekable stream, so hand it a wrapper that leaves the caller's open.
        await using var wrapper = content.CanSeek
            ? null
            : PipeReader.Create(content, new StreamPipeReaderOptions(bufferSize: 65536, leaveOpen: true)).AsStream();

        try
        {
            await uploads.UploadAsync(
                new TransferUtilityUploadRequest
                {
                    BucketName = bucket,
                    Key = key,
                    InputStream = wrapper ?? content,
                    ContentType = contentType,
                    AutoCloseStream = false,
                    AutoResetStreamPosition = false,
                },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ct.IsCancellationRequested)
        {
            // The SDK's clean-up can fail too, and would then hide the cancellation.
            throw new OperationCanceledException("The upload was cancelled.", ex, ct);
        }
    }

    public async Task<Stream?> GetAsync(string bucket, string key, CancellationToken ct)
    {
        try
        {
            var response = await s3.GetObjectAsync(bucket, key, ct).ConfigureAwait(false);
            return response.ResponseStream;
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode == "NoSuchKey")
        {
            return null;
        }
    }

    public async Task<ObjectInfo?> StatAsync(string bucket, string key, CancellationToken ct)
    {
        try
        {
            var head = await s3.GetObjectMetadataAsync(bucket, key, ct).ConfigureAwait(false);
            return new ObjectInfo(key, head.ContentLength, ToUtc(head.LastModified), head.ETag.Trim('"'), head.Headers.ContentType);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task DeleteAsync(string bucket, string key, CancellationToken ct) => s3.DeleteObjectAsync(bucket, key, ct);

    public async IAsyncEnumerable<ObjectInfo> ListAsync(
        string bucket, string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix };
        do
        {
            var page = await s3.ListObjectsV2Async(request, ct).ConfigureAwait(false);
            foreach (var item in page.S3Objects ?? [])
            {
                yield return new ObjectInfo(item.Key, item.Size ?? 0, ToUtc(item.LastModified), item.ETag.Trim('"'));
            }
            request.ContinuationToken = page.NextContinuationToken;
        } while (request.ContinuationToken is not null);
    }

    public Task<Uri> PresignGetAsync(string bucket, string key, TimeSpan validFor, CancellationToken ct) =>
        PresignAsync(HttpVerb.GET, bucket, key, validFor, contentType: null, ct);

    public Task<Uri> PresignPutAsync(string bucket, string key, TimeSpan validFor, string contentType, CancellationToken ct) =>
        PresignAsync(HttpVerb.PUT, bucket, key, validFor, contentType, ct);

    private async Task<Uri> PresignAsync(
        HttpVerb verb, string bucket, string key, TimeSpan validFor, string? contentType, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(key); // Without a key the URL would address the bucket itself.
        ArgumentOutOfRangeException.ThrowIfLessThan(validFor, TimeSpan.FromSeconds(1));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(validFor, TimeSpan.FromDays(7)); // The SDK would fall back to signature V2.
        ct.ThrowIfCancellationRequested();

        var url = await publicS3.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = bucket,
            Key = key,
            Verb = verb,
            Expires = DateTime.UtcNow + validFor,
            ContentType = contentType,
            Protocol = publicS3.Config.ServiceURL.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTP : Protocol.HTTPS,
        }).ConfigureAwait(false);
        return new Uri(url);
    }

    private static DateTimeOffset ToUtc(DateTime? value) => value?.ToUniversalTime() ?? default;
}
