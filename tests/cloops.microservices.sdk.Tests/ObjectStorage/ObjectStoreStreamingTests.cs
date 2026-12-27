using Amazon.S3.Model;
using CLOOPS.microservices;
using Xunit;
using Xunit.Abstractions;

namespace cloops.microservices.sdk.Tests;

/// <summary>Runs alone, because it measures the process heap.</summary>
[CollectionDefinition(nameof(ObjectStoreStreamingTests), DisableParallelization = true)]
[Collection(nameof(ObjectStoreStreamingTests))]
public class ObjectStoreStreamingTests(ITestOutputHelper output)
{
    private const long MiB = 1024 * 1024;

    [MinioFact]
    public async Task A_128_MiB_object_of_unknown_length_streams_both_ways_in_bounded_memory()
    {
        const long size = 128 * MiB + 7;
        var (store, bucket) = await Minio.NewBucketAsync();
        var source = new GeneratedStream(size);
        var before = GC.GetTotalMemory(forceFullCollection: true);

        await store.PutAsync(bucket, "big", source, "application/octet-stream", default);
        var (length, downloadPeak) = await VerifyAsync((await store.GetAsync(bucket, "big", default))!);

        output.WriteLine($"live heap growth: upload {(source.PeakHeap - before) / MiB} MiB, download {(downloadPeak - before) / MiB} MiB");
        Assert.Equal(size, length);
        Assert.InRange(source.PeakHeap - before, long.MinValue, 32 * MiB);
        Assert.InRange(downloadPeak - before, long.MinValue, 32 * MiB);
    }

    [MinioFact]
    public async Task A_large_file_is_stored_from_its_current_position_in_bounded_memory()
    {
        const long size = 128 * MiB;
        var (store, bucket) = await Minio.NewBucketAsync();
        await using var file = new FileStream(Path.GetTempFileName(), FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
        file.Write("skip"u8);
        await new GeneratedStream(size).CopyToAsync(file);
        file.Position = 4;
        var before = GC.GetTotalAllocatedBytes(precise: true);

        await store.PutAsync(bucket, "file", file, "application/octet-stream", default);

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        output.WriteLine($"allocated {allocated / MiB} MiB");
        Assert.InRange(allocated, 0, 32 * MiB);
        var (length, _) = await VerifyAsync((await store.GetAsync(bucket, "file", default))!);
        Assert.Equal(size, length);
    }

    [MinioFact]
    public async Task An_empty_stream_of_unknown_length_stores_an_empty_object()
    {
        var (store, bucket) = await Minio.NewBucketAsync();

        await store.PutAsync(bucket, "empty", new GeneratedStream(0), "text/plain", default);

        Assert.Equal(0, (await store.StatAsync(bucket, "empty", default))!.Size);
    }

    [MinioTheory]
    [InlineData(100)]
    [InlineData(12 * MiB)]
    public async Task A_stream_of_unknown_length_is_left_open(long size)
    {
        var (store, bucket) = await Minio.NewBucketAsync();
        var source = new GeneratedStream(size);

        await store.PutAsync(bucket, "k", source);

        Assert.False(source.IsDisposed);
        Assert.Equal(size, (await store.StatAsync(bucket, "k"))!.Size);
    }

    [MinioFact]
    public async Task Disposing_a_half_read_stream_releases_its_connection()
    {
        var (store, bucket) = await Minio.NewBucketAsync(maxConnections: 1);
        await store.PutAsync(bucket, "k", new GeneratedStream(12 * MiB), "application/octet-stream", default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        for (var i = 0; i < 10; i++)
        {
            await using var stream = await store.GetAsync(bucket, "k", timeout.Token);
            Assert.Equal(1, await stream!.ReadAsync(new byte[1], timeout.Token));
        }
    }

    [MinioFact]
    public async Task A_cancelled_upload_leaves_no_object_and_no_orphaned_parts()
    {
        var (store, bucket) = await Minio.NewBucketAsync();
        using var cancel = new CancellationTokenSource();
        var source = new GeneratedStream(64 * MiB) { OnHalfRead = cancel.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.PutAsync(bucket, "k", source, "application/octet-stream", cancel.Token));

        Assert.Null(await store.StatAsync(bucket, "k", default));
        using var s3 = S3ClientFactory.Create(Minio.Settings(), Minio.Endpoint);
        var pending = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket, Prefix = "k" });
        Assert.Empty(pending.MultipartUploads ?? []);
    }

    private static async Task<(long Length, long PeakHeap)> VerifyAsync(Stream stream)
    {
        await using var _ = stream;
        var buffer = new byte[81920];
        long position = 0, peak = 0, nextSample = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] != GeneratedStream.ByteAt(position + i)) Assert.Fail($"Wrong byte at {position + i}.");
            }
            position += read;
            if (position < nextSample) continue;
            peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true));
            nextSample += 16 * MiB;
        }
        return (position, peak);
    }
}
