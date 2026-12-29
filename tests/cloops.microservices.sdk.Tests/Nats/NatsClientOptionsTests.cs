using System.Text;
using CLOOPS.microservices;
using CLOOPS.NATS;
using cloops.microservices.sdk.Tests.Observability;
using cloops.microservices.sdk.Tests.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;
using NATS.Client.JetStream;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>The NATS client that <see cref="App"/> registers: its publish retries and its log.</summary>
[Collection(AppCollection.Name)]
public class NatsClientOptionsTests
{
    private const string TemporarilyUnavailable =
        """{"error":{"code":503,"err_code":10008,"description":"JetStream system temporarily unavailable"},"stream":"","seq":0}""";

    [Theory]
    [InlineData("", 1)]
    [InlineData("0", 0)]
    [InlineData(" 5 ", 5)]
    public async Task PublishRetries_ReachTheClient(string value, int expected)
    {
        await using var app = new TestApp(GeneratedApp.Empty(), ("NATS_URL", "nats://127.0.0.1:1"), ("NATS_PUBLISH_MAX_RETRIES", value));
        await using var services = app.App.builder.Services.BuildServiceProvider();

        Assert.Equal(expected, app.App.appSettings.NatsPublishMaxRetries);
        Assert.Equal(expected, Assert.IsType<CloopsNatsClient>(services.GetRequiredService<ICloopsNatsClient>()).Options.MaxRetryAttempts);
    }

    [NatsServerTheory]
    [InlineData("", "order-1", 2)]
    [InlineData("0", "order-1", 1)]
    [InlineData("3", "order-1", 4)]
    [InlineData("3", null, 1)] // it may be stored, and without an ID the stream could not drop a copy
    public async Task FailedPublish_IsSentAgainAsOftenAsConfigured_AndLoggedOnce(string retries, string? msgId, int sends)
    {
        var log = new WarningLog();
        await using var app = new TestApp(GeneratedApp.Empty(), ("NATS_URL", NatsServer.Url!), ("NATS_PUBLISH_MAX_RETRIES", retries));
        app.App.builder.Logging.AddProvider(log);
        await app.StartAsync();
        var nats = app.Services.GetRequiredService<ICloopsNatsClient>();
        var subject = $"test.{Guid.NewGuid():N}";
        var received = 0;
        await using var stream = await nats.Connection.SubscribeCoreAsync(subject, serializer: NatsRawSerializer<byte[]>.Default);
        var answering = Task.Run(async () =>
        {
            await foreach (var msg in stream.Msgs.ReadAllAsync())
            {
                received++;
                await msg.ReplyAsync(Encoding.UTF8.GetBytes(TemporarilyUnavailable), serializer: NatsRawSerializer<byte[]>.Default);
            }
        });

        var ack = await nats.JsContext.PublishAsync(subject, "hi", opts: new NatsJSPubOpts { MsgId = msgId });

        await stream.UnsubscribeAsync();
        await answering.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(10008, ack.Error?.ErrCode);
        Assert.Equal(sends, received);
        Assert.Equal(sends > 1 ? 1 : 0, log.Messages.Count(m => m.StartsWith($"JetStream publish on {subject} was not confirmed")));
    }

    [Fact]
    public async Task NatsDown_IsLoggedOnlyByTheSdk_AndAtOnce()
    {
        var log = new WarningLog();
        await using var app = new TestApp(GeneratedApp.Empty(), ("NATS_URL", "nats://127.0.0.1:1"));
        app.App.builder.Logging.AddProvider(log);
        await app.StartAsync();

        // The second attempt follows after a second. The client's own retries would hide both for two minutes.
        await Eventually.True(() => log.Messages.Count(m => m.StartsWith("❌ Cannot connect to NATS")) >= 2);

        Assert.DoesNotContain(log.Messages, m => m.Contains("NATS") && !m.StartsWith("❌ Cannot connect to NATS"));
    }
}
