using System.Collections.Concurrent;
using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using NATS.Client.Core;
using Xunit;

namespace cloops.microservices.sdk.Tests;

[Collection(AppCollection.Name)]
public class AppShutdownOrderTests
{
    [Fact]
    public async Task ConsumersStop_ThenServices_ThenTheQueue_ThenNatsIsFlushed()
    {
        using var environment = new TestEnvironment();
        environment.Set("ENABLE_NATS_CONSUMERS", "True");
        environment.Set("REST_PORT", "0");
        var events = new ConcurrentQueue<string>();
        var consuming = new TaskCompletionSource();
        var app = new App((_, _) => "");

        var nats = new Mock<ICloopsNatsClient>();
        nats.Setup(c => c.Connection.ConnectionState).Returns(NatsConnectionState.Open);
        nats.Setup(c => c.PingAsync(It.IsAny<CancellationToken>())).Callback(() => events.Enqueue("nats flushed"));
        nats.Setup(c => c.MapConsumers(It.IsAny<IServiceProvider>(), It.IsAny<CancellationToken>(), It.IsAny<string[]>(), true))
            .Returns(async (IServiceProvider sp, CancellationToken ct, string[] _, bool _) =>
            {
                consuming.SetResult();
                await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default);
                await Task.Delay(300);

                // A handler that finishes during the drain can still queue work.
                await sp.GetRequiredService<IBackgroundQueue>().EnqueueAsync("late", async _ =>
                {
                    await Task.Delay(300);
                    events.Enqueue("job done");
                });
                events.Enqueue("consumers drained");
            });
        app.builder.Services.AddSingleton(nats.Object);
        app.builder.Services.AddHostedService(_ => new AddedByTheApp(events));

        var run = app.RunAsync();
        await consuming.Task.WaitAsync(TimeSpan.FromSeconds(10));
        app.host!.Lifetime.StopApplication();
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(["consumers drained", "service stopped", "job done", "nats flushed"], events);
    }

    private sealed class AddedByTheApp(ConcurrentQueue<string> events) : IHostedService
    {
        public Task StartAsync(CancellationToken ct) => Task.CompletedTask;

        public Task StopAsync(CancellationToken ct)
        {
            events.Enqueue("service stopped");
            return Task.CompletedTask;
        }
    }
}
