using System.Net;
using System.Reflection;
using CLOOPS.microservices;
using CLOOPS.NATS;
using cloops.microservices.sdk.Tests.Startup;
using IdGen;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>Runs the real <see cref="App"/>.</summary>
[Collection(AppCollection.Name)]
public sealed class AppHostTests : IDisposable
{
    private readonly TestEnvironment environment = new();

    public AppHostTests() => environment.Set("NATS_URL", "nats://127.0.0.1:1");

    [Fact]
    public async Task NatsDownAtStartup_KeepsServingRestAndReportsNotReady()
    {
        await using var app = new TestApp(Assembly.GetEntryAssembly()!, ("NATS_URL", "nats://127.0.0.1:1"));
        await app.StartAsync();

        // Long enough for the first connection attempt to fail, which used to stop the host.
        await Task.Delay(1500);

        Assert.Equal(HttpStatusCode.OK, (await app.Http.GetAsync("/healthz")).StatusCode);
        var ready = await app.Http.GetAsync("/readyz");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("""{"ready":false,"reason":"nats not ready"}""", await ready.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task ShutdownWindow_FitsTheConsumerDrain_AndTheContainerOwnsNats()
    {
        environment.Set("ENABLE_NATS_CONSUMERS", "True");
        environment.Set("NATS_DRAIN_TIMEOUT_SECONDS", "50");
        var services = new App().builder.Services;
        await using var provider = services.BuildServiceProvider();

        Assert.Equal(TimeSpan.FromSeconds(60), provider.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout);
        Assert.Null(services.Single(s => s.ServiceType == typeof(ICloopsNatsClient)).ImplementationInstance);
    }

    [Theory]
    [InlineData("nats://localhost:4222", "nats://localhost:4222")]
    [InlineData("nats://me:s3cret@a:4222,tls://t0ken@b:4222", "nats://***@a:4222,tls://***@b:4222")]
    [InlineData("me:s3/cr@et@a:4222", "***@a:4222")]
    [InlineData("nats://u:p4ss,x@h:1", "nats://***@h:1")]
    [InlineData("nats://u:a,b@h:1, tls://v:c,d@i:2,nats://j:3", "nats://***@h:1, tls://***@i:2,nats://j:3")]
    public void NatsUrl_IsPrintedWithoutCredentials(string url, string printed) => Assert.Equal(printed, App.MaskUserInfo(url));

    [Fact]
    public async Task SnowflakeBurst_IsUniqueAcrossThreads()
    {
        environment.Set("ENABLE_SNOWFLAKE_ID", "True");
        environment.Set("SNOWFLAKE_GENERATOR_ID", "3");
        await using var provider = new App().builder.Services.BuildServiceProvider();
        var generator = provider.GetRequiredService<IIdGenerator<long>>();

        var ids = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            var mine = new long[20_000];
            for (var i = 0; i < mine.Length; i++)
            {
                mine[i] = generator.CreateId();
            }

            return mine;
        })));

        Assert.Equal(80_000, ids.SelectMany(x => x).Distinct().Count());
    }

    public void Dispose() => environment.Dispose();
}
