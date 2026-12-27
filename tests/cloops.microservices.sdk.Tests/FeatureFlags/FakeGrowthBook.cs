using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// A local HTTP server that answers the GrowthBook features API, ETags included, with whatever the test sets.
/// </summary>
internal sealed class FakeGrowthBook : IAsyncDisposable
{
    internal const string ClientKey = "sdk-test";

    private readonly WebApplication server;
    private int requests;

    private FakeGrowthBook(WebApplication server) => this.server = server;

    /// <summary>The <c>features</c> JSON object to serve, or null to answer 500.</summary>
    internal volatile string? Features;

    /// <summary>When set, requests hang until the client gives up.</summary>
    internal volatile bool Hang;

    internal int Requests => Volatile.Read(ref requests);

    internal string Url => server.Urls.Single();

    internal static async Task<FakeGrowthBook> StartAsync(string? features)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var fake = new FakeGrowthBook(builder.Build()) { Features = features };
        fake.server.MapGet($"/api/features/{ClientKey}", fake.AnswerAsync);
        await fake.server.StartAsync();
        return fake;
    }

    public ValueTask DisposeAsync() => server.DisposeAsync();

    private async Task<IResult> AnswerAsync(HttpContext http, CancellationToken ct)
    {
        Interlocked.Increment(ref requests);
        if (Hang)
        {
            await Task.Delay(Timeout.Infinite, ct);
        }

        if (Features is not { } features)
        {
            return Results.StatusCode(500);
        }

        var etag = $"\"{features.GetHashCode()}\"";
        if (http.Request.Headers.IfNoneMatch == etag)
        {
            return Results.StatusCode(304);
        }

        http.Response.Headers.ETag = etag;
        return Results.Text($$"""{"status":200,"features":{{features}}}""", "application/json");
    }
}
