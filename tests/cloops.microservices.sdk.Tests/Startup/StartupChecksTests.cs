using Microsoft.Extensions.DependencyInjection;
using SampleService.Services.Http;
using Xunit;

namespace cloops.microservices.sdk.Tests.Startup;

/// <summary>Classes and methods that the conventions leave out are named in the startup log.</summary>
[Collection(AppCollection.Name)]
public class StartupChecksTests
{
    [Theory]
    [InlineData("True", 1)]
    [InlineData("False", 0)]
    public async Task ConsumerWithAWrongSignature_IsLogged_WhenConsumersAreOn(string enabled, int expected)
    {
        var messages = await StartAsync(_ => { }, ("NATS_URL", "nats://127.0.0.1:1"), ("ENABLE_NATS_CONSUMERS", enabled));

        Assert.Equal(expected, messages.Count(m => m.StartsWith("Error: ❌ Consumer \"ConsumerController\".\"Invalid\" for \"sample.invalid\" does not start: ")));
        Assert.DoesNotContain(messages, m => m.Contains("sample.valid"));
    }

    [Fact]
    public async Task UnregisteredHttpService_IsLogged_ButNoneThatTheAppRegisteredAndNoModel()
    {
        var messages = await StartAsync(services => services.AddHttpClient<TypedClient>());

        var message = Assert.Single(messages, m => m.Contains("Services.Http"));
        Assert.Equal("Warning: ⚠️ \"SampleService.Services.Http.ForgottenApi\" is not registered: inherit BaseHttpService, or register it yourself", message);
    }

    private static async Task<string[]> StartAsync(Action<IServiceCollection> register, params (string, string)[] environment)
    {
        await using var app = new TestApp(TestApp.SampleService, [("REST_API_SECRET", "s3cret"), .. environment]);
        register(app.App.builder.Services);
        using var log = new SerilogCapture(); // after the App constructor, which sets its own logger
        await app.StartAsync();
        return [.. log.Messages];
    }
}
