using System.Net;
using System.Net.Http.Json;
using cloops.microservices.sdk.Tests.Startup;
using Microsoft.Extensions.DependencyInjection;
using SampleService.Rest;
using Xunit;

namespace cloops.microservices.sdk.Tests.Rest;

/// <summary>SampleService's endpoints, called over a real port.</summary>
[Collection(AppCollection.Name)]
public class RestEndpointTests(RunningSampleService sample) : IClassFixture<RunningSampleService>
{
    [Theory]
    [InlineData("/text", HttpStatusCode.OK, "text/plain", "hello rest")]
    [InlineData("/task-text", HttpStatusCode.OK, "text/plain", "later")]
    [InlineData("/object", HttpStatusCode.OK, "application/json", """{"id":1,"displayName":"one"}""")]
    [InlineData("/task-item", HttpStatusCode.OK, "application/json", """{"id":2,"displayName":"two"}""")]
    [InlineData("/result", HttpStatusCode.Accepted, "application/json", "\"queued\"")]
    [InlineData("/task-result", HttpStatusCode.Conflict, null, "")]
    [InlineData("/void", HttpStatusCode.NoContent, null, "")]
    [InlineData("/task", HttpStatusCode.NoContent, null, "")]
    [InlineData("/null", HttpStatusCode.NoContent, null, "")]
    [InlineData("/void-status", HttpStatusCode.Accepted, null, "")]
    [InlineData("/task-body", HttpStatusCode.OK, null, "own body")]
    [InlineData("/unflushed-body", HttpStatusCode.OK, null, "not flushed")]
    [InlineData("/static", HttpStatusCode.OK, "text/plain", "static")]
    [InlineData("/items/42", HttpStatusCode.OK, "text/plain", "42")]
    [InlineData("/items/x", HttpStatusCode.NotFound, null, "")]
    [InlineData("/unknown", HttpStatusCode.NotFound, null, "")]
    [InlineData("/echo", HttpStatusCode.MethodNotAllowed, null, "")]
    public async Task ReturnValueBecomesTheResponse(string path, HttpStatusCode status, string? contentType, string body)
    {
        using var response = await sample.Http.GetAsync(path);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(body, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("DELETE")]
    [InlineData("GET")]
    [InlineData("HEAD")]
    [InlineData("OPTIONS")]
    [InlineData("PATCH")]
    [InlineData("PUT")]
    public async Task OneHandlerCanServeManyVerbs(string verb)
    {
        using var response = await sample.Http.SendAsync(new HttpRequestMessage(new HttpMethod(verb), "/verb"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(verb, Assert.Single(response.Headers.GetValues("X-Verb")));
    }

    [Fact]
    public async Task HandlerReadsThePostedBody()
    {
        using var response = await sample.Http.PostAsJsonAsync("/echo", new Item(9, "nine"));

        Assert.Equal(new Item(9, "nine"), await response.Content.ReadFromJsonAsync<Item>());
    }

    [Fact]
    public async Task HandlerException_IsA500AndTheServerKeepsServing()
    {
        using var response = await sample.Http.GetAsync("/throws");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("boom", await response.Content.ReadAsStringAsync());
        Assert.Equal("hello rest", await sample.Http.GetStringAsync("/text"));
    }

    [Fact]
    public async Task ClientDisconnect_CancelsTheHandlersToken()
    {
        var endpoints = sample.Services.GetRequiredService<SampleEndpoints>();
        using var disconnect = new CancellationTokenSource();
        var request = sample.Http.GetAsync("/wait", disconnect.Token);
        await endpoints.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await disconnect.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        await endpoints.Aborted.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void EndpointClassAndItsInterfaceAreOneInstance() =>
        Assert.Same(sample.Services.GetRequiredService<SampleEndpoints>(), sample.Services.GetRequiredService<ISampleEndpoints>());
}
