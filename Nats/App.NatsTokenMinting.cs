using CLOOPS.NATS;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private void ConfigureNatsTokenMinting() => AddNatsTokenMinting(builder.Services, appSettings);

    internal static void AddNatsTokenMinting(IServiceCollection services, BaseAppSettings settings)
    {
        var hasSeed = !string.IsNullOrWhiteSpace(settings.NatsAccountSigningSeed);
        var hasPublicKey = !string.IsNullOrWhiteSpace(settings.NatsAccountPublicKey);
        if (!hasSeed && !hasPublicKey)
        {
            return;
        }

        if (!hasSeed || !hasPublicKey)
        {
            Log.Warning("⚠️ NATS token minting is off: {MissingVariable} is not set",
                hasSeed ? "NATS_ACCOUNT_PUBLIC_KEY" : "NATS_ACCOUNT_SIGNING_SEED");
            return;
        }

        services.AddSingleton<INatsTokenMintingService>(
            new NatsTokenMintingService(settings.NatsAccountSigningSeed, settings.NatsAccountPublicKey));
        Log.Information("✅ Configured NATS token minting");
    }
}
