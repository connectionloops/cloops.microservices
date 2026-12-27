using GrowthBook;
using GrowthBook.Api;
using GrowthBook.MultiUser;
using GrowthBook.MultiUser.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private static readonly TimeSpan flagRefreshInterval = TimeSpan.FromSeconds(30);

    private void ConfigureFeatureFlags() => AddFeatureFlags(builder.Services, appSettings, flagRefreshInterval);

    internal static void AddFeatureFlags(IServiceCollection services, BaseAppSettings settings, TimeSpan refreshInterval)
    {
        if (string.IsNullOrWhiteSpace(settings.GrowthBookClientKey))
        {
            services.AddSingleton<IFeatureFlags, NoFeatureFlags>();
            Log.Information("ℹ️ Feature flags return defaults (GROWTHBOOK_CLIENT_KEY not set)");
            return;
        }

        services.AddHttpClient(ConfiguredClients.DefaultApiClient, http => http.Timeout = TimeSpan.FromSeconds(10));
        services.AddSingleton(sp => CreateGrowthBookClient(settings, sp.GetRequiredService<IHttpClientFactory>()));
        services.AddSingleton<IFeatureFlags, GrowthBookFeatureFlags>();
        services.AddSingleton<IHostedService>(sp => new FeatureFlagRefresher(
            sp.GetRequiredService<GrowthBookClient>(),
            sp.GetRequiredService<ILogger<FeatureFlagRefresher>>(),
            refreshInterval));
        Log.Information("✅ Configured feature flags from GrowthBook at {ApiHost}", settings.GrowthBookApiHost);
    }

    /// <summary>
    /// Builds the repository by hand because the SDK's own one opens a new, undisposed HttpClient per refresh.
    /// </summary>
    private static GrowthBookClient CreateGrowthBookClient(BaseAppSettings settings, IHttpClientFactory httpClients)
    {
        var config = new GrowthBookConfigurationOptions
        {
            ApiHost = settings.GrowthBookApiHost,
            ClientKey = settings.GrowthBookClientKey
        };
        var cache = new InMemoryFeatureCache(config.CacheExpirationInSeconds);
        var worker = new FeatureRefreshWorker(NullLogger<FeatureRefreshWorker>.Instance, httpClients, config, cache);
        var repository = new FeatureRepository(NullLogger<FeatureRepository>.Instance, cache, new NonEmptyFeatures(worker));
        return new GrowthBookClient(new Options { FeatureRepository = repository });
    }
}
