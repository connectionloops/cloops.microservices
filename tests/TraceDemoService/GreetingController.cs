using CLOOPS.NATS;
using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta;
using Microsoft.Extensions.Logging;
using NATS.Client.Core;

namespace TraceDemoService.Controllers;

/// <summary>Service B: replies over NATS.</summary>
public class GreetingController(ILogger<GreetingController> logger)
{
    [NatsConsumer(Subjects.Greet)]
    public Task<NatsAck> Greet(NatsMsg<string> msg, CancellationToken ct)
    {
        logger.LogInformation("service B handling NATS");
        return Task.FromResult(new NatsAck(true, $"hello {msg.Data}"));
    }
}
