using System.Reflection;
using CLOOPS.microservices.Readyz;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;

namespace CLOOPS.microservices;

public partial class App
{
    private static readonly IResult RestHealthOkResult = Results.Ok(new { status = "ok" });

    private void RegisterRestEndpoints()
    {
        var restTypes = GetTargetTypes()
            .Where(t =>
            {
                var ns = t.Namespace;
                return !string.IsNullOrEmpty(ns) &&
                       EndsWithSegment(ns, "Rest");
            })
            .ToArray();

        var endpointDefinitions = new List<RestEndpointDefinition>();

        foreach (var restType in restTypes)
        {
            builder.Services.AddSingleton(restType);

            var interfaceType = FindInterface(restType);
            if (interfaceType != null)
            {
                builder.Services.AddSingleton(interfaceType, sp => sp.GetRequiredService(restType));
                Log.Information("✅ Registered REST endpoint class: {InterfaceName} -> {RestTypeName}", interfaceType.Name, restType.Name);
            }
            else
            {
                Log.Information("✅ Registered REST endpoint class: {RestTypeName}", restType.Name);
            }

            var endpointMethods = restType
                .GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public)
                .SelectMany(method => method
                    .GetCustomAttributes<RestEndpointAttribute>(inherit: false)
                    .Select(attribute => CreateRestEndpointDefinition(restType, method, attribute)));

            endpointDefinitions.AddRange(endpointMethods);
        }

        ValidateRestEndpointMappings(endpointDefinitions);
        builder.Services.AddSingleton(new RestEndpointRegistry(endpointDefinitions));
    }

    private void ConfigureRestListener()
    {
        if (!appSettings.EnableRestEndpoints)
        {
            builder.Services.AddSingleton<IServer, NoServer>();
            return;
        }

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(appSettings.RestPort);
        });
    }

    private void MapRestEndpoints(WebApplication app)
    {
        if (!appSettings.EnableRestEndpoints)
        {
            app.Logger.LogInformation("ℹ️ REST endpoints are disabled");
            return;
        }

        var registry = app.Services.GetRequiredService<RestEndpointRegistry>();
        ValidateProtectedRestEndpointsHaveSecret(registry);

        app.MapGet("/healthz", () => RestHealthOkResult).DisableHttpMetrics();
        var readiness = app.Services.GetRequiredService<ReadinessMonitor>();
        app.MapGet("/readyz", () => Readyz(readiness)).DisableHttpMetrics();

        foreach (var endpoint in registry.Endpoints)
        {
            app.MapMethods(endpoint.Path, [endpoint.HttpMethod], async context =>
            {
                if (endpoint.Auth == RestAuth.Required && !IsRestRequestAuthorized(context))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                var value = await endpoint.InvokeAsync(context.RequestServices, context).ConfigureAwait(false);
                await WriteRestEndpointResultAsync(context, value).ConfigureAwait(false);
            });

            app.Logger.LogInformation("✅ Mapped REST endpoint: {Method} {Path} -> {Endpoint}.{Handler}",
                endpoint.HttpMethod,
                endpoint.Path,
                endpoint.EndpointType.Name,
                endpoint.Method.Name);
        }

        app.Logger.LogInformation("✅ REST endpoints listening on port {RestPort}", appSettings.RestPort);
    }

    private static RestEndpointDefinition CreateRestEndpointDefinition(Type endpointType, MethodInfo method, RestEndpointAttribute attribute)
    {
        var httpMethod = attribute.Method.ToString().ToUpperInvariant();
        var path = attribute.Path.Trim();

        if (string.IsNullOrWhiteSpace(path) || !path.StartsWith("/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"REST endpoint path must start with '/' on {endpointType.FullName}.{method.Name}.");
        }

        ValidateRestEndpointMethodSignature(endpointType, method);

        return new RestEndpointDefinition(endpointType, method, httpMethod, path, attribute.Auth, CreateRestEndpointInvoker(endpointType, method));
    }
}
