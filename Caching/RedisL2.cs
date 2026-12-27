using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace CLOOPS.microservices;

/// <summary>Redis settings that keep an outage from slowing every cache read.</summary>
internal static class RedisL2
{
    private const int TimeoutMs = 1000;

    /// <summary>Registers Redis as the distributed cache behind HybridCache.</summary>
    internal static IServiceCollection AddRedisL2(this IServiceCollection services, string connectionString, string instanceName)
    {
        var configuration = ParseOptions(connectionString);
        return services
            .Configure<RedisCacheOptions>(o => (o.ConfigurationOptions, o.InstanceName) = (configuration, instanceName))
            .AddSingleton<IDistributedCache>(sp => new RedisL2Cache(new RedisCache(sp.GetRequiredService<IOptions<RedisCacheOptions>>())));
    }

    /// <summary>Parses a connection string; settings it leaves out get fail-fast defaults.</summary>
    internal static ConfigurationOptions ParseOptions(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        var explicitSettings = connectionString.Split(',')
            .Where(part => part.Contains('='))
            .Select(part => part[..part.IndexOf('=')].Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Fail at once while disconnected instead of queueing until the timeout.
        options.BacklogPolicy = BacklogPolicy.FailFast;
        // Keep reconnecting in the background instead of blocking each call on a new connect attempt.
        if (!explicitSettings.Contains("abortConnect")) options.AbortOnConnectFail = false;
        if (!explicitSettings.Contains("connectTimeout")) options.ConnectTimeout = TimeoutMs;
        // An unset asyncTimeout follows syncTimeout.
        if (!explicitSettings.Contains("syncTimeout")) options.SyncTimeout = TimeoutMs;

        return options;
    }
}
