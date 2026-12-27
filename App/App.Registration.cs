using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private void RegisterControllers()
    {
        var controllerTypes = GetTargetTypes()
            .Where(t =>
            {
                var ns = t.Namespace;
                return !string.IsNullOrEmpty(ns) &&
                       EndsWithSegment(ns, "Controllers");
            })
            .ToArray();

        foreach (var controllerType in controllerTypes)
        {
            var interfaceType = FindInterface(controllerType);
            if (interfaceType != null)
            {
                builder.Services.AddSingleton(interfaceType, controllerType);
                Log.Information("✅ Registered controller: {InterfaceName} -> {ControllerName}", interfaceType.Name, controllerType.Name);
            }
            else
            {
                // Fallback: register concrete type if no interface found
                builder.Services.AddSingleton(controllerType);
                Log.Information("✅ Registered controller (no interface): {ControllerName}", controllerType.Name);
            }
        }
    }

    private void RegisterServices()
    {
        var serviceTypes = GetTargetTypes()
            .Where(t =>
            {
                var ns = t.Namespace;
                if (string.IsNullOrEmpty(ns))
                {
                    return false;
                }

                var endsWithServices = EndsWithSegment(ns, "Services");
                var endsWithBackground = EndsWithSegment(ns, "Services.Background");
                var endsWithHttp = EndsWithSegment(ns, "Services.Http");
                return endsWithServices && !endsWithBackground && !endsWithHttp;
            })
            .ToArray();

        foreach (var serviceType in serviceTypes)
        {
            var interfaceType = FindInterface(serviceType);
            if (interfaceType != null)
            {
                builder.Services.AddSingleton(interfaceType, serviceType);
                Log.Information("✅ Registered service: {InterfaceName} -> {ServiceName}", interfaceType.Name, serviceType.Name);
            }
            else
            {
                // Fallback: register concrete type if no interface found
                builder.Services.AddSingleton(serviceType);
                Log.Information("✅ Registered service (no interface): {ServiceName}", serviceType.Name);
            }
        }
    }

    private void RegisterBackgroundServices()
    {
        var backgroundServiceTypes = GetTargetTypes()
            .Where(t =>
            {
                var ns = t.Namespace;
                return !string.IsNullOrEmpty(ns) &&
                       EndsWithSegment(ns, "Services.Background");
            })
            .Where(t => typeof(IHostedService).IsAssignableFrom(t))
            .ToArray();

        foreach (var backgroundServiceType in backgroundServiceTypes)
        {
            builder.Services.AddSingleton(typeof(IHostedService), backgroundServiceType);
            Log.Information("✅ Registered background service: {BackgroundServiceName}", backgroundServiceType.Name);
        }
    }

    private void RegisterHttpServices()
    {
        // Defaults run before a client's own configuration, whatever the registration order, so that always wins.
        var timeout = TimeSpan.FromSeconds(appSettings.HttpTimeoutSeconds);
        builder.Services.ConfigureHttpClientDefaults(http => http.ConfigureHttpClient(client => client.Timeout = timeout));

        var httpServiceTypes = GetTargetTypes()
            .Where(t => typeof(BaseHttpService).IsAssignableFrom(t))
            .Where(t => !builder.Services.Any(s => s.ImplementationType == t)) // already found by its namespace
            .ToArray();

        foreach (var httpServiceType in httpServiceTypes)
        {
            var interfaceType = FindInterface(httpServiceType);
            if (interfaceType != null)
            {
                builder.Services.AddSingleton(interfaceType, httpServiceType);
                Log.Information("✅ Registered HTTP service: {InterfaceName} -> {HttpServiceName}", interfaceType.Name, httpServiceType.Name);
            }
            else
            {
                builder.Services.AddSingleton(httpServiceType);
                Log.Information("✅ Registered HTTP service (no interface): {HttpServiceName}", httpServiceType.Name);
            }
        }
    }
}
