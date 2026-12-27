using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>The signal other startup work waits on: opened when migrations finish or are skipped, faulted when they fail.</summary>
public class MigrationGateTests
{
    private readonly MigrationGate gate = new();

    private readonly Mock<ILogger<DbMigrationHostedService>> logger = new();

    private Task Start(BaseAppSettings settings, CancellationToken ct = default) => new DbMigrationHostedService(
        settings,
        new ServiceCollection().AddSingleton(gate).BuildServiceProvider(),
        logger.Object,
        NullLoggerFactory.Instance).StartAsync(ct);

    [Fact]
    public async Task Opens_WhenThereIsNothingToMigrate()
    {
        Assert.False(gate.Completion.IsCompleted);

        await Start(new BaseAppSettings());

        Assert.True(gate.Completion.IsCompletedSuccessfully);
    }

    [Fact]
    public Task Faults_AndFailsStartup_WhenMigrationsCannotRun() => WithAMigration(async () =>
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Start(new BaseAppSettings { ConnectionString = "" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => gate.Completion);
        Assert.Equal(1, ErrorsLogged);
    });

    [Fact]
    public Task StopDuringMigrations_IsNotLoggedAsAFailure() => WithAMigration(async () =>
    {
        var settings = new BaseAppSettings { ConnectionString = "Server=127.0.0.1,1;Database=none" };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Start(settings, new CancellationToken(canceled: true)));
        Assert.Equal(0, ErrorsLogged);
    });

    private int ErrorsLogged => logger.Invocations.Count(i => i.Method.Name == nameof(ILogger.Log) && i.Arguments[0] is LogLevel.Error);

    private static async Task WithAMigration(Func<Task> test)
    {
        var directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "migrations"));
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "001.sql"), "SELECT 1");
            await test();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
