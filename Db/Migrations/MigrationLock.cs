using System.Data.Common;
using System.Diagnostics;

namespace CLOOPS.microservices;

/// <summary>
/// The database lock that lets one pod migrate at a time. The server ties it to the connection's session, so it
/// lasts exactly as long as this object, and is released even if the pod dies.
/// </summary>
internal sealed class MigrationLock : IAsyncDisposable
{
    private static readonly TimeSpan pollInterval = TimeSpan.FromMilliseconds(250);

    private readonly DbConnection _connection;

    private MigrationLock(DbConnection connection)
    {
        _connection = connection;
    }

    /// <summary>Waits for the lock. Throws <see cref="TimeoutException"/> if another pod still holds it after <paramref name="maxWait"/>.</summary>
    /// <remarks>
    /// It polls because a session blocked inside <c>pg_advisory_lock</c> keeps a snapshot open, and the pod holding the
    /// lock would wait for that snapshot forever in <c>CREATE INDEX CONCURRENTLY</c>.
    /// </remarks>
    internal static async Task<MigrationLock> AcquireAsync(DbBackend backend, TimeSpan maxWait, CancellationToken cancellationToken)
    {
        var connection = backend.CreateUnpooledConnection();
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = backend.TryMigrationLockSql;
            var waited = Stopwatch.StartNew();
            while (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
            {
                if (waited.Elapsed >= maxWait)
                {
                    throw new TimeoutException($"Another instance was still running database migrations after {maxWait}.");
                }
                await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
            }
            return new MigrationLock(connection);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            // SqlClient reports a cancelled command as a SqlException.
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <summary>Throws if the session, and so the lock, is gone. Synchronous because DbUp's callbacks are.</summary>
    internal void EnsureHeld()
    {
        try
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT 1";
            command.ExecuteScalar();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Lost the database connection that holds the migration lock. Another instance may have started migrating, so no further scripts were run.", ex);
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
