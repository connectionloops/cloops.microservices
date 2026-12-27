using System.Net.Http.Json;
using CLOOPS.microservices;
using GrowthBook.Api;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests.Http;

[Collection(AppCollection.Name)]
public sealed class HttpTimeoutTests : IDisposable
{
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(20);
    private readonly TestEnvironment environment = new();

    public HttpTimeoutTests()
    {
        environment.Set("NATS_URL", "");
        environment.Set("HTTP_TIMEOUT_SECONDS", "1");
    }

    [Theory]
    [InlineData("", 30)]
    [InlineData("7", 7)]
    public void EveryFactoryClient_GetsTheConfiguredTimeout(string value, int seconds)
    {
        environment.Set("HTTP_TIMEOUT_SECONDS", value);
        using var services = BuildServices(s => s.AddHttpClient("named"));
        var factory = services.GetRequiredService<IHttpClientFactory>();

        Assert.All(
            [factory.CreateClient(), factory.CreateClient("named"), factory.CreateClient("unregistered"), new Api(factory).NewClient()],
            client => Assert.Equal(TimeSpan.FromSeconds(seconds), client.Timeout));
    }

    [Fact]
    public async Task HungProvider_FailsWithATimeoutThatCannotBeMistakenForACancellation()
    {
        await using var server = await StallingServer.StartAsync();
        using var services = BuildServices();
        using var client = new Api(services.GetRequiredService<IHttpClientFactory>()).NewClient();

        await AssertTimesOut(client.GetAsync(server.Silent));
        await AssertTimesOut(client.GetAsync(server.HeadersOnly));
        await AssertTimesOut(client.GetFromJsonAsync<int>(server.HeadersOnly));

        using var cancelled = new CancellationTokenSource();
        var call = client.GetAsync(server.Silent, cancelled.Token);
        cancelled.Cancel();
        Assert.IsNotType<TimeoutException>((await Assert.ThrowsAsync<TaskCanceledException>(() => call)).InnerException);
    }

    [Fact]
    public async Task ServicesOwnTimeout_WinsOverTheDefault()
    {
        await using var server = await StallingServer.StartAsync();
        using var services = BuildServices(s => s.AddHttpClient("slow", client => client.Timeout = TestLimit));
        var factory = services.GetRequiredService<IHttpClientFactory>();
        using HttpClient slow = factory.CreateClient("slow"), overridden = new SlowApi(factory).NewClient(), standard = factory.CreateClient();

        var slowCalls = Task.WhenAll(slow.GetStringAsync(server.Silent), overridden.GetStringAsync(server.Silent));
        await AssertTimesOut(standard.GetAsync(server.Silent)); // started last, so the default has passed for all three
        server.Release();

        Assert.Equal(["1", "1"], await slowCalls);
    }

    [Fact]
    public async Task StreamedBody_IsNotLimited()
    {
        environment.Set("HTTP_TIMEOUT_SECONDS", "2"); // room for a busy machine to answer the headers in time
        await using var server = await StallingServer.StartAsync();
        using var services = BuildServices();
        using var client = services.GetRequiredService<IHttpClientFactory>().CreateClient();

        using var response = await client.GetAsync(server.HeadersOnly, HttpCompletionOption.ResponseHeadersRead);
        var body = response.Content.ReadAsStringAsync();
        await AssertTimesOut(client.GetAsync(server.Silent));
        server.Release();

        Assert.Equal("1", await body.WaitAsync(TestLimit));
    }

    [Fact]
    public void SdkClients_KeepTheirOwnTimeouts()
    {
        environment.Set("MANTICORE_URL", "http://localhost:9308");
        environment.Set("GROWTHBOOK_CLIENT_KEY", "key");
        using var services = BuildServices();
        var factory = services.GetRequiredService<IHttpClientFactory>();

        // Both are registered before the default.
        Assert.Equal(TimeSpan.FromSeconds(30), factory.CreateClient(Manticore.ClientName).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(10), factory.CreateClient(ConfiguredClients.DefaultApiClient).Timeout);
    }

    public void Dispose() => environment.Dispose();

    private static ServiceProvider BuildServices(Action<IServiceCollection>? register = null)
    {
        var services = new App((_, _) => "").builder.Services;
        register?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private static async Task AssertTimesOut(Task call) =>
        Assert.IsType<TimeoutException>((await Assert.ThrowsAsync<TaskCanceledException>(() => call.WaitAsync(TestLimit))).InnerException);

    private class Api(IHttpClientFactory factory) : BaseHttpService(factory)
    {
        public HttpClient NewClient() => CreateClient();
    }

    private sealed class SlowApi(IHttpClientFactory factory) : Api(factory)
    {
        protected override void ConfigureClient(HttpClient client) => client.Timeout = TestLimit;
    }
}
