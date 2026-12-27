using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private void RegisterOutbox()
    {
        if (!appSettings.EnableOutbox)
        {
            builder.Services.AddSingleton<IOutbox, OutboxOff>();
            return;
        }

        if (string.IsNullOrEmpty(appSettings.ConnectionString) || string.IsNullOrEmpty(appSettings.NatsURL))
        {
            throw new InvalidOperationException("ENABLE_OUTBOX=True needs CNSTR and NATS_URL.");
        }

        builder.Services.AddSingleton<Outbox>();
        builder.Services.AddSingleton<IOutbox>(sp => sp.GetRequiredService<Outbox>());
        builder.Services.AddSingleton<OutboxMetrics>();
        builder.Services.AddHostedService<OutboxDispatcher>();
        Log.Information("✅ Registered outbox");
    }
}
