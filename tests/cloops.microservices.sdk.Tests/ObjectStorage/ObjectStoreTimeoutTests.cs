using System.Net;
using Amazon.Runtime;
using CLOOPS.microservices;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Runs against a local fake server, with a short timeout given to the store.</summary>
public class ObjectStoreTimeoutTests
{
    private const int MiB = 1024 * 1024;
    private const string UploadStarted = "<InitiateMultipartUploadResult><UploadId>u</UploadId></InitiateMultipartUploadResult>";
    // Healthy fake answers must beat this even on a loaded machine.
    private static readonly TimeSpan timeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan hung = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_metadata_call_to_a_stalled_server_times_out()
    {
        var requests = 0;
        await using var server = await StartAsync(_ =>
        {
            Interlocked.Increment(ref requests);
            return Task.Delay(Timeout.Infinite);
        });

        await Assert.ThrowsAsync<AmazonClientException>(() => Store(server).StatAsync("b", "k").WaitAsync(hung));

        Assert.InRange(requests, 0, 1); // Retrying would multiply the wait.
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_response_that_stalls_after_its_headers_times_out(bool upload)
    {
        await using var server = await StartAsync(async context =>
        {
            await context.Response.WriteAsync("<Result>");
            await context.Response.Body.FlushAsync();
            await Task.Delay(Timeout.Infinite);
        });
        var store = Store(server);

        var call = upload
            ? store.PutAsync("b", "k", new GeneratedStream(12 * MiB))
            : store.ListAsync("b").ToListAsync().AsTask();

        await Assert.ThrowsAsync<AmazonClientException>(() => call.WaitAsync(hung));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancelled_upload_returns_even_when_the_server_ignores_the_abort(bool seekable)
    {
        var aborts = 0;
        using var cancel = new CancellationTokenSource();
        await using var server = await StartAsync(async context =>
        {
            if (context.Request.Method == "POST")
            {
                await context.Response.WriteAsync(UploadStarted);
                return;
            }
            if (context.Request.Method == "DELETE") Interlocked.Increment(ref aborts);
            cancel.CancelAfter(100);
            await Task.Delay(Timeout.Infinite);
        });
        Stream content = seekable ? new MemoryStream(new byte[40 * MiB]) : new GeneratedStream(40 * MiB);

        var upload = Store(server).PutAsync("b", "k", content, ct: cancel.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload.WaitAsync(hung));
        Assert.Equal(1, aborts);
    }

    [Fact]
    public async Task Slow_transfers_may_take_far_longer_than_the_timeout()
    {
        await using var server = await StartAsync(async context =>
        {
            if (context.Request.Method == "PUT")
            {
                var buffer = new byte[MiB];
                while (await context.Request.Body.ReadAsync(buffer) > 0) await Task.Delay(50);
                await Task.Delay(2 * timeout);
                context.Response.Headers.ETag = "\"x\"";
                return;
            }
            for (var i = 0; i < 6; i++)
            {
                await context.Response.Body.WriteAsync(new byte[10]);
                await context.Response.Body.FlushAsync();
                await Task.Delay(1000);
            }
        });
        var store = Store(server);

        await store.PutAsync("b", "k", new MemoryStream(new byte[8 * MiB]));
        await using var download = await store.GetAsync("b", "k");
        using var copy = new MemoryStream();
        await download!.CopyToAsync(copy);
        Assert.Equal(60, copy.Length);
    }

    private static IObjectStore Store(WebApplication server) => new S3ObjectStore(
        new BaseAppSettings { ObjectStoreEndpoint = server.Urls.First(), ObjectStoreAccessKey = "a", ObjectStoreSecretKey = "s" },
        timeout: timeout);

    private static async Task<WebApplication> StartAsync(RequestDelegate handler)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, 0);
            kestrel.Limits.MaxRequestBodySize = null;
            kestrel.Limits.MinRequestBodyDataRate = null;
        });
        // A stalled handler must not hold up disposal.
        builder.WebHost.UseShutdownTimeout(TimeSpan.Zero);
        var app = builder.Build();
        app.Run(handler);
        await app.StartAsync();
        return app;
    }
}
