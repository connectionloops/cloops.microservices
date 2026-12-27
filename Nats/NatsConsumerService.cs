using CLOOPS.NATS;
using Microsoft.Extensions.Hosting;

namespace CLOOPS.microservices;

/// <summary>
/// Runs the app's NATS consumers once NATS is connected and migrations are done, and drains them on shutdown.
/// </summary>
internal sealed class NatsConsumerService(
    ICloopsNatsClient client,
    MigrationGate migrations,
    BaseAppSettings appSettings,
    IHostApplicationLifetime lifetime,
    IServiceProvider sp) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The host stops services one by one. Following ApplicationStopping lets consumers drain while HTTP requests finish.
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        var ct = stopping.Token;
        try
        {
            await migrations.Completion.WaitAsync(ct).ConfigureAwait(false);
            while (!BaseUtil.IsNatsConnected(client))
            {
                await Task.Delay(BaseUtil.NatsConnectionPollInterval, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }

        await client.MapConsumers(sp, ct, [appSettings.AssemblyName]).ConfigureAwait(false);
    }
}
