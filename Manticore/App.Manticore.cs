using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    /// <summary>Registers <see cref="IManticore"/> when MANTICORE_URL is set.</summary>
    private void ConfigureManticore()
    {
        if (string.IsNullOrWhiteSpace(appSettings.ManticoreEndpoint)) return;

        var baseAddress = new Uri(appSettings.ManticoreEndpoint.Trim().TrimEnd('/') + "/");
        builder.Services.AddHttpClient(Manticore.ClientName, client =>
        {
            client.BaseAddress = baseAddress;
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddSingleton<IManticore, Manticore>();
        Log.Information("✅ Configured Manticore");
    }
}
