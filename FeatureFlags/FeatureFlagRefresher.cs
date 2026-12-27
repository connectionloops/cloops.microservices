using GrowthBook.MultiUser;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>
/// Reloads flag definitions in the background. A failed refresh keeps the last known definitions.
/// </summary>
internal sealed class FeatureFlagRefresher(
    GrowthBookClient client,
    ILogger<FeatureFlagRefresher> logger,
    TimeSpan interval) : BackgroundService
{
    private bool? healthy;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(interval);
        do
        {
            await RefreshAsync(stoppingToken).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        try
        {
            var result = await client.RefreshFeaturesAsync(ct).ConfigureAwait(false);
            Report(result.Success, result.ErrorMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Report(false, ex.Message);
        }
    }

    // Logs changes only, so an outage is one warning instead of one per interval.
    private void Report(bool success, string? error)
    {
        if (healthy == success)
        {
            return;
        }

        healthy = success;
        if (success)
        {
            logger.LogInformation("✅ Loaded feature flags from GrowthBook");
        }
        else
        {
            logger.LogWarning("⚠️ GrowthBook refresh failed, using last known flags or defaults: {Error}", error);
        }
    }
}
