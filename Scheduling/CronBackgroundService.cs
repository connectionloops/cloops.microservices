using Cronos;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>
/// Base class for a job that runs on a cron schedule, in the pod's local time zone.
/// Runs never overlap: occurrences that pass while <see cref="RunAsync"/> is busy are skipped.
/// An exception is logged and the job continues with the next occurrence.
/// </summary>
/// <example>
/// <code>
/// public sealed class NightlyCleanup(AppSettings settings, ILogger&lt;NightlyCleanup&gt; logger)
///     : CronBackgroundService(settings.NightlyCleanupCron, logger)
/// {
///     protected override Task RunAsync(CancellationToken ct) =&gt; CleanupAsync(ct);
/// }
/// </code>
/// </example>
public abstract class CronBackgroundService : BackgroundService
{
    private readonly CronExpression? schedule;
    private readonly ILogger logger;
    private readonly string name;

    /// <summary>Creates the job. An invalid <paramref name="cron"/> throws, which fails host startup.</summary>
    /// <param name="cron">Five fields, or six with seconds first. Null or blank disables the job.</param>
    /// <param name="logger">Logger for the schedule and for failed runs.</param>
    protected CronBackgroundService(string? cron, ILogger logger)
    {
        this.logger = logger;
        name = GetType().Name;
        schedule = string.IsNullOrWhiteSpace(cron) ? null : BaseUtil.GetCronExpression(cron);
    }

    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Runs the job once.</summary>
    /// <param name="ct">Cancelled when the host is stopping.</param>
    protected abstract Task RunAsync(CancellationToken ct);

    /// <inheritdoc />
    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (schedule is null)
        {
            logger.LogInformation("[{CronJob}]::Disabled: no cron expression configured", name);
            return;
        }

        DateTimeOffset last = default;
        while (schedule.NextOccurrence(last, Clock) is { } next)
        {
            logger.LogDebug("[{CronJob}]::Next run at {NextRun}", name, next);
            if (!await Clock.DelayUntilAsync(next, stoppingToken).ConfigureAwait(false))
            {
                continue;
            }

            last = next;

            try
            {
                await RunAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (stoppingToken.IsCancellationRequested)
            {
                // Some clients, such as SqlClient, report cancellation with their own exception type.
                logger.LogDebug(ex, "[{CronJob}]::Run ended by shutdown", name);
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[{CronJob}]::Run failed; continuing with the next occurrence", name);
            }
        }

        logger.LogError("[{CronJob}]::Stopped: cron expression {Cron} has no future occurrence", name, schedule);
    }
}
