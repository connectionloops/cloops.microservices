using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace cloops.microservices.sdk.Tests.Http;

/// <summary>A local HTTP server that stalls until <see cref="Release"/>, before its headers (/silent) or after them (/headers).</summary>
internal sealed class StallingServer : IAsyncDisposable
{
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly WebApplication server;

    private StallingServer()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        server = builder.Build();
        server.MapGet("/silent", async (HttpContext context) =>
        {
            await released.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsync("1");
        });
        server.MapGet("/headers", async (HttpContext context) =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.Body.FlushAsync();
            await released.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsync("1");
        });
    }

    internal Uri Silent => new(server.Urls.Single() + "/silent");

    internal Uri HeadersOnly => new(server.Urls.Single() + "/headers");

    internal static async Task<StallingServer> StartAsync()
    {
        var stalling = new StallingServer();
        await stalling.server.StartAsync();
        return stalling;
    }

    internal void Release() => released.TrySetResult();

    public async ValueTask DisposeAsync()
    {
        Release();
        await server.DisposeAsync();
    }
}
