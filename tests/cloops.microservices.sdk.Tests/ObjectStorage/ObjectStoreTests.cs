using System.Text;
using Amazon.S3;
using CLOOPS.microservices;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class ObjectStoreTests
{
    [MinioFact]
    public async Task Put_then_get_and_stat_return_what_was_stored()
    {
        var (store, bucket) = await Minio.NewBucketAsync();
        const string key = "reports/a b+c&d=é.txt";

        await store.PutAsync(bucket, key, Content("hello"), "text/plain", default);

        Assert.Equal("hello", await ReadAsync(await store.GetAsync(bucket, key, default)));
        var info = await store.StatAsync(bucket, key, default);
        Assert.NotNull(info);
        Assert.Equal((key, 5L, "text/plain"), (info.Key, info.Size, info.ContentType));
        Assert.DoesNotContain('"', info.ETag);
        Assert.Equal(TimeSpan.Zero, info.LastModified.Offset);
        Assert.InRange(info.LastModified, DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
    }

    [MinioFact]
    public async Task Put_starts_at_the_current_position_and_leaves_the_stream_open()
    {
        var (store, bucket) = await Minio.NewBucketAsync();
        var content = Content("skip-keep");
        content.Position = 5;

        await store.PutAsync(bucket, "k", content, "text/plain", default);

        Assert.True(content.CanRead);
        Assert.Equal("keep", await ReadAsync(await store.GetAsync(bucket, "k", default)));
    }

    [MinioFact]
    public async Task A_missing_object_is_null_and_deleting_it_is_harmless()
    {
        var (store, bucket) = await Minio.NewBucketAsync();

        Assert.Null(await store.GetAsync(bucket, "missing", default));
        Assert.Null(await store.StatAsync(bucket, "missing", default));
        await store.DeleteAsync(bucket, "missing", default);
    }

    [MinioFact]
    public async Task Reading_from_a_missing_bucket_throws_rather_than_looking_like_a_missing_object()
    {
        IObjectStore store = new S3ObjectStore(Minio.Settings());

        var ex = await Assert.ThrowsAsync<AmazonS3Exception>(() => store.GetAsync("no-such-bucket-here", "k", default));

        Assert.Equal("NoSuchBucket", ex.ErrorCode);
        Assert.Null(await store.StatAsync("no-such-bucket-here", "k", default)); // HEAD carries no reason
    }

    [MinioFact]
    public async Task Delete_removes_the_object()
    {
        var (store, bucket) = await Minio.NewBucketAsync();
        await store.PutAsync(bucket, "k", Content("x"), "text/plain", default);

        await store.DeleteAsync(bucket, "k", default);

        Assert.Null(await store.StatAsync(bucket, "k", default));
    }

    [MinioFact]
    public async Task List_returns_every_page_under_the_prefix_only()
    {
        var (store, bucket) = await Minio.NewBucketAsync();
        await store.PutAsync(bucket, "other/1", Content("x"), "text/plain", default);
        // One more than the server's page of 1000.
        await Parallel.ForAsync(0, 1001, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, ct) =>
            await store.PutAsync(bucket, $"in/{i:D4}", Content("x"), "text/plain", ct));

        var keys = await store.ListAsync(bucket, "in/", default).Select(o => o.Key).ToListAsync();

        Assert.Equal(Enumerable.Range(0, 1001).Select(i => $"in/{i:D4}"), keys);
        Assert.Empty(await store.ListAsync(bucket, "nothing/", default).ToListAsync());
    }

    [MinioFact]
    public async Task EnsureBucket_can_be_repeated_and_raced()
    {
        IObjectStore store = new S3ObjectStore(Minio.Settings());
        var bucket = $"test-{Guid.NewGuid():N}";

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => store.EnsureBucketAsync(bucket, default)));
        await store.EnsureBucketAsync(bucket, default);

        Assert.Empty(await store.ListAsync(bucket, "", default).ToListAsync());
    }

    private static MemoryStream Content(string text) => new(Encoding.UTF8.GetBytes(text));

    private static async Task<string> ReadAsync(Stream? stream)
    {
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
