using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CLOOPS.microservices;

/// <summary>
/// Runs DbUp SQL migrations from the app output migrations directory during host startup.
/// </summary>
public sealed class DbMigrationHostedService : IHostedService
{
    private const string MigrationsDirectoryName = "migrations";

    private readonly BaseAppSettings appSettings;
    private readonly ILogger<DbMigrationHostedService> logger;
    private readonly ILoggerFactory loggerFactory;
    private readonly MigrationGate? gate;

    /// <summary>
    /// Creates a hosted service that applies DbUp migrations during host startup.
    /// </summary>
    public DbMigrationHostedService(
        BaseAppSettings appSettings,
        IServiceProvider serviceProvider,
        ILogger<DbMigrationHostedService> logger,
        ILoggerFactory loggerFactory)
    {
        this.appSettings = appSettings;
        this.logger = logger;
        this.loggerFactory = loggerFactory;
        gate = serviceProvider.GetService<MigrationGate>();
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await MigrateAsync(cancellationToken).ConfigureAwait(false);
            gate?.Open();
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                logger.LogInformation("ℹ️ Stopped before database migrations finished; the next start continues them");
            }
            else
            {
                logger.LogError(ex, "❌ Database migration failed");
            }

            gate?.Fail(ex);
            throw;
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task MigrateAsync(CancellationToken cancellationToken)
    {
        var migrationsPath = Path.Combine(AppContext.BaseDirectory, MigrationsDirectoryName);

        if (!Directory.Exists(migrationsPath))
        {
            logger.LogInformation("✅ Database migrations directory not found at {MigrationsPath}; skipping migrations", migrationsPath);
            return;
        }

        if (!appSettings.EnableMigrations)
        {
            logger.LogWarning("⚠️ Database migrations directory found at {MigrationsPath}, but ENABLE_MIGRATIONS=False; skipping migrations", migrationsPath);
            return;
        }

        if (string.IsNullOrWhiteSpace(appSettings.ConnectionString))
        {
            throw new InvalidOperationException("Database migrations are enabled and a migrations directory exists, but CNSTR is not configured.");
        }

        var scripts = MigrationScripts.Load(migrationsPath);
        if (scripts.Length == 0)
        {
            logger.LogInformation("✅ Database migrations directory found at {MigrationsPath}, but it contains no .sql files; skipping migrations", migrationsPath);
            return;
        }

        await new DbMigrator(DbBackend.For(appSettings.ConnectionString), loggerFactory)
            .MigrateAsync(scripts, cancellationToken).ConfigureAwait(false);
    }
}
