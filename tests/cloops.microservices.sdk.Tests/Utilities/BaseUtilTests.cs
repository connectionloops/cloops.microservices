using CLOOPS.microservices;
using CLOOPS.NATS;
using Moq;
using NATS.Client.Core;
using Xunit;

namespace cloops.microservices.sdk.Tests.Utilities;

public class BaseUtilTests
{
    private static readonly DateTime noon = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("*/5 * * * *", 300)]
    [InlineData("*/5 * * * * *", 5)]
    [InlineData("*/5  *  * * *", 300)]
    [InlineData(" */5 * * * * ", 300)]
    [InlineData("*/5\t* * * *", 300)]
    [InlineData("@hourly", 3600)]
    public void GetCronExpression_TakesFiveOrSixFields(string cron, int secondsToNext) =>
        Assert.Equal(noon.AddSeconds(secondsToNext), BaseUtil.GetCronExpression(cron).GetNextOccurrence(noon));

    [Theory]
    [InlineData("")]
    [InlineData("* * *")]
    [InlineData("61 * * * *")]
    public void GetCronExpression_RejectsInvalidExpressions(string cron) =>
        Assert.ThrowsAny<FormatException>(() => BaseUtil.GetCronExpression(cron));

    [Theory]
    [InlineData(typeof(List<int>), true)]
    [InlineData(typeof(DerivedList), true)]
    [InlineData(typeof(List<>), true)]
    [InlineData(typeof(string), false)]
    [InlineData(typeof(object), false)]
    public void IsAssignableToOpenGeneric_LooksThroughBaseClasses(Type type, bool expected) =>
        Assert.Equal(expected, BaseUtil.IsAssignableToOpenGeneric(type, typeof(List<>)));

    [Fact]
    public async Task WithoutANatsClient_IsNotConnected()
    {
        Assert.False(BaseUtil.IsNatsConnected(null));
        Assert.False(await BaseUtil.WaitForNatsConnectionAsync(null, default));
    }

    [Fact]
    public async Task WaitForNatsConnection_ReturnsOnceTheConnectionOpens()
    {
        var states = new Queue<NatsConnectionState>([NatsConnectionState.Connecting, NatsConnectionState.Connecting]);
        var client = Client(() => states.TryDequeue(out var state) ? state : NatsConnectionState.Open);

        Assert.True(await BaseUtil.WaitForNatsConnectionAsync(client, default, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(1)));
        Assert.True(BaseUtil.IsNatsConnected(client));
    }

    [Fact]
    public async Task WaitForNatsConnection_GivesUpAtTheTimeout()
    {
        var client = Client(() => NatsConnectionState.Reconnecting);

        Assert.False(await BaseUtil.WaitForNatsConnectionAsync(client, default, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(1)));
        Assert.False(BaseUtil.IsNatsConnected(client));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public async Task WaitForNatsConnection_ReturnsFalseWhenCancelled(int cancelAfterMs)
    {
        using var cancel = new CancellationTokenSource(cancelAfterMs);
        Assert.False(await BaseUtil.WaitForNatsConnectionAsync(Client(() => NatsConnectionState.Connecting), cancel.Token));
    }

    private static ICloopsNatsClient Client(Func<NatsConnectionState> state)
    {
        var connection = new Mock<INatsConnection>();
        connection.Setup(c => c.ConnectionState).Returns(state);
        return Mock.Of<ICloopsNatsClient>(c => c.Connection == connection.Object);
    }

    private sealed class DerivedList : List<string>;
}
