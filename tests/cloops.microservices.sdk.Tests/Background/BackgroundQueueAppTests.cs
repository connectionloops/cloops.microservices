using System.Reflection;
using CLOOPS.microservices;
using cloops.microservices.sdk.Tests.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace cloops.microservices.sdk.Tests.Background;

[Collection(AppCollection.Name)]
public class BackgroundQueueAppTests
{
    [Fact]
    public async Task ConfigureQueue_SetsTheConcurrencyOfTheInjectedQueue()
    {
        var app = CreateLocalApp();
        app.ConfigureQueue("emails", concurrency: 2);
        await using var host = app.builder.Build();
        var queue = host.Services.GetRequiredService<IBackgroundQueue>();

        Gate first = new(), second = new();
        await queue.EnqueueAsync("emails", first.RunAsync);
        await queue.EnqueueAsync("emails", second.RunAsync);
        await first.Started;
        await second.Started;
        first.Release();
        second.Release();
    }

    [Fact]
    public async Task HostStop_RunsJobsEnqueuedByOtherServicesWhileTheyStop()
    {
        var app = CreateLocalApp();
        var jobRan = false;
        app.builder.Services.AddHostedService(sp => new EnqueuesOnStop(
            sp.GetRequiredService<IBackgroundQueue>(),
            async ct =>
            {
                await Task.Delay(50, ct);
                jobRan = true;
            }));
        await using var host = app.builder.Build();

        // Hosted services stop in reverse order, so the SDK's own ones must also come after the queue.
        var hosted = host.Services.GetServices<IHostedService>().ToList();
        Assert.InRange(hosted.FindIndex(s => s is BackgroundQueue), 0, hosted.FindIndex(s => s is DbMigrationHostedService));

        await host.StartAsync().WaitAsync(QueueHarness.Timeout);
        await host.StopAsync().WaitAsync(QueueHarness.Timeout);
        Assert.True(jobRan);
    }

    [Fact]
    public void ConfigureQueue_RejectsBadLimits()
    {
        var app = CreateLocalApp();
        Assert.Throws<ArgumentOutOfRangeException>(() => app.ConfigureQueue("q", concurrency: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => app.ConfigureQueue("q", capacity: 0));
    }

    private static App CreateLocalApp() => new TestApp(Assembly.GetEntryAssembly()!).App;

    private sealed class EnqueuesOnStop(IBackgroundQueue queue, Func<CancellationToken, Task> job) : IHostedService
    {
        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct) => queue.EnqueueAsync("late", job, ct).AsTask();
    }
}
