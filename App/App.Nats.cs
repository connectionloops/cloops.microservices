using CLOOPS.NATS;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private void ConfigureNats()
    {
        if (!string.IsNullOrEmpty(appSettings.NatsURL))
        {
            // Built by the container, not here, so the container also disposes it at exit.
            builder.Services.AddSingleton<ICloopsNatsClient>(sp => new CloopsNatsClient(
                url: appSettings.NatsURL,
                name: appSettings.AssemblyName,
                creds: (!string.IsNullOrEmpty(appSettings.NatsCreds)) ? appSettings.NatsCreds : null,
                options: new CloopsNatsClientOptions
                {
                    MaxRetryAttempts = appSettings.NatsPublishMaxRetries,
                    LoggerFactory = new NatsClientLoggerFactory(sp.GetRequiredService<ILoggerFactory>()),
                    LogConnectionEvents = false, // NatsLifecycleService logs them
                }
            ));
            builder.Services.AddHostedService<NatsLifecycleService>();
            builder.Services.AddSingleton<INatsMetricsService, NatsMetricsService>();
            builder.Services.Configure<HostOptions>(options =>
            {
                // Leave time after the drain for background work to stop and NATS to flush.
                var needed = TimeSpan.FromSeconds(appSettings.EnableNatsConsumers ? appSettings.NatsDrainTimeoutSeconds + 10 : 0);
                options.ShutdownTimeout = options.ShutdownTimeout > needed ? options.ShutdownTimeout : needed;
            });
            Log.Information("✅ Configured NATS Client, Lifecycle Service, and Metrics Service");
        }
    }

    private void RegisterNatsConsumers()
    {
        if (string.IsNullOrEmpty(appSettings.NatsURL) || !appSettings.EnableNatsConsumers)
        {
            Log.Information("ℹ️ NATS consumers are disabled");
            return;
        }

        LogInvalidConsumers();
        builder.Services.AddHostedService<NatsConsumerService>();
        Log.Information("✅ Registered NATS consumers");
    }
}
