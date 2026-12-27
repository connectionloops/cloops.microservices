using CLOOPS.NATS.Attributes;
using CLOOPS.NATS.Meta;
using NATS.Client.Core;

namespace SampleService.Controllers;

public interface IOrderHandler;

/// <summary>The interface name does not have to match the class name.</summary>
public class OrderController : IOrderHandler;

public class PlainController(Services.IGreeter greeter)
{
    public Services.IGreeter Greeter { get; } = greeter;
}

public class ConsumerController
{
    [NatsConsumer("sample.valid")]
    public Task<NatsAck> Valid(NatsMsg<string> msg, CancellationToken ct) => Task.FromResult(new NatsAck(true));

    /// <summary>A handler must also take a CancellationToken.</summary>
    [NatsConsumer("sample.invalid")]
    public Task<NatsAck> Invalid(NatsMsg<string> msg) => Task.FromResult(new NatsAck(true));
}
