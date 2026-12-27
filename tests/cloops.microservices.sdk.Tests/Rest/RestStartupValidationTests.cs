using System.Net;
using cloops.microservices.sdk.Tests.Startup;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests.Rest;

/// <summary>Endpoint mistakes stop startup instead of failing on the first request.</summary>
[Collection(AppCollection.Name)]
public class RestStartupValidationTests
{
    [Theory]
    [InlineData("must start with '/'", typeof(string), null, "status")]
    [InlineData("must start with '/'", typeof(string), null, " ")]
    [InlineData("reserved by the SDK: GET /healthz", typeof(string), null, "/healthz")]
    [InlineData("reserved by the SDK: GET /READYZ", typeof(string), null, "/READYZ")]
    [InlineData("Duplicate REST endpoint mappings found: GET /a", typeof(string), null, "/a", "/A")]
    [InlineData("Duplicate REST endpoint mappings found: GET /a", typeof(string), null, "/a", "/a/")]
    [InlineData("Duplicate REST endpoint mappings found: GET /a/{x}", typeof(string), null, "/a/{x}", "/A/{y}")]
    [InlineData("Duplicate REST endpoint mappings found: GET /a/{x:int}", typeof(string), null, "/a/{x:int}", "/a/{y:int}")]
    [InlineData("reserved by the SDK: GET /healthz/", typeof(string), null, "/healthz/")]
    [InlineData("Unsupported REST endpoint parameter", typeof(string), typeof(int), "/a")]
    [InlineData("Unsupported REST endpoint return type 'Int32'", typeof(int), null, "/a")]
    [InlineData("Unsupported REST endpoint return type 'ValueTask'", typeof(ValueTask), null, "/a")]
    public void BadEndpoint_StopsStartup(string message, Type returnType, Type? parameter, params string[] paths)
    {
        var application = GeneratedApp.WithEndpoints(returnType, parameter is null ? [] : [parameter], paths);

        Assert.Contains(message, Assert.Throws<InvalidOperationException>(() => new TestApp(application)).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ProtectedEndpointWithoutASecret_StopsStartup(string secret)
    {
        await using var app = new TestApp(TestApp.SampleService, ("REST_API_SECRET", secret));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(app.StartAsync);
        Assert.Contains("REST_API_SECRET", error.Message);
    }

    [Fact]
    public void ConflictMessage_NamesBothEndpoints()
    {
        var application = GeneratedApp.WithEndpoints(typeof(string), [], "/a/{x}", "/a/{y}");

        var message = Assert.Throws<InvalidOperationException>(() => new TestApp(application)).Message;
        Assert.Matches(@"GET /a/\{x\} \(\S+\.Endpoints\.Handle\), GET /a/\{y\} \(\S+\.Endpoints\.Handle\)", message);
    }

    [Theory]
    [InlineData("/a/{x:int}", "/a/{y}", "/a/1")]
    [InlineData("/a/{x:int}", "/a/{y:alpha}", "/a/1")]
    [InlineData("/a/b", "/a/{y}", "/a/b")]
    [InlineData("/a/{x}", "/a/{*y}", "/a/1")]
    public async Task RoutesThatRoutingCanTellApart_StillStart(string first, string second, string request)
    {
        await using var app = new TestApp(GeneratedApp.WithEndpoints(typeof(string), [], first, second));
        await app.StartAsync();

        Assert.Equal("matched", await app.Http.GetStringAsync(request));
    }

    [Fact]
    public async Task DisabledRest_ListensNowhereAndNeedsNoSecret()
    {
        await using var app = new TestApp(TestApp.SampleService, ("ENABLE_REST_ENDPOINTS", "false"), ("ASPNETCORE_URLS", "http://127.0.0.1:0"));
        await app.StartAsync();

        Assert.Empty(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()?.Addresses ?? []);
    }

    [Fact]
    public async Task DisabledRest_IgnoresRouteConflicts()
    {
        await using var app = new TestApp(GeneratedApp.WithEndpoints(typeof(string), [], "/a/{x}", "/a/{y}"), ("ENABLE_REST_ENDPOINTS", "false"));
        await app.StartAsync();
    }

    [Fact]
    public async Task PortInUse_StopsStartupAndNamesThePort()
    {
        await using var first = new TestApp(GeneratedApp.Empty());
        await first.StartAsync();
        var port = first.App.host!.Urls.Select(url => new Uri(url)).First(url => url.Host != "127.0.0.1").Port;
        await using var second = new TestApp(GeneratedApp.Empty(), ("REST_PORT", $"{port}"));

        var error = await Assert.ThrowsAsync<IOException>(second.StartAsync);
        Assert.Contains($":{port}: address already in use", error.Message);
    }
}
