using CLOOPS.microservices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>SqlClient reports cancellation as a SqlException, not an OperationCanceledException.</summary>
public class ScheduledShutdownTests
{
    [Fact]
    public async Task CronJob_ThrowingAnyExceptionWhileStopping_StopsCleanly()
    {
        var work = new CancelledWork();
        await StartAndStopAsync(new Job(work), work);
    }

    [Fact]
    public async Task CacheRefresh_ThrowingAnyExceptionWhileStopping_StopsCleanly()
    {
        var work = new CancelledWork();
        var services = new ServiceCollection().AddLogging();
        services.AddHybridCache();
        await StartAndStopAsync(new Cache(services.BuildServiceProvider(), work), work);
    }

    [Fact]
    public async Task CacheRefresh_WhenACancellationCallbackThrows_StopsCleanly()
    {
        var work = new CancelledWork { OnCancel = () => throw new InvalidOperationException("callback") };
        var services = new ServiceCollection().AddLogging();
        services.AddHybridCache();
        await StartAndStopAsync(new Cache(services.BuildServiceProvider(), work), work);
    }

    private static async Task StartAndStopAsync(IHostedService service, CancelledWork work)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(service);
        using var host = builder.Build();
        await host.StartAsync();
        await work.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Null(await Record.ExceptionAsync(() => host.StopAsync()));
    }

    private sealed class CancelledWork
    {
        public TaskCompletionSource Started { get; } = new();

        public Action OnCancel { get; init; } = () => { };

        public async Task RunAsync(CancellationToken ct)
        {
            await using var registration = ct.Register(OnCancel);
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("Operation cancelled by user.");
            }
        }
    }

    private sealed class Job(CancelledWork work) : CronBackgroundService("* * * * * *", NullLogger.Instance)
    {
        protected override Task RunAsync(CancellationToken ct) => work.RunAsync(ct);
    }

    [CacheConfig("stopping", "00:05:00", RefreshCron = "* * * * * *")]
    private sealed class Cache(IServiceProvider sp, CancelledWork work) : BaseCacheService<string>(sp)
    {
        protected override Task<string?> HydrateSingleAsync(string key, CancellationToken ct) => Task.FromResult<string?>(null);

        protected override async Task<IReadOnlyDictionary<string, string>> HydrateAllAsync(CancellationToken ct)
        {
            await work.RunAsync(ct);
            return new Dictionary<string, string>();
        }
    }
}
