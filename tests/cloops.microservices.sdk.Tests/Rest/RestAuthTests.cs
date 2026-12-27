using System.Net;
using cloops.microservices.sdk.Tests.Startup;
using Microsoft.Extensions.DependencyInjection;
using SampleService.Rest;
using Xunit;

namespace cloops.microservices.sdk.Tests.Rest;

[Collection(AppCollection.Name)]
public class RestAuthTests(RunningSampleService sample) : IClassFixture<RunningSampleService>
{
    private const string Secret = RunningSampleService.Secret;

    [Theory]
    [InlineData($"Bearer {Secret}", null)]
    [InlineData($"bearer  {Secret}", null)]
    [InlineData(null, Secret)]
    [InlineData("Basic abc", Secret)]
    public async Task AcceptsTheSecretFromEitherHeader(string? authorization, string? secretHeader) =>
        Assert.Equal(HttpStatusCode.OK, await CallAsync(authorization, secretHeader));

    [Theory]
    [InlineData(null, null)]
    [InlineData("Bearer ", null)]
    [InlineData("Bearer wrong!", null)] // same length as the secret
    [InlineData($"Bearer {Secret}x", null)]
    [InlineData("Bearer S3CRET", null)]
    [InlineData(Secret, null)]
    [InlineData(null, "wrong!")]
    [InlineData("Bearer wrong!", Secret)] // the Authorization header wins
    public async Task RejectsAnythingElseWithoutCallingTheHandler(string? authorization, string? secretHeader)
    {
        var endpoints = sample.Services.GetRequiredService<SampleEndpoints>();
        var callsBefore = endpoints.SecretCalls;

        Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(authorization, secretHeader));
        Assert.Equal(callsBefore, endpoints.SecretCalls);
    }

    private async Task<HttpStatusCode> CallAsync(string? authorization, string? secretHeader)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/secret");
        if (authorization is not null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        if (secretHeader is not null) request.Headers.Add("X-CLOOPS-REST-SECRET", secretHeader);
        using var response = await sample.Http.SendAsync(request);
        return response.StatusCode;
    }
}
