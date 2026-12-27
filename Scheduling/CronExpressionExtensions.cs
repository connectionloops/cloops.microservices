using Cronos;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices.Extensions;

/// <summary>
/// Contains extension methods for CronExpression
/// </summary>
public static class CronExpressionExtensions
{
    /// <summary>
    /// Waits for the next occurrence of the cron expression and never returns before it. It does not remember
    /// the previous occurrence, so it can repeat one when the clock is set back, even by milliseconds.
    /// <see cref="CronBackgroundService"/> does remember it; prefer that for new jobs.
    /// </summary>
    /// <param name="cronExpression">The cron expression to await</param>
    /// <param name="_logger">The logger to use</param>
    /// <param name="cronStr">The cron string to use</param>
    /// <param name="schedulerName">The name of scheduler for logging</param>
    /// <param name="stoppingToken">The stopping token to use</param>
    /// <returns>True if the next occurrence is found, false otherwise</returns>
    public static async Task<bool> AwaitUntilNextOccurrenceAsync(this CronExpression cronExpression, ILogger _logger, string cronStr, string schedulerName, CancellationToken stoppingToken)
    {
        while (cronExpression?.NextOccurrence(last: default, TimeProvider.System) is { } next)
        {
            _logger.LogDebug("[CronExpressionExtension]::{schedulerName}::Next occurrence scheduled for {nextRun}", schedulerName, next);
            if (await TimeProvider.System.DelayUntilAsync(next, stoppingToken))
            {
                return true;
            }
        }

        _logger.LogError("[CronExpressionExtension]::Cannot determine next cron occurrence: {cron}", cronStr);
        await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
        return false;
    }
}
