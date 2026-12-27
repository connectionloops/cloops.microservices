using System.Diagnostics;
using CLOOPS.NATS;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;

namespace CLOOPS.microservices;

/// <summary>Creates the outbox table, then sends events: right after a commit in this pod, and by polling for the rest.</summary>
internal sealed class OutboxDispatcher : BackgroundService
{
    // Lets a burst of commits share one batch; the first event after a quiet time does not wait.
    private static readonly TimeSpan gapBetweenBatches = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan retryWhenBusy = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan retryWhenNoAnswer = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan maxErrorDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan measureInterval = TimeSpan.FromSeconds(15);

    private readonly IDB db;
    private readonly DbBackend backend;
    private readonly OutboxSql sql;
    private readonly Outbox outbox;
    private readonly OutboxMetrics metrics;
    private readonly ILogger logger;
    private readonly ActivitySource source;
    private readonly OutboxSender sender;
    private long? measuredAt;

    public OutboxDispatcher(
        IDB db, ICloopsNatsClient nats, Outbox outbox, OutboxMetrics metrics, BaseAppSettings appSettings, ILogger<OutboxDispatcher> logger)
    {
        this.db = db;
        this.outbox = outbox;
        this.metrics = metrics;
        this.logger = logger;
        backend = DbBackend.For(appSettings.ConnectionString);
        sql = OutboxSql.For(backend);
        source = new ActivitySource(appSettings.AssemblyName);
        sender = new OutboxSender(db, sql, nats, source, metrics, logger);
    }

    /// <summary>Finds what no commit in this pod announces: retries that are due, and events of a pod that died.</summary>
    internal TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await SdkTable.EnsureAsync(backend, OutboxSql.Table, sql.CreateTable, logger, cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    public override void Dispose()
    {
        source.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var quiet = SuppressInstrumentationScope.Begin(); // or every poll would be a trace
        var errorDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await MeasureAsync(stoppingToken);
                await PauseAfterAsync(await sender.SendBatchAsync(stoppingToken), stoppingToken);
                errorDelay = TimeSpan.FromSeconds(1);
            }
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return; // SqlClient reports cancellation with its own exception type
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "❌ Outbox batch failed, retrying in {Delay}; no event is lost", errorDelay);
                await Task.Delay(errorDelay, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                errorDelay = errorDelay * 2 < maxErrorDelay ? errorDelay * 2 : maxErrorDelay;
            }
        }
    }

    private async Task PauseAfterAsync(OutboxPass pass, CancellationToken cancellationToken)
    {
        switch (pass)
        {
            case OutboxPass.CaughtUp:
                await Task.Delay(gapBetweenBatches, cancellationToken);
                await outbox.WaitForCommitAsync(PollInterval, cancellationToken);
                break;
            case OutboxPass.Busy:
                await Task.Delay(retryWhenBusy, cancellationToken);
                break;
            case OutboxPass.NoAnswer:
                await Task.Delay(retryWhenNoAnswer, cancellationToken);
                break;
        }
    }

    private async Task MeasureAsync(CancellationToken cancellationToken)
    {
        if (measuredAt is { } last && Stopwatch.GetElapsedTime(last) < measureInterval)
        {
            return;
        }

        await foreach (var size in db.ExecuteReadAsync<OutboxSize>(sql.Measure, cancellationToken: cancellationToken))
        {
            metrics.Record(size);
        }
        measuredAt = Stopwatch.GetTimestamp();
    }
}
