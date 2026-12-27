using System.Net;
using System.Net.Http.Headers;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class ObjectStorePresignTests
{
    private static readonly HttpClient http = new();
    private static readonly TimeSpan fiveMinutes = TimeSpan.FromMinutes(5);

    [MinioFact]
    public async Task Presigned_urls_round_trip_on_a_public_endpoint_that_differs_from_the_internal_one()
    {
        var (_, bucket) = await Minio.NewBucketAsync();
        // Same server under another host name, which is what a public ingress looks like to a browser.
        var publicEndpoint = $"http://localhost:{new Uri($"http://{Minio.Endpoint}").Port}";
        IObjectStore store = new S3ObjectStore(Minio.Settings(publicEndpoint));

        var put = await store.PresignPutAsync(bucket, "a b/é.txt", fiveMinutes, "text/plain", default);
        var get = await store.PresignGetAsync(bucket, "a b/é.txt", fiveMinutes, default);

        Assert.StartsWith(publicEndpoint + "/", put.AbsoluteUri);
        Assert.StartsWith(publicEndpoint + "/", get.AbsoluteUri);
        Assert.Equal(HttpStatusCode.OK, await UploadAsync(put, "text/plain"));
        Assert.Equal("hello", await http.GetStringAsync(get));
    }

    [MinioFact]
    public async Task A_presigned_upload_rejects_another_content_type()
    {
        var (store, bucket) = await Minio.NewBucketAsync();

        var put = await store.PresignPutAsync(bucket, "k", fiveMinutes, "image/png", default);

        Assert.Equal(HttpStatusCode.Forbidden, await UploadAsync(put, "text/html"));
    }

    [Theory]
    [InlineData("files.example.com", "https://files.example.com/b/k?")]
    [InlineData("http://files.example.com:9000", "http://files.example.com:9000/b/k?")]
    public async Task Presigning_needs_no_server_and_honours_the_endpoint_scheme(string publicEndpoint, string expected)
    {
        IObjectStore store = new S3ObjectStore(new BaseAppSettings
        {
            ObjectStoreEndpoint = "minio.internal:9000",
            ObjectStorePublicEndpoint = publicEndpoint,
            ObjectStoreAccessKey = "a",
            ObjectStoreSecretKey = "s",
            ObjectStoreUseSsl = true,
        });

        var url = await store.PresignGetAsync("b", "k", fiveMinutes, default);

        Assert.StartsWith(expected, url.AbsoluteUri);
        Assert.Contains("X-Amz-Algorithm=AWS4-HMAC-SHA256", url.Query);
        Assert.Contains("X-Amz-Expires=300", url.Query);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-60)]
    [InlineData(7 * 24 * 3600 + 1)]
    public async Task Presigning_rejects_a_validity_outside_zero_to_seven_days(int seconds)
    {
        IObjectStore store = new S3ObjectStore(Minio.Settings());
        var validFor = TimeSpan.FromSeconds(seconds);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.PresignGetAsync("b", "k", validFor));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.PresignPutAsync("b", "k", validFor));
    }

    [Fact]
    public async Task Presigning_for_exactly_seven_days_uses_signature_v4()
    {
        var url = await ((IObjectStore)new S3ObjectStore(Minio.Settings())).PresignGetAsync("b", "k", TimeSpan.FromDays(7));

        Assert.Contains("X-Amz-Algorithm=AWS4-HMAC-SHA256", url.Query);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task An_empty_key_is_rejected_rather_than_addressing_the_bucket(string? key)
    {
        IObjectStore store = new S3ObjectStore(Minio.Settings());

        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.PresignGetAsync("b", key!, fiveMinutes));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => store.PresignPutAsync("b", key!, fiveMinutes));
    }

    private static async Task<HttpStatusCode> UploadAsync(Uri url, string contentType)
    {
        using var content = new StringContent("hello");
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var response = await http.PutAsync(url, content);
        return response.StatusCode;
    }
}
