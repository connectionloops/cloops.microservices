using System.Data.Common;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>Creates the tables of SDK features. Independent of the service's own migrations and their journal.</summary>
internal static class SdkTable
{
    private static readonly TimeSpan maxLockWait = TimeSpan.FromMinutes(15);

    /// <summary>Creates the table if it does not exist, one pod at a time. Needs no DDL rights when it does.</summary>
    internal static async Task EnsureAsync(DbBackend backend, string table, string createSql, ILogger logger, CancellationToken cancellationToken)
    {
        var db = new DB(backend);
        if (await ExistsAsync())
        {
            return;
        }

        await using var migrationLock = await MigrationLock.AcquireAsync(backend, maxLockWait, cancellationToken);
        if (await ExistsAsync())
        {
            return;
        }

        try
        {
            await db.ExecuteNonQueryAsync(createSql, cancellationToken: cancellationToken);
            logger.LogInformation("✅ Created table {Table}", table);
        }
        catch (DbException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException(
                $"Table {table} does not exist and could not be created. Run its script, printed in docs/outbox.md and docs/inbox.md, or allow the CNSTR user to create tables.", ex);
        }

        Task<bool> ExistsAsync() =>
            db.ExecuteScalarAsync<bool>(backend.TableExistsSql, DB.pars(("@table", table)), cancellationToken: cancellationToken);
    }
}
