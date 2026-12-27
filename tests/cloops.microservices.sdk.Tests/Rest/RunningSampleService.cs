using cloops.microservices.sdk.Tests.Startup;
using Xunit;

namespace cloops.microservices.sdk.Tests.Rest;

/// <summary>One running SampleService shared by a test class.</summary>
public sealed class RunningSampleService : IAsyncLifetime
{
    internal const string Secret = "s3cret";
    private readonly TestApp app = new(TestApp.SampleService, ("REST_API_SECRET", Secret), ("ASPNETCORE_ENVIRONMENT", "Production"));

    internal HttpClient Http => app.Http;
    internal IServiceProvider Services => app.Services;

    public Task InitializeAsync() => app.StartAsync();
    public async Task DisposeAsync() => await app.DisposeAsync();
}
