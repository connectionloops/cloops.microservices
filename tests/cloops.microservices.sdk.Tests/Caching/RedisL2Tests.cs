using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using CLOOPS.microservices;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Xunit;

namespace cloops.microservices.sdk.Tests;

public class RedisL2Tests
{
    [Fact]
    public void ParseOptions_AppliesFailFastDefaults()
    {
        var options = RedisL2.ParseOptions("localhost:6379");

        Assert.Same(BacklogPolicy.FailFast, options.BacklogPolicy);
        Assert.False(options.AbortOnConnectFail);
        Assert.Equal((1000, 1000, 1000), (options.ConnectTimeout, options.SyncTimeout, options.AsyncTimeout));
    }

    [Fact]
    public void ParseOptions_KeepsWhatTheConnectionStringSets()
    {
        var options = RedisL2.ParseOptions("localhost:6379, connectTimeout=7000, SYNCTIMEOUT = 8000, asyncTimeout=9000, abortConnect=true");

        Assert.True(options.AbortOnConnectFail);
        Assert.Equal((7000, 8000, 9000), (options.ConnectTimeout, options.SyncTimeout, options.AsyncTimeout));
        Assert.Equal(8000, RedisL2.ParseOptions("localhost:6379,syncTimeout=8000").AsyncTimeout);
    }

    [Theory]
    [InlineData("h:6379,password=syncTimeout=5")]
    [InlineData("h:6379,user=connectTimeout=1")]
    [InlineData("h:6379,name=abortConnect=")]
    public void ParseOptions_IgnoresSettingNamesInsideOtherValues(string connectionString)
    {
        var options = RedisL2.ParseOptions(connectionString);

        Assert.False(options.AbortOnConnectFail);
        Assert.Equal((1000, 1000), (options.ConnectTimeout, options.SyncTimeout));
    }

    [Fact]
    public async Task AddRedisL2_HonoursOptionsTheAppConfigures()
    {
        var connected = false;
        var services = new ServiceCollection();
        services.AddRedisL2("localhost:1", "test:");
        services.Configure<RedisCacheOptions>(o => o.ConnectionMultiplexerFactory = () =>
        {
            connected = true;
            throw new TimeoutException();
        });
        await using var provider = services.BuildServiceProvider();

        await Assert.ThrowsAsync<TimeoutException>(() => provider.GetRequiredService<IDistributedCache>().GetAsync("k"));

        Assert.True(connected);
    }

    /// <summary>A port that accepts connections but never answers is the slowest kind of outage.</summary>
    [Fact]
    public async Task WhenRedisHangs_MissesAreServedFromTheSourceWithoutWaitingForRedis()
    {
        using var hung = new TcpListener(IPAddress.Loopback, 0);
        hung.Start();
        var services = new ServiceCollection().AddLogging();
        services.AddRedisL2(hung.LocalEndpoint.ToString()!, "test:");
        services.AddHybridCache();
        await using var provider = services.BuildServiceProvider();
        var cache = provider.GetRequiredService<HybridCache>();

        // The first use pays for one connection attempt.
        await cache.GetOrCreateAsync("first", _ => ValueTask.FromResult("v"));
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal("v", await cache.GetOrCreateAsync($"k{i}", _ => ValueTask.FromResult("v")));
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"20 misses took {watch.Elapsed}");
    }
}
