using CLOOPS.NATS;
using NATS.Client.KeyValueStore;
using Xunit;

namespace cloops.microservices.sdk.Tests;

/// <summary>
/// Runs a test only when <c>CLOOPS_TEST_NATS_URL</c> names a disposable NATS server with JetStream:
/// <c>docker run -d -p 127.0.0.1:14222:4222 nats:2.14 -js</c>.
/// </summary>
public sealed class NatsFactAttribute : FactAttribute
{
    internal static readonly string? Url = Environment.GetEnvironmentVariable("CLOOPS_TEST_NATS_URL");

    /// <summary>Creates the attribute, skipping the test when no server is configured.</summary>
    public NatsFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Url))
        {
            Skip = "Set CLOOPS_TEST_NATS_URL to a disposable NATS server with JetStream.";
        }
    }

    internal static async Task<CloopsNatsClient> ConnectAsync()
    {
        var client = new CloopsNatsClient(url: Url!, name: "cache-tests", creds: null);
        await client.ConnectAsync();
        await client.KvContext.CreateOrUpdateStoreAsync(new NatsKVConfig("locks"));
        return client;
    }
}
