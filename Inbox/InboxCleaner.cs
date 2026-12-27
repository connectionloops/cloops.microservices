using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;

namespace CLOOPS.microservices;

/// <summary>Creates the inbox table, then deletes old entries at startup and every hour.</summary>
internal sealed class InboxCleaner(IDB db, BaseAppSettings appSettings, ILogger<InboxCleaner> logger) : BackgroundService
{
    // Small enough to never lock the whole table on SQL Server.
    internal const int BatchSize = 1000;

    private static readonly TimeSpan interval = TimeSpan.FromHours(1);

    private readonly DbBackend backend = DbBackend.For(appSettings.ConnectionString);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await SdkTable.EnsureAsync(backend, InboxSql.Table, InboxSql.For(backend).CreateTable, logger, cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var quiet = SuppressInstrumentationScope.Begin();
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                await DeleteOldAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "❌ Inbox cleanup failed, retrying in {Interval}", interval);
            }
            catch (Exception)
            {
                return; // SqlClient reports cancellation with its own exception type
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task DeleteOldAsync(CancellationToken cancellationToken)
    {
        var sql = InboxSql.For(backend).DeleteOld;
        var parameters = DB.pars(("@count", BatchSize), ("@days", appSettings.InboxRetentionDays));
        while (await db.ExecuteNonQueryAsync(sql, parameters, cancellationToken: cancellationToken) == BatchSize) { }
    }
}
