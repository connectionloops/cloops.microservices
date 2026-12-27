using CLOOPS.microservices;
using CLOOPS.microservices.Readyz;
using CLOOPS.NATS;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class ReadinessMonitorTests
{
    private static readonly Func<CancellationToken, Task<bool>> Down = _ => Task.FromResult(false);

    [Fact]
    public async Task RequiredFailureIsAReason_OptionalFailureIsOnlyDegraded()
    {
        var status = await ProbedStatus(
            new FakeCheck { Name = "up" },
            new FakeCheck { Name = "sql", Answer = Down },
            new FakeCheck { Name = "redis", Answer = Down, IsRequired = false });

        Assert.Equal(new ReadinessStatus("sql not ready", "redis not ready"), status);
    }

    [Fact]
    public async Task OptionalFailureAlone_StaysReady()
    {
        var status = await ProbedStatus(new FakeCheck { Name = "redis", Answer = Down, IsRequired = false });

        Assert.Null(status.Reason);
        Assert.Equal("redis not ready", status.Degraded);
    }

    [Fact]
    public async Task NotReadyAsSoonAsStoppingBegins()
    {
        using var stopping = new CancellationTokenSource();
        using var monitor = NewMonitor(stopping.Token, new FakeCheck());
        await monitor.StartAsync(CancellationToken.None);
        await Eventually.True(() => monitor.Status.Reason is null);

        stopping.Cancel();

        Assert.Equal("shutting down", monitor.Status.Reason);
        await monitor.StopAsync(CancellationToken.None);
    }

    [Fact]
    public void ChecksExistOnlyForConfiguredDependencies_PlusTheAppsOwn()
    {
        Assert.Empty(CheckTypes(new ServiceCollection()));

        var services = new ServiceCollection()
            .AddSingleton(Mock.Of<ICloopsNatsClient>())
            .AddSingleton(Mock.Of<IDB>())
            .AddSingleton(Mock.Of<IDistributedCache>());

        Assert.Equal([typeof(NatsReadinessCheck), typeof(SqlReadinessCheck), typeof(RedisReadinessCheck)], CheckTypes(services));

        Type[] appTypes = [typeof(FakeCheck), typeof(string)];
        App.AddReadinessChecks(services = new ServiceCollection(), appTypes);
        Assert.IsType<FakeCheck>(Assert.Single(App.ResolveReadinessChecks(services.BuildServiceProvider(), appTypes)));
    }

    private static Type?[] CheckTypes(IServiceCollection services)
    {
        App.AddReadinessChecks(services, []);
        return [.. services.Where(s => s.ServiceType == typeof(IReadinessCheck)).Select(s => s.ImplementationType)];
    }

    private static async Task<ReadinessStatus> ProbedStatus(params FakeCheck[] checks)
    {
        using var monitor = NewMonitor(CancellationToken.None, checks);
        await monitor.StartAsync(CancellationToken.None);
        await Eventually.True(() => checks.All(c => c.Calls > 0));
        await Task.Delay(50);
        await monitor.StopAsync(CancellationToken.None);
        return monitor.Status;
    }

    private static ReadinessMonitor NewMonitor(CancellationToken stopping, params IReadinessCheck[] checks) =>
        new(checks, Mock.Of<IHostApplicationLifetime>(l => l.ApplicationStopping == stopping), NullLogger<ReadinessMonitor>.Instance);
}

internal static class Eventually
{
    /// <summary>Waits up to ten seconds for a condition that another thread makes true.</summary>
    internal static async Task True(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(condition());
    }
}
