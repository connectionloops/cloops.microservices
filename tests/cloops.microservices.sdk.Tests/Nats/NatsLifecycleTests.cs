using CLOOPS.microservices;
using CLOOPS.microservices.Readyz;
using CLOOPS.NATS;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NATS.Client.Core;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class NatsLifecycleTests
{
    private readonly Mock<ICloopsNatsClient> client = new();
    private readonly MigrationGate gate = new();
    private readonly CancellationTokenSource stopping = new();
    private volatile NatsConnectionState state = NatsConnectionState.Closed;
    private volatile bool mapped;
    private CancellationToken consumerToken;

    public NatsLifecycleTests()
    {
        client.Setup(c => c.Connection.ConnectionState).Returns(() => state);
        client.Setup(c => c.MapConsumers(It.IsAny<IServiceProvider>(), It.IsAny<CancellationToken>(), It.IsAny<string[]>(), true))
            .Returns((IServiceProvider _, CancellationToken ct, string[] _, bool _) =>
            {
                consumerToken = ct;
                mapped = true;
                return Task.Delay(Timeout.Infinite, ct);
            });
    }

    [Fact]
    public async Task ConnectIsRetriedWhenTheServerIsDown()
    {
        var attempts = 0;
        client.Setup(c => c.Connection.ConnectAsync()).Returns(() => ++attempts == 1
            ? ValueTask.FromException(new NatsException("can not connect"))
            : ValueTask.CompletedTask);
        using var service = new NatsLifecycleService(
            client.Object, NullLogger<NatsLifecycleService>.Instance, Mock.Of<IServiceProvider>(), new BaseAppSettings());

        await service.StartAsync(CancellationToken.None);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task OpenConnectionIsFlushedOnDisposal_BecauseJobsMayPublishUntilEverythingStopped()
    {
        state = NatsConnectionState.Open;
        var service = new NatsLifecycleService(
            client.Object, NullLogger<NatsLifecycleService>.Instance, Mock.Of<IServiceProvider>(), new BaseAppSettings());

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        client.Verify(c => c.PingAsync(It.IsAny<CancellationToken>()), Times.Never);

        await service.DisposeAsync();
        client.Verify(c => c.PingAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReadinessCheckWaitsForAConnectionInProgress()
    {
        var ready = new NatsReadinessCheck(client.Object).IsReadyAsync(CancellationToken.None);
        await Task.Delay(100);
        state = NatsConnectionState.Open;

        Assert.True(await ready.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ConsumersWaitForMigrationsAndForNats()
    {
        using var service = NewConsumerService();
        await service.StartAsync(CancellationToken.None);

        state = NatsConnectionState.Open;
        await Task.Delay(400);
        Assert.False(mapped);

        state = NatsConnectionState.Closed;
        gate.Open();
        await Task.Delay(400);
        Assert.False(mapped);

        state = NatsConnectionState.Open;
        await Eventually.True(() => mapped);
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ConsumersNeverStartWhenMigrationsFail()
    {
        state = NatsConnectionState.Open;
        gate.Fail(new InvalidOperationException("bad script"));
        using var service = NewConsumerService();

        await service.StartAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExecuteTask!);
        Assert.False(mapped);
    }

    [Fact]
    public async Task ConsumersDrainAsSoonAsTheAppStartsStopping()
    {
        state = NatsConnectionState.Open;
        gate.Open();
        using var service = NewConsumerService();
        await service.StartAsync(CancellationToken.None);
        await Eventually.True(() => mapped);
        Assert.False(consumerToken.IsCancellationRequested);

        stopping.Cancel();

        Assert.True(consumerToken.IsCancellationRequested);
        await service.StopAsync(CancellationToken.None);
    }

    private NatsConsumerService NewConsumerService() => new(
        client.Object,
        gate,
        new BaseAppSettings(),
        Mock.Of<IHostApplicationLifetime>(l => l.ApplicationStopping == stopping.Token),
        Mock.Of<IServiceProvider>());
}
