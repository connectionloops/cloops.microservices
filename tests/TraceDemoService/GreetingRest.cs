using CLOOPS.microservices;
using CLOOPS.NATS;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace TraceDemoService.Rest;

/// <summary>Service A: answers a REST call by asking service B over NATS.</summary>
public class GreetingRest(ICloopsNatsClient nats, ILogger<GreetingRest> logger)
{
    [RestEndpoint(RestHttpMethod.Get, "/greetings/{name}", RestAuth.Public)]
    public async Task<string> Greet(HttpContext context, CancellationToken ct)
    {
        logger.LogInformation("service A handling REST");
        var name = (string)context.Request.RouteValues["name"]!;
        var reply = await nats.Connection.RequestAsync<string, string>(Subjects.Greet, name, cancellationToken: ct);
        return reply.Data!;
    }
}
