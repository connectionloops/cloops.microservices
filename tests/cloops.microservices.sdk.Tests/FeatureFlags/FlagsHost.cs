using System.Diagnostics;
using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// A host with only the feature flags registered, refreshing every 50 ms.
/// </summary>
internal sealed class FlagsHost : IAsyncDisposable
{
    private readonly IHost host;

    private readonly WarningLog warnings;

    private FlagsHost(IHost host, WarningLog warnings) => (this.host, this.warnings) = (host, warnings);

    internal IReadOnlyCollection<string> Warnings => warnings.Messages;

    internal IFeatureFlags Flags => host.Services.GetRequiredService<IFeatureFlags>();

    internal static async Task<FlagsHost> StartAsync(string apiHost)
    {
        var builder = Host.CreateEmptyApplicationBuilder(null);
        var warnings = new WarningLog();
        builder.Logging.ClearProviders().AddProvider(warnings);
        App.AddFeatureFlags(
            builder.Services,
            new BaseAppSettings { GrowthBookClientKey = FakeGrowthBook.ClientKey, GrowthBookApiHost = apiHost },
            TimeSpan.FromMilliseconds(50));
        var host = builder.Build();
        await host.StartAsync();
        return new FlagsHost(host, warnings);
    }

    internal static async Task WaitUntilAsync(Func<bool> condition)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(10), "Timed out waiting for the condition.");
            await Task.Delay(10);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await host.StopAsync();
        host.Dispose();
    }
}
