using System.Text.Json;
using System.Text.Json.Serialization;
using CLOOPS.microservices.Readyz;
using CLOOPS.NATS;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private static readonly JsonSerializerOptions ReadyJson =
        new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    private void ConfigureReadiness()
    {
        if (!appSettings.EnableRestEndpoints)
        {
            return;
        }

        builder.Services.AddSingleton(sp => new ReadinessMonitor(
            ResolveReadinessChecks(sp, GetTargetTypes()),
            sp.GetRequiredService<IHostApplicationLifetime>(),
            sp.GetRequiredService<ILogger<ReadinessMonitor>>()));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<ReadinessMonitor>());
        Log.Information("✅ Configured readiness checks");
    }

    /// <summary>Adds a check for each configured dependency, and makes the app's own <see cref="IReadinessCheck"/> classes resolvable.</summary>
    internal static void AddReadinessChecks(IServiceCollection services, IEnumerable<Type> appTypes)
    {
        AddFor<ICloopsNatsClient, NatsReadinessCheck>();
        AddFor<IDB, SqlReadinessCheck>();
        AddFor<IDistributedCache, RedisReadinessCheck>();
        AddFor<TigerBeetle.Client, TigerBeetleReadinessCheck>();

        foreach (var type in ReadinessCheckTypes(appTypes))
        {
            UseOneInstance(services, type);
            Log.Information("✅ Registered readiness check: {CheckName}", type.Name);
        }

        void AddFor<TDependency, TCheck>() where TCheck : class, IReadinessCheck
        {
            if (services.Any(s => s.ServiceType == typeof(TDependency)))
            {
                services.AddSingleton<IReadinessCheck, TCheck>();
            }
        }
    }

    /// <summary>Every registered check, plus the app's classes that none of them is an instance of.</summary>
    internal static IReadinessCheck[] ResolveReadinessChecks(IServiceProvider services, IEnumerable<Type> appTypes)
    {
        // Only now is it known what a factory registered as IReadinessCheck returns.
        var registered = services.GetServices<IReadinessCheck>().ToArray();
        var others = ReadinessCheckTypes(appTypes).Except(registered.Select(check => check.GetType()));
        return [.. registered, .. others.Select(type => (IReadinessCheck)services.GetRequiredService(type))];
    }

    private static IEnumerable<Type> ReadinessCheckTypes(IEnumerable<Type> types) =>
        types.Where(type => type.IsAssignableTo(typeof(IReadinessCheck)));

    /// <summary>
    /// A check may also be a worker, service or cache that is already registered. Makes the type resolve to that instance,
    /// so the probe sees the one doing the work.
    /// </summary>
    private static void UseOneInstance(IServiceCollection services, Type type)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var service = services[i];
            if (service.IsKeyedService)
            {
                continue;
            }

            if (service.ImplementationInstance is { } instance && instance.GetType() == type)
            {
                services.TryAdd(ServiceDescriptor.Singleton(type, instance));
            }
            else if (service.ImplementationType == type && service.ServiceType != type)
            {
                services[i] = ServiceDescriptor.Singleton(service.ServiceType, sp => sp.GetRequiredService(type));
            }
        }

        services.TryAddSingleton(type);
    }

    /// <summary>Handles GET /readyz from memory; see <see cref="ReadinessMonitor"/>.</summary>
    private static IResult Readyz(ReadinessMonitor monitor)
    {
        var (reason, degraded) = monitor.Status;
        return Results.Json(
            new { ready = reason is null, reason, degraded },
            ReadyJson,
            statusCode: reason is null ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }
}
