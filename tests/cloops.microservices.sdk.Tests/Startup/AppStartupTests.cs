using CLOOPS.microservices;
using CLOOPS.NATS;
using IdGen;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace cloops.microservices.sdk.Tests.Startup;

[Collection(AppCollection.Name)]
public class AppStartupTests
{
    private static readonly Type[] optionalServices =
        [typeof(IDB), typeof(ICloopsNatsClient), typeof(IDistributedCache), typeof(global::TigerBeetle.Client), typeof(IIdGenerator<long>)];

    [Fact]
    public async Task WithNothingConfigured_StartsAndRegistersNoOptionalService()
    {
        await using var app = new TestApp(GeneratedApp.Empty());
        await app.StartAsync();

        Assert.Equal("""{"status":"ok"}""", await app.Http.GetStringAsync("/healthz"));
        Assert.All(optionalServices, type => Assert.Null(app.Services.GetService(type)));
        Assert.NotNull(app.Services.GetService<HybridCache>());
    }

    [Fact]
    public async Task WithEverythingConfigured_RegistersEveryOptionalService()
    {
        await using var app = new TestApp(
            GeneratedApp.Empty(),
            ("CNSTR", "Server=127.0.0.1,1;Database=none"),
            ("NATS_URL", "nats://127.0.0.1:1"),
            ("REDIS_CONNECTION_STRING", "127.0.0.1:1"),
            ("TB_ADDRESSES", "127.0.0.1:1, 127.0.0.1:2"),
            ("ENABLE_SNOWFLAKE_ID", "true"),
            ("SNOWFLAKE_GENERATOR_ID", "7"),
            ("OTELENDPOINT", "http://127.0.0.1:1"));

        Assert.All(optionalServices, type => Assert.Single(app.App.builder.Services, s => s.ServiceType == type));
        Assert.Equal(7, app.App.appSettings.SnowflakeGeneratorId);
    }

    [Fact]
    public void SnowflakeWithoutAGeneratorId_StopsStartup()
    {
        var error = Assert.Throws<InvalidOperationException>(() => new TestApp(GeneratedApp.Empty(), ("ENABLE_SNOWFLAKE_ID", "true")));
        Assert.Contains("SNOWFLAKE_GENERATOR_ID", error.Message);
    }

    [Fact]
    public async Task Stop_CompletesRunAsync()
    {
        await using var app = new TestApp(GeneratedApp.Empty());
        var run = app.App.RunAsync();
        await app.App.host!.StopAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
