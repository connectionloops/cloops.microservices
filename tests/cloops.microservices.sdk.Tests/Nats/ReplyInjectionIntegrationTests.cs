using System.Collections.Concurrent;
using CLOOPS.NATS;
using CLOOPS.NATS.Messages;
using CLOOPS.NATS.Meta;
using Microsoft.Extensions.DependencyInjection;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Alice asks the service to "reply" to subjects she may not publish to. NATS lets the request through, so
/// these prove what docs/ui-jwt-auth.md says stops it.
/// </summary>
public class ReplyInjectionIntegrationTests
{
    private static readonly string[] targets = ["admin.wipe", "orders.evt.bob.x", "orders.ui.bob.create"];

    [JwtNatsFact]
    public async Task WithoutTheInterceptor_TheServicePublishesWhereAliceMayNot()
    {
        Assert.Equal(targets, await AttackAsync(withInterceptor: false, serviceDenies: []));
    }

    [JwtNatsFact]
    public async Task WithTheInterceptor_NothingIsInjected()
    {
        Assert.Empty(await AttackAsync(withInterceptor: true, serviceDenies: []));
    }

    [JwtNatsFact]
    public async Task DenyingTheServiceAlone_StillLeavesTheSubjectsItMustPublishTo()
    {
        Assert.Equal(["orders.evt.bob.x"], await AttackAsync(withInterceptor: false, serviceDenies: ["orders.ui.>", "admin.>"]));
    }

    [JwtNatsTheory]
    [InlineData("orders.ui.*.create")]
    [InlineData("orders.>")]
    public async Task AStreamThatAcks_MakesTheServerItselfPublishWhereAliceMayNot(string captured)
    {
        Assert.Equal(targets, await AttackStreamAsync(captured, noAck: false));
    }

    [JwtNatsTheory]
    [InlineData("orders.ui.*.create")]
    [InlineData("orders.>")]
    public async Task AStreamWithNoAck_InjectsNothing(string captured)
    {
        Assert.Empty(await AttackStreamAsync(captured, noAck: true));
    }

    /// <summary>Same attack on a subject a stream captures. No service runs, so only the server can publish.</summary>
    private static async Task<string[]> AttackStreamAsync(string captured, bool noAck)
    {
        await using var server = await JwtNatsServer.StartAsync();
        var minting = new NatsTokenMintingService(server.SigningSeed, server.AccountPublicKey);
        await using var admin = Connect(server, "admin", minting, new() { allowPubs = [">"], allowSubs = [">"] });
        await using var alice = Connect(server, "alice", minting, new()
        {
            allowPubs = ["orders.ui.alice.create"],
            allowSubs = ["_INBOX_alice.>"]
        });
        var stream = await new NatsJSContext(admin).CreateStreamAsync(
            new StreamConfig("UI", [captured]) { NoAck = noAck, Storage = StreamConfigStorage.Memory });

        var injected = new ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();
        var audits = targets.Select(target => AuditAsync(admin, target, injected, stop.Token)).ToArray();
        await admin.PingAsync();
        foreach (var target in targets)
        {
            await alice.PublishAsync("orders.ui.alice.create", "evil", replyTo: target);
        }

        await alice.PingAsync();
        await Task.Delay(500);
        await stream.RefreshAsync();
        Assert.True(stream.Info.State.Messages >= targets.Length, "The stream did not capture the attack.");
        await stop.CancelAsync();
        await Task.WhenAll(audits);
        return [.. injected.Order(StringComparer.Ordinal)];
    }

    /// <summary>Returns the subjects Alice got the service to publish to, after checking her honest request works.</summary>
    private static async Task<string[]> AttackAsync(bool withInterceptor, List<string> serviceDenies)
    {
        await using var server = await JwtNatsServer.StartAsync();
        var minting = new NatsTokenMintingService(server.SigningSeed, server.AccountPublicKey);
        await using var auditor = Connect(server, "auditor", minting, new() { allowSubs = [">"], denyPubs = [">"] });
        await using var alice = Connect(server, "alice", minting, new()
        {
            allowPubs = ["orders.ui.alice.get"],
            allowSubs = ["_INBOX_alice.>"]
        });

        var injected = new ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();
        var audits = targets.Select(target => AuditAsync(auditor, target, injected, stop.Token)).ToArray();
        await auditor.PingAsync();
        var service = RunServiceAsync(server, withInterceptor, minting.MintNatsUserCreds(new()
        {
            allowPubs = [">"],
            allowSubs = [">"],
            denyPubs = serviceDenies
        }), stop.Token);

        await WaitForServiceAsync(alice);
        foreach (var target in targets)
        {
            await alice.PublishAsync("orders.ui.alice.get", "\"evil\"", replyTo: target);
        }

        // Sent last, so its reply means the attacks before it were processed too.
        var reply = await alice.RequestAsync<string, string>("orders.ui.alice.get", "\"hi\"");
        Assert.Contains("orders of hi", reply.Data);
        await Task.Delay(300);
        await stop.CancelAsync();
        await Task.WhenAll([service, .. audits]);
        return [.. injected.Order(StringComparer.Ordinal)];
    }

    private static async Task RunServiceAsync(JwtNatsServer server, bool withInterceptor, string creds, CancellationToken ct)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<OrdersController>();
        if (withInterceptor)
        {
            services.AddNatsConsumerInterceptor<UiReplyInterceptor>();
        }

        await using var client = new CloopsNatsClient(server.WebSocketUrl, "service", creds);
        var get = new NatsDynamicConsumer("orders.ui.*.get", typeof(OrdersController), typeof(OrdersController).GetMethod(nameof(OrdersController.Get))!);
        await client.MapConsumers(services.BuildServiceProvider(), ct, ["no-assembly-scan"], throwOnDuplicate: true, [get]);
    }

    private static async Task WaitForServiceAsync(NatsConnection alice)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await alice.RequestAsync<string, string>("orders.ui.alice.get", "\"ready?\"");
                return;
            }
            catch (NatsNoRespondersException) when (attempt < 50)
            {
                await Task.Delay(100);
            }
        }
    }

    private static NatsConnection Connect(JwtNatsServer server, string user, NatsTokenMintingService minting, NatsCredsRequest grant) => new(new NatsOpts
    {
        Url = server.WebSocketUrl,
        AuthOpts = new NatsAuthOpts { Creds = minting.MintNatsUserCreds(grant) },
        InboxPrefix = $"_INBOX_{user}",
        RetryOnInitialConnect = true
    });

    private static async Task AuditAsync(NatsConnection auditor, string subject, ConcurrentQueue<string> seen, CancellationToken ct)
    {
        try
        {
            await foreach (var message in auditor.SubscribeAsync<string>(subject, cancellationToken: ct))
            {
                seen.Enqueue(message.Subject);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed class OrdersController
    {
        public Task<NatsAck> Get(NatsMsg<string> message, CancellationToken ct) =>
            Task.FromResult(new NatsAck(true, $"orders of {message.Data}"));
    }
}
