using System.Data.Common;
using CLOOPS.microservices;
using Moq;
using NATS.Client.Core;
using Xunit;

namespace cloops.microservices.sdk.Tests.Inbox;

/// <summary>Which deliveries count as the same message.</summary>
public class InboxMessageIdTests
{
    private const string First = "$JS.ACK.ORDERS.billing.1.7.7.1790000000000000000.0";
    private const string Redelivered = "$JS.ACK.ORDERS.billing.2.7.9.1790000000000000000.0";
    private const string PublishedAgain = "$JS.ACK.ORDERS.billing.1.8.8.1790000900000000000.0";

    [Theory]
    [InlineData("id-1", First, "id-1", Redelivered, true)]
    [InlineData("id-1", First, "id-1", PublishedAgain, true)] // an outbox that crashed, after the stream forgot the ID
    [InlineData("id-1", First, "id-2", PublishedAgain, false)]
    [InlineData(null, First, null, Redelivered, true)]
    [InlineData(null, First, null, PublishedAgain, false)]
    [InlineData("id-1", First, "id-1", "$JS.ACK.ORDERS.mail.1.7.7.1790000000000000000.0", false)] // another consumer
    [InlineData("id-1", First, "id-1", "$JS.ACK.hub.acc.ORDERS.billing.1.7.7.1790000000000000000.0.x", true)] // the longer form of the same
    public async Task SameMessage(string? id, string delivery, string? otherId, string otherDelivery, bool same)
    {
        Assert.Equal(same, await KeyAsync("orders.created", id, delivery) == await KeyAsync("orders.created", otherId, otherDelivery));
    }

    [Fact]
    public async Task SameIdOnAnotherSubject_IsAnotherMessage() =>
        Assert.NotEqual(await KeyAsync("orders.created", "42", First), await KeyAsync("orders.paid", "42", First));

    [Fact]
    public async Task IdEndingInASpace_MakesAKeyThatDoesNot() =>
        Assert.False((await KeyAsync("orders.created", "42 ", First)).Item2!.EndsWith(' '));

    [Theory]
    [InlineData("webhook", "42 ")]
    [InlineData("webhook ", "42")]
    public async Task OwnKeyEndingInASpace_IsRejected(string consumer, string id) =>
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new CLOOPS.microservices.Inbox(InboxSql.For(new FakeBackend(new FakeConnection()))).TryRecordAsync(Mock.Of<IDBTransaction>(), consumer, id));

    [Theory]
    [InlineData("id")]
    [InlineData(null)]
    public async Task CoreNatsMessage_IsRejected(string? id) =>
        await Assert.ThrowsAsync<ArgumentException>(() => KeyAsync("orders.created", id, "_INBOX.abc"));

    private static async Task<(string?, string?)> KeyAsync(string subject, string? id, string replyTo)
    {
        DbParameter[] sent = [];
        var transaction = new Mock<IDBTransaction>();
        transaction.Setup(t => t.ExecuteScalarAsync<bool>(It.IsAny<string>(), It.IsAny<DbParameter[]>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback((string _, DbParameter[] parameters, int _, CancellationToken _) => sent = parameters)
            .ReturnsAsync(true);
        var headers = id is null ? null : new NatsHeaders { ["Nats-Msg-Id"] = id };
        var message = new NatsMsg<string>(subject, replyTo, 0, headers, "data", null, default);

        await new CLOOPS.microservices.Inbox(InboxSql.For(new FakeBackend(new FakeConnection()))).TryRecordAsync(transaction.Object, message);
        return ((string?)sent[0].Value, (string?)sent[1].Value);
    }
}
