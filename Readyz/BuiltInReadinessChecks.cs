using CLOOPS.NATS;
using Microsoft.Extensions.Caching.Distributed;

namespace CLOOPS.microservices.Readyz;

internal sealed class NatsReadinessCheck(ICloopsNatsClient client) : IReadinessCheck
{
    public string Name => "nats";

    // Waits within the probe timeout, so a connection still being opened at startup is not reported as a failure.
    public Task<bool> IsReadyAsync(CancellationToken ct) => BaseUtil.WaitForNatsConnectionAsync(client, ct);
}

internal sealed class SqlReadinessCheck(IDB db) : IReadinessCheck
{
    public string Name => "sql";

    public async Task<bool> IsReadyAsync(CancellationToken ct) =>
        await db.ExecuteScalarAsync<int>("SELECT 1", cancellationToken: ct).ConfigureAwait(false) == 1;
}

internal sealed class RedisReadinessCheck(IDistributedCache cache) : IReadinessCheck
{
    public string Name => "redis";

    // Redis is only the L2 cache. Pulling every pod because of it would turn a slowdown into an outage.
    public bool IsRequired => false;

    public async Task<bool> IsReadyAsync(CancellationToken ct)
    {
        await cache.GetAsync("readyz", ct).ConfigureAwait(false);
        return true;
    }
}

internal sealed class TigerBeetleReadinessCheck(TigerBeetle.Client client) : IReadinessCheck
{
    private static readonly UInt128[] ProbeIds = [UInt128.One];

    public string Name => "tigerbeetle";

    // The client takes no token: while the cluster is down this stays pending until it returns.
    public async Task<bool> IsReadyAsync(CancellationToken ct)
    {
        await client.LookupAccountsAsync(ProbeIds).ConfigureAwait(false);
        return true;
    }
}
