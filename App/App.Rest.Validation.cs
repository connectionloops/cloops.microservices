using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing.Patterns;

namespace CLOOPS.microservices;

public partial class App
{
    /// <summary>Two endpoints that match the same requests would make every one of them fail, so they stop startup.</summary>
    private void ValidateRestEndpointMappings(IReadOnlyCollection<RestEndpointDefinition> endpoints)
    {
        if (!appSettings.EnableRestEndpoints)
        {
            return;
        }

        string[] reserved = [GetRouteKey("GET", "/healthz"), GetRouteKey("GET", "/readyz")];
        foreach (var sameRoute in endpoints.GroupBy(e => GetRouteKey(e.HttpMethod, e.Path)))
        {
            var names = string.Join(", ", sameRoute.Select(e => $"{e.HttpMethod} {e.Path} ({e.EndpointType.FullName}.{e.Method.Name})"));
            if (reserved.Contains(sameRoute.Key))
            {
                throw new InvalidOperationException($"REST endpoint mappings are reserved by the SDK: {names}");
            }

            if (sameRoute.Count() > 1)
            {
                throw new InvalidOperationException($"Duplicate REST endpoint mappings found: {names}");
            }
        }
    }

    /// <summary>Equal for routes that routing cannot tell apart: parameter names, letter case and a trailing slash do not count.</summary>
    private static string GetRouteKey(string httpMethod, string path)
    {
        var segments = RoutePatternFactory.Parse(path).PathSegments.Select(s => string.Concat(s.Parts.Select(GetPartKey)));
        return $"{httpMethod} /{string.Join('/', segments)}";
    }

    private static string GetPartKey(RoutePatternPart part) => part switch
    {
        RoutePatternLiteralPart literal => literal.Content.ToLowerInvariant(),
        RoutePatternSeparatorPart separator => separator.Content,
        RoutePatternParameterPart parameter =>
            $"{{{(parameter.IsCatchAll ? "*" : "")}{string.Concat(parameter.ParameterPolicies.Select(p => $":{p.Content}"))}}}",
        _ => throw new NotSupportedException($"Unknown route part {part.GetType().Name}."),
    };

    private static void ValidateRestEndpointMethodSignature(Type endpointType, MethodInfo method)
    {
        foreach (var parameter in method.GetParameters())
        {
            if (parameter.ParameterType != typeof(HttpContext) &&
                parameter.ParameterType != typeof(CancellationToken))
            {
                throw new InvalidOperationException(
                    $"Unsupported REST endpoint parameter '{parameter.Name}' of type '{parameter.ParameterType.Name}' on {endpointType.FullName}.{method.Name}. Supported parameters are HttpContext and CancellationToken.");
            }
        }

        var returnType = method.ReturnType;
        if (returnType == typeof(void) ||
            returnType == typeof(Task) ||
            typeof(IResult).IsAssignableFrom(returnType) ||
            returnType == typeof(string) ||
            returnType == typeof(object))
        {
            return;
        }

        if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            return;
        }

        throw new InvalidOperationException(
            $"Unsupported REST endpoint return type '{returnType.Name}' on {endpointType.FullName}.{method.Name}.");
    }
}
