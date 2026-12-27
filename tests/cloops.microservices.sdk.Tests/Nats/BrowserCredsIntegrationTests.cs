using System.Collections.Concurrent;
using CLOOPS.NATS;
using CLOOPS.NATS.Messages;
using NATS.Client.Core;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Proves against a real nats-server that minted creds connect over WebSocket and are held to their subjects.
/// </summary>
public class BrowserCredsIntegrationTests
{
    [JwtNatsFact]
    public async Task MintedCreds_ReachTheirOwnSubjects_AndNothingElse()
    {
        await using var server = await JwtNatsServer.StartAsync();
        var minting = new NatsTokenMintingService(server.SigningSeed, server.AccountPublicKey);
        await using var service = Connect(server, "service", minting.MintNatsUserCreds(new NatsCredsRequest
        {
            allowPubs = [">"],
            allowSubs = [">"]
        }));
        await using var browser = Connect(server, "alice", minting.MintNatsUserCreds(new NatsCredsRequest
        {
            userName = "alice",
            allowPubs = ["app.alice.orders.get"],
            allowSubs = ["_INBOX_alice.>", "app.alice.evt.>"]
        }));

        using var stop = new CancellationTokenSource();
        var received = new ConcurrentQueue<string>();
        var responder = RespondAsync(service, received, stop.Token);
        await service.PingAsync();

        // Denied: another user's subject. Allowed: her own.
        var timeout = new NatsSubOpts { Timeout = TimeSpan.FromSeconds(1) };
        await Assert.ThrowsAnyAsync<NatsException>(async () =>
            await browser.RequestAsync<string, string>("app.bob.orders.get", "hi", replyOpts: timeout));
        var reply = await browser.RequestAsync<string, string>("app.alice.orders.get", "hi");

        Assert.Equal("ok", reply.Data);
        Assert.Equal(["app.alice.orders.get"], received);
        await stop.CancelAsync();
        await responder;
    }

    private static NatsConnection Connect(JwtNatsServer server, string user, string creds) => new(new NatsOpts
    {
        Url = server.WebSocketUrl,
        AuthOpts = new NatsAuthOpts { Creds = creds },
        InboxPrefix = $"_INBOX_{user}",
        RetryOnInitialConnect = true
    });

    private static async Task RespondAsync(NatsConnection service, ConcurrentQueue<string> received, CancellationToken ct)
    {
        try
        {
            await foreach (var message in service.SubscribeAsync<string>("app.*.orders.get", cancellationToken: ct))
            {
                received.Enqueue(message.Subject);
                await message.ReplyAsync("ok", cancellationToken: ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
