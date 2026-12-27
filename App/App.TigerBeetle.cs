using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    /// <summary>
    /// Adds TigerBeetle Client to DI
    /// </summary>
    private void ConfigureTigerBeetle(BaseAppSettings appSettings)
    {
        if (String.IsNullOrWhiteSpace(appSettings.TigerBeetleAddresses))
        {
            Log.Information("ℹ️ No TigerBeetle database configured");
            return;
        }

        var addresses = appSettings.TigerBeetleAddresses
            .Split(",", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        if (addresses.Length == 0)
        {
            Log.Warning("⚠️ No valid TigerBeetle addresses configured");
            return;
        }

        builder.Services.AddSingleton(_ =>
            new TigerBeetle.Client(appSettings.TigerBeetleClusterId, string.Join(",", addresses)));

        Log.Information("✅ Configured TigerBeetle client");
    }
}
