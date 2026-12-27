using DbUp;
using DbUp.Engine;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>Applies pending migration scripts while holding the <see cref="MigrationLock"/>.</summary>
internal sealed class DbMigrator(DbBackend backend, ILoggerFactory loggerFactory)
{
    // Long enough to build an index on a large table; DbUp would otherwise use the driver's 30 seconds.
    private static readonly TimeSpan commandTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan maxLockWait = TimeSpan.FromMinutes(15);

    private readonly ILogger logger = loggerFactory.CreateLogger<DbMigrator>();

    internal async Task MigrateAsync(SqlScript[] scripts, CancellationToken cancellationToken)
    {
        logger.LogInformation("ℹ️ Waiting for the database migration lock");
        await using var migrationLock = await MigrationLock.AcquireAsync(backend, maxLockWait, cancellationToken).ConfigureAwait(false);
        Apply(scripts, migrationLock, cancellationToken);
    }

    // DbUp is synchronous only. That is fine here: startup is waiting for it anyway.
    private void Apply(SqlScript[] scripts, MigrationLock migrationLock, CancellationToken cancellationToken)
    {
        var upgrader = backend.DeployTo()
            .WithScripts(scripts)
            .WithExecutionTimeout(commandTimeout)
            .WithVariablesDisabled() // or DbUp would read $body$ in a PostgreSQL function as one of its variables
            .LogTo(loggerFactory)
            .LogScriptOutput()
            .Build();

        // Decided under the lock, so scripts another pod has just applied are not pending.
        var pending = upgrader.GetScriptsToExecute();
        if (pending.Count == 0)
        {
            logger.LogInformation("✅ Database schema is up to date; no migrations to apply");
            return;
        }

        logger.LogInformation("✅ Applying {MigrationCount} database migration(s): {MigrationNames}",
            pending.Count, string.Join(", ", pending.Select(script => script.Name)));

        // Runs between scripts; DbUp stops and reports whatever this throws as the result's error.
        upgrader.ScriptExecuted += (_, _) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            migrationLock.EnsureHeld();
        };

        var result = upgrader.PerformUpgrade();
        if (!result.Successful)
        {
            if (result.Error is OperationCanceledException)
            {
                cancellationToken.ThrowIfCancellationRequested(); // a requested stop, not a failure
            }

            throw new InvalidOperationException("Database migration failed.", result.Error);
        }

        logger.LogInformation("✅ Successfully applied {MigrationCount} database migration(s)", pending.Count);
    }
}
