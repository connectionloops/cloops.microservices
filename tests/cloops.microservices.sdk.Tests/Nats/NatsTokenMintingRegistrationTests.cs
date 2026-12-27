using CLOOPS.microservices;
using CLOOPS.NATS;
using CLOOPS.NATS.Messages;
using Microsoft.Extensions.DependencyInjection;
using NATS.Jwt;
using NATS.NKeys;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Covers when the SDK registers <see cref="INatsTokenMintingService"/>, and the claims it mints.
/// </summary>
[Collection(AppCollection.Name)]
public class NatsTokenMintingRegistrationTests
{
    [Fact]
    public void NeitherVariable_RegistersNothing()
    {
        Assert.Empty(Register(seed: "", publicKey: ""));
    }

    [Theory]
    [InlineData("SA-seed", "", "NATS_ACCOUNT_PUBLIC_KEY")]
    [InlineData("SA-seed", "  ", "NATS_ACCOUNT_PUBLIC_KEY")]
    [InlineData("", "A-key", "NATS_ACCOUNT_SIGNING_SEED")]
    public void OnlyOneVariable_RegistersNothing_AndWarnsOnceNamingTheMissingOne(string seed, string publicKey, string missing)
    {
        var log = new CapturingSink();
        var original = Log.Logger;
        Log.Logger = new LoggerConfiguration().WriteTo.Sink(log).CreateLogger();
        try
        {
            Assert.Empty(Register(seed, publicKey));
        }
        finally
        {
            Log.Logger = original;
        }

        var entry = Assert.Single(log.Events);
        Assert.Equal(LogEventLevel.Warning, entry.Level);
        Assert.Contains(missing, entry.RenderMessage());
        Assert.DoesNotContain("SA-seed", entry.RenderMessage());
    }

    [Fact]
    public void BothVariables_MintCredsWithTheRequestedClaims()
    {
        var signingKey = KeyPair.CreatePair(PrefixByte.Account);
        var account = KeyPair.CreatePair(PrefixByte.Account).GetPublicKey();
        using var provider = Register(signingKey.GetSeed(), account).BuildServiceProvider();

        var creds = provider.GetRequiredService<INatsTokenMintingService>().MintNatsUserCreds(new NatsCredsRequest
        {
            userName = "alice",
            allowPubs = ["app.alice.orders.get"],
            allowSubs = ["_INBOX_alice.>"],
            expMs = 300_000
        });

        var claims = NatsJwt.DecodeUserClaims(creds.Split('\n')[1].Trim());
        Assert.Equal("alice", claims.Name);
        Assert.Equal(signingKey.GetPublicKey(), claims.Issuer);
        Assert.Equal(account, claims.User.IssuerAccount);
        Assert.Equal(["app.alice.orders.get"], claims.User.Pub.Allow);
        Assert.Equal(["_INBOX_alice.>"], claims.User.Sub.Allow);
        Assert.InRange(claims.Expires!.Value, DateTimeOffset.UtcNow.AddMinutes(4), DateTimeOffset.UtcNow.AddMinutes(5));
    }

    private static ServiceCollection Register(string seed, string publicKey)
    {
        var services = new ServiceCollection();
        App.AddNatsTokenMinting(services, new BaseAppSettings { NatsAccountSigningSeed = seed, NatsAccountPublicKey = publicKey });
        return services;
    }

    private sealed class CapturingSink : ILogEventSink
    {
        internal List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
